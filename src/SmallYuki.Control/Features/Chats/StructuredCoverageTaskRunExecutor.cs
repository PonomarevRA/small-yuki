using System.Threading.Channels;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

/// <summary>
/// Process-local background executor for admitted structured normal-chat work. Requests are deliberately queued
/// before model execution so the HTTP request can return a capability-only admission immediately. All collaborators
/// are singletons; no request scope, <c>HttpContext</c>, or caller cancellation token escapes into this worker.
/// </summary>
public sealed class StructuredCoverageTaskRunExecutor : BackgroundService
{
    private readonly Channel<QueuedRun> _queue;
    private readonly SemaphoreSlim _admissionSlots;
    private readonly TaskRunRegistry _runs;
    private readonly TaskOrchestrationService _orchestration;
    private readonly ChatConversationContextBuilder _conversation;
    private readonly ChatSessionStore _chats;
    private readonly ChatContextBudgetEstimator _estimator;
    private readonly InteractionHistoryStore _history;
    private readonly LocalPolicyStore _policy;

    public StructuredCoverageTaskRunExecutor(
        TaskRunRegistry runs,
        TaskOrchestrationService orchestration,
        ChatConversationContextBuilder conversation,
        ChatSessionStore chats,
        ChatContextBudgetEstimator estimator,
        InteractionHistoryStore history,
        LocalPolicyStore policy,
        YukiOptions options)
    {
        _queue = Channel.CreateBounded<QueuedRun>(new BoundedChannelOptions(options.QueueLimit)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        // Channel capacity excludes the item currently being read. This separate reservation bounds the complete
        // admitted set (running + queued) to the configured queue limit.
        _admissionSlots = new SemaphoreSlim(options.QueueLimit, options.QueueLimit);
        _runs = runs;
        _orchestration = orchestration;
        _conversation = conversation;
        _chats = chats;
        _estimator = estimator;
        _history = history;
        _policy = policy;
    }

    /// <summary>
    /// Transfers a pre-acquired same-chat lease into the bounded worker queue. The endpoint calls this before
    /// returning 202, so a fast follow-up cannot overtake its predecessor and an overloaded queue is rejected.
    /// </summary>
    public bool TryReserve() => _admissionSlots.Wait(0);

    public void ReleaseReservation() => _admissionSlots.Release();

    public bool TryEnqueue(string runId, string chatId, string message, StructuredCoveragePlan plan, IAsyncDisposable chatLease)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(chatId);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentNullException.ThrowIfNull(chatLease);
        if (_queue.Writer.TryWrite(new QueuedRun(runId, chatId, message, plan, chatLease))) return true;
        ReleaseReservation();
        return false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var queued in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                await ExecuteOneAsync(queued, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // StopAsync marks every queued/running entry partial before the process exits.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _runs.PartialNonTerminalRuns();
        _queue.Writer.TryComplete();
        await base.StopAsync(cancellationToken);
    }

    private async Task ExecuteOneAsync(QueuedRun queued, CancellationToken stoppingToken)
    {
        try
        {
            _runs.Running(queued.RunId);
            await using var lease = queued.ChatLease;
            var context = await _conversation.BuildAsync(queued.ChatId, queued.Message, stoppingToken);
            var result = await _orchestration.RunStructuredCoverageAsync(
                queued.Message,
                queued.Plan,
                stoppingToken,
                "internal-chat",
                queued.ChatId,
                context,
                progress => PublishUnitProgress(queued.RunId, progress));
            var coverage = StructuredCoverageAdapter.Coverage(queued.Plan, result.Subchats);
            var plan = StructuredCoverageAdapter.WithCoverage(queued.Plan, result.Subchats);
            var chat = await _chats.TouchAsync(queued.ChatId, queued.Message, stoppingToken);
            if (chat is null)
            {
                _runs.Fail(queued.RunId, Omitted(queued.Plan), EmptyCoverage(queued.Plan));
                return;
            }

            var estimated = await _estimator.EstimateAsync(chat.Id, queued.Message, stoppingToken, selectedConversation: context);
            if ((await _policy.GetAsync(stoppingToken)).IsEnabled(YukiCapability.HistoryWrite))
            {
                await _history.AppendAsync("chat", queued.Message, result.FinalAnswer, stoppingToken, result.IsTruncated, queued.ChatId,
                    result.IsTruncated ? ResponseTruncation.ForCoverageIncomplete(coverage.Completed, coverage.Planned) : null,
                    result.Attachments, CreateHistoryProcess(plan, coverage, result.CompletionStatus));
            }
            var artifact = new TaskRunChatArtifact(
                result.FinalAnswer,
                [], // Work-plan progress is the task-run timeline; do not expose virtual model roles as agents.
                result.IsTruncated,
                result.FinishReason,
                result.Decomposition,
                chat.Id,
                estimated,
                result.IsTruncated ? ResponseTruncation.ForCoverageIncomplete(coverage.Completed, coverage.Planned) : null,
                result.Attachments,
                CompletionMetadata.From(result));
            _runs.Complete(queued.RunId, plan, coverage, artifact);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _runs.Complete(queued.RunId, Omitted(queued.Plan), EmptyCoverage(queued.Plan));
        }
        catch
        {
            // Do not expose exception details (which can include provider/local paths) through the polling surface.
            _runs.Fail(queued.RunId, Omitted(queued.Plan), EmptyCoverage(queued.Plan));
        }
        finally
        {
            ReleaseReservation();
        }
    }

    private static IReadOnlyList<WorkPlanUnit> Omitted(StructuredCoveragePlan plan) =>
        plan.Units.Select(unit => new WorkPlanUnit(unit.Id, unit.Label, "omitted")).ToArray();

    private static TaskRunCoverage EmptyCoverage(StructuredCoveragePlan plan) =>
        new(plan.Units.Count, 0, plan.Units.Count, true);

    private static InteractionProcessHistory CreateHistoryProcess(IReadOnlyList<WorkPlanUnit> plan, TaskRunCoverage coverage, CompletionStatus completion) =>
        new("interaction-process/v1", completion == CompletionStatus.Complete ? "complete" : "partial",
            plan.Select(unit => new InteractionProcessStage(unit.Id, unit.Title, unit.Status)).ToArray(),
            new InteractionProcessCoverage(coverage.Planned, coverage.Completed, coverage.Omitted),
            plan.Where(unit => unit.Status == "complete").Select(unit => new InteractionProcessArtifact($"{unit.Id}-result", "stage-result", unit.Title, "available", unit.Id)).ToArray(),
            CompletedAt: DateTimeOffset.UtcNow,
            Subtasks: plan.Select(unit => new InteractionProcessSubtask(unit.Id, unit.Title, unit.Status, unit.Id)).ToArray());

    private void PublishUnitProgress(string runId, StructuredCoverageProgress progress)
    {
        if (progress.Started)
        {
            _runs.UnitStarted(runId, progress.UnitId);
            return;
        }

        _runs.UnitCompleted(runId, progress.UnitId, progress.CompletionStatus ?? CompletionStatus.Interrupted);
    }

    private sealed record QueuedRun(string RunId, string ChatId, string Message, StructuredCoveragePlan Plan, IAsyncDisposable ChatLease);
}

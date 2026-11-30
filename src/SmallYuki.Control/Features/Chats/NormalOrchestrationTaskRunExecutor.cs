using System.Threading.Channels;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

/// <summary>
/// Runs admitted complex chat orchestration in the background. The timeline contains only fixed host stages;
/// prompts, conversation context, model output, and virtual-role artifacts remain outside the progress surface.
/// </summary>
public sealed class NormalOrchestrationTaskRunExecutor : BackgroundService
{
    private readonly Channel<QueuedRun> _queue;
    private readonly SemaphoreSlim _slots;
    private readonly TaskRunRegistry _runs;
    private readonly TaskOrchestrationService _orchestration;
    private readonly ChatConversationContextBuilder _conversation;
    private readonly ChatSessionStore _chats;
    private readonly ChatContextBudgetEstimator _estimator;
    private readonly InteractionHistoryStore _history;
    private readonly LocalPolicyStore _policy;
    private readonly WorkspaceProjectChatService? _projectChats;

    public NormalOrchestrationTaskRunExecutor(
        TaskRunRegistry runs,
        TaskOrchestrationService orchestration,
        ChatConversationContextBuilder conversation,
        ChatSessionStore chats,
        ChatContextBudgetEstimator estimator,
        InteractionHistoryStore history,
        LocalPolicyStore policy,
        YukiOptions options,
        WorkspaceProjectChatService? projectChats = null)
    {
        _projectChats = projectChats;
        _runs = runs;
        _orchestration = orchestration;
        _conversation = conversation;
        _chats = chats;
        _estimator = estimator;
        _history = history;
        _policy = policy;
        _queue = Channel.CreateBounded<QueuedRun>(new BoundedChannelOptions(Math.Max(1, options.QueueLimit))
        {
            SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false
        });
        _slots = new SemaphoreSlim(Math.Max(1, options.QueueLimit), Math.Max(1, options.QueueLimit));
    }

    public bool TryReserve() => _slots.Wait(0);
    public void ReleaseReservation() => _slots.Release();

    public bool TryEnqueue(string runId, string chatId, string message, IAsyncDisposable lease)
    {
        if (_queue.Writer.TryWrite(new QueuedRun(runId, chatId, message, lease))) return true;
        ReleaseReservation();
        return false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var queued in _queue.Reader.ReadAllAsync(stoppingToken)) await ExecuteOneAsync(queued, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _runs.PartialNonTerminalRuns();
        _queue.Writer.TryComplete();
        await base.StopAsync(cancellationToken);
    }

    /// <summary>Uses the persisted chat owner to select the runtime and stores one durable result after the request-independent run.</summary>
    private async Task ExecuteOneAsync(QueuedRun queued, CancellationToken cancellationToken)
    {
        try
        {
            _runs.Running(queued.RunId);
            await using var lease = queued.Lease;
            var owner = await _chats.FindAsync(queued.ChatId, cancellationToken);
            if (owner is null) throw new KeyNotFoundException("The admitted chat no longer exists.");
            OrchestrationResult result;
            ChatContextBudget contextBudget;
            WorkspaceProjectContextSummary? projectSummary = null;
            if (owner.ProjectId is not null)
            {
                if (_projectChats is null) throw new InvalidOperationException("Project runtime is unavailable.");
                var turn = await _projectChats.RunAsync(queued.ChatId, queued.Message, cancellationToken, persistHistory: false,
                    progress: progress => PublishProgress(queued.RunId, progress));
                result = turn.Result; contextBudget = turn.Budget; projectSummary = turn.Project;
            }
            else
            {
                var context = await _conversation.BuildAsync(queued.ChatId, queued.Message, cancellationToken);
                result = await _orchestration.RunAsync(queued.Message, cancellationToken, "internal-chat", queued.ChatId, context,
                    progress => PublishProgress(queued.RunId, progress));
                contextBudget = await _estimator.EstimateAsync(queued.ChatId, queued.Message, cancellationToken, historyWillBeSent: true, selectedConversation: context);
            }
            var chat = await _chats.TouchAsync(queued.ChatId, queued.Message, cancellationToken);
            if (chat is null)
            {
                _runs.Fail(queued.RunId, OmittedPlan(), EmptyCoverage());
                return;
            }

            var plan = PlanFor(result);
            var coverage = CoverageFor(plan);
            if ((await _policy.GetAsync(cancellationToken)).IsEnabled(YukiCapability.HistoryWrite))
            {
                await _history.AppendAsync("chat", queued.Message, result.FinalAnswer, cancellationToken, result.IsTruncated, queued.ChatId,
                    result.IsTruncated ? ResponseTruncation.ForGenerationLimit(result.FinishReason, result.ContinuationLimitReached, result.NoProgressDetected) : null,
                    result.Attachments, CreateHistoryProcess(plan, coverage, result.CompletionStatus));
            }
            var artifact = new TaskRunChatArtifact(
                result.FinalAnswer, result.Subchats, result.IsTruncated, result.FinishReason, result.Decomposition,
                chat.Id, contextBudget,
                result.IsTruncated ? ResponseTruncation.ForGenerationLimit(result.FinishReason, result.ContinuationLimitReached, result.NoProgressDetected) : null,
                result.Attachments, CompletionMetadata.From(result), projectSummary);
            _runs.Complete(queued.RunId, plan, coverage, artifact);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _runs.Complete(queued.RunId, OmittedPlan(), EmptyCoverage());
        }
        catch
        {
            _runs.Fail(queued.RunId, OmittedPlan(), EmptyCoverage());
        }
        finally { ReleaseReservation(); }
    }

    private void PublishProgress(string runId, OrchestrationProgress progress)
    {
        if (progress.Started) _runs.UnitStarted(runId, progress.StageId);
        else _runs.UnitCompleted(runId, progress.StageId, progress.CompletionStatus ?? CompletionStatus.Interrupted);
    }

    public static IReadOnlyList<WorkPlanUnit> PendingPlan() =>
    [
        new("scope", "Scope", "pending"), new("decomposition", "Planning", "pending"),
        new("scout", "Scout", "pending"), new("architect", "Architect", "pending"),
        new("developer", "Developer", "pending"), new("ui-designer", "UI designer", "pending"),
        new("qa", "QA", "pending"), new("critic", "Final review", "pending"), new("response", "Response", "pending")
    ];

    private static IReadOnlyList<WorkPlanUnit> PlanFor(OrchestrationResult result)
    {
        var completed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var phase in result.Subchats) completed.Add(StageId(phase.Role));
        completed.Add("scope");
        return PendingPlan().Select(unit => unit with { Status = completed.Contains(unit.Id) ? "complete" : "omitted" }).ToArray();
    }

    private static string StageId(string role) => role switch
    {
        "Worker (simple)" => "response", "Scout: file map" or "Scout: methods" => "scout",
        "Architect / key specialist" => "architect", "Developer" => "developer", "UI designer" => "ui-designer",
        "QA" => "qa", "Critic" => "critic", _ when role.StartsWith("Decomposition:", StringComparison.Ordinal) => "decomposition",
        _ => "scope"
    };

    private static IReadOnlyList<WorkPlanUnit> OmittedPlan() => PendingPlan().Select(unit => unit with { Status = "omitted" }).ToArray();
    private static TaskRunCoverage CoverageFor(IReadOnlyList<WorkPlanUnit> plan)
    {
        var completed = plan.Count(unit => unit.Status == "complete");
        return new(plan.Count, completed, plan.Count - completed, true);
    }
    private static TaskRunCoverage EmptyCoverage() => new(PendingPlan().Count, 0, PendingPlan().Count, true);
    private static InteractionProcessHistory CreateHistoryProcess(IReadOnlyList<WorkPlanUnit> plan, TaskRunCoverage coverage, CompletionStatus completion) =>
        new("interaction-process/v1", completion == CompletionStatus.Complete ? "complete" : "partial",
            plan.Select(unit => new InteractionProcessStage(unit.Id, unit.Title, unit.Status)).ToArray(),
            new InteractionProcessCoverage(coverage.Planned, coverage.Completed, coverage.Omitted),
            plan.Where(unit => unit.Status == "complete").Select(unit => new InteractionProcessArtifact($"{unit.Id}-result", unit.Id == "decomposition" ? "decomposition" : unit.Id == "response" ? "final-response" : "stage-result", unit.Title, "available", unit.Id)).ToArray(),
            CompletedAt: DateTimeOffset.UtcNow,
            Subtasks: plan.Select(unit => new InteractionProcessSubtask(unit.Id, unit.Title, unit.Status, unit.Id)).ToArray());
    private sealed record QueuedRun(string RunId, string ChatId, string Message, IAsyncDisposable Lease);
}

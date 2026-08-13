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

    public NormalOrchestrationTaskRunExecutor(
        TaskRunRegistry runs,
        TaskOrchestrationService orchestration,
        ChatConversationContextBuilder conversation,
        ChatSessionStore chats,
        ChatContextBudgetEstimator estimator,
        YukiOptions options)
    {
        _runs = runs;
        _orchestration = orchestration;
        _conversation = conversation;
        _chats = chats;
        _estimator = estimator;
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

    private async Task ExecuteOneAsync(QueuedRun queued, CancellationToken cancellationToken)
    {
        try
        {
            _runs.Running(queued.RunId);
            await using var lease = queued.Lease;
            var context = await _conversation.BuildAsync(queued.ChatId, queued.Message, cancellationToken);
            var result = await _orchestration.RunAsync(
                queued.Message, cancellationToken, "chat", queued.ChatId, context,
                progress => PublishProgress(queued.RunId, progress));
            var chat = await _chats.TouchAsync(queued.ChatId, queued.Message, cancellationToken);
            if (chat is null)
            {
                _runs.Fail(queued.RunId, OmittedPlan(), EmptyCoverage());
                return;
            }

            var contextBudget = await _estimator.EstimateAsync(chat.Id, queued.Message, cancellationToken, historyWillBeSent: true, selectedConversation: context);
            var plan = PlanFor(result);
            var coverage = CoverageFor(plan);
            var artifact = new TaskRunChatArtifact(
                result.FinalAnswer, result.Subchats, result.IsTruncated, result.FinishReason, result.Decomposition,
                chat.Id, contextBudget,
                result.IsTruncated ? ResponseTruncation.ForGenerationLimit(result.FinishReason, result.ContinuationLimitReached, result.NoProgressDetected) : null,
                result.Attachments, CompletionMetadata.From(result));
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
    private sealed record QueuedRun(string RunId, string ChatId, string Message, IAsyncDisposable Lease);
}

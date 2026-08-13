namespace SmallYuki.Mcp;

/// <summary>
/// Adapts a selected local scenario to the existing chat presentation and writes one normal history entry only
/// after the bounded run completes. MCP callers use <see cref="TaskScenarioRunner"/> directly and never write chat
/// history through this service.
/// </summary>
public sealed class TaskScenarioChatService(
    TaskScenarioRunner runner,
    LocalPolicyStore policy,
    InteractionHistoryStore history)
{
    public async Task<OrchestrationResult> RunAsync(
        TaskScenarioSelection selection,
        CancellationToken cancellationToken,
        string historyOperation = "chat",
        string? historyChatId = null,
        IReadOnlyList<DelegationSnippet>? snippets = null,
        ChatConversationContext? conversationContext = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (!selection.UsesScenario || string.IsNullOrWhiteSpace(selection.ScenarioId))
        {
            throw new ArgumentException("The selected route does not execute a task scenario.", nameof(selection));
        }

        var result = await runner.RunAsync(
            new TaskScenarioRunRequest(selection.ScenarioId, selection.Task, string.Empty, snippets, conversationContext),
            cancellationToken);
        var phases = result.Stages.Select(stage => new OrchestrationPhase(
            stage.IsCorrectiveIteration ? "Corrective reviewer" : $"Scenario: {stage.Step}",
            stage.IsCorrectiveIteration
                ? "Performs the single profile-bounded corrective review."
                : "Executes a code-owned bounded scenario stage.",
            stage.Output,
            stage.IsTruncated,
            stage.FinishReason)).ToArray();

        if ((await policy.GetAsync(cancellationToken)).IsEnabled(YukiCapability.HistoryWrite))
        {
            await history.AppendAsync(
                historyOperation,
                selection.Task,
                result.FinalAnswer,
                cancellationToken,
                result.StoppedEarly,
                historyChatId,
                result.StoppedEarly
                    ? ResponseTruncation.ForGenerationLimit(result.Stages[^1].FinishReason, result.ContinuationLimitReached, result.Stages[^1].NoProgressDetected)
                    : null);
        }

        return new OrchestrationResult(
            Guid.NewGuid().ToString("N"),
            false,
            [],
            phases,
            result.FinalAnswer,
            result.StoppedEarly,
            result.Stages[^1].FinishReason,
            ScanStatus: OrchestrationScanStatus.NotRequested,
            ContinuationsUsed: result.ContinuationsUsed,
            ContinuationLimitReached: result.ContinuationLimitReached,
            CompletionStatus: result.CompletionStatus,
            ContinuationCap: result.ContinuationCap,
            NoProgressDetected: result.Stages[^1].NoProgressDetected,
            ContextChunks: result.ContextChunks,
            ContextOmission: result.ContextOmission);
    }
}

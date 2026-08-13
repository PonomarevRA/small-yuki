namespace SmallYuki.Mcp;

/// <summary>Declarative, code-safe definition of a reusable local task scenario.</summary>
public sealed record TaskScenarioDefinition(
    string? Id,
    string? Title,
    string? Description,
    IReadOnlyList<string>? Steps);

/// <summary>One scenario visible to an MCP caller. Built-in scenarios cannot be replaced.</summary>
public sealed record TaskScenarioInfo(
    string Id,
    string Title,
    string Description,
    IReadOnlyList<string> Steps,
    bool IsBuiltIn);

/// <summary>Caller-owned material for a bounded multi-stage local scenario.</summary>
public sealed record TaskScenarioRunRequest(
    string? ScenarioId,
    string? Task,
    string? Input,
    IReadOnlyList<DelegationSnippet>? Snippets = null,
    ChatConversationContext? ConversationContext = null);

/// <summary>Visible artifact from a fixed scenario stage; it is not hidden reasoning.</summary>
public sealed record TaskScenarioStageResult(
    string Step,
    string Output,
    bool IsTruncated,
    string? FinishReason,
    bool IsCorrectiveIteration = false,
    int ContinuationCount = 0,
    bool ContinuationLimitReached = false,
    CompletionStatus CompletionStatus = CompletionStatus.Complete,
    int ContinuationCap = 0,
    bool NoProgressDetected = false);

/// <summary>Result of a local scenario with the caller-provided evidence retained as provenance.</summary>
public sealed record TaskScenarioRunResult(
    string ScenarioId,
    string ModelProfile,
    IReadOnlyList<TaskScenarioStageResult> Stages,
    string FinalAnswer,
    IReadOnlyList<DelegationEvidenceRef> Evidence,
    bool ContextWasTruncated,
    int CorrectiveIterations = 0,
    bool StoppedEarly = false,
    int ContinuationsUsed = 0,
    bool ContinuationLimitReached = false,
    CompletionStatus CompletionStatus = CompletionStatus.Complete,
    int ContinuationCap = 0,
    IReadOnlyList<ContextChunk>? ContextChunks = null,
    ContextOmission? ContextOmission = null);

/// <summary>Origin of a deterministic scenario-routing decision. Values never represent model intent.</summary>
public enum TaskScenarioSelectionSource
{
    ProjectFileUpdate,
    Manual,
    Automatic,
    Orchestration
}

/// <summary>
/// Deterministic routing metadata for an incoming task. A scenario id is present only for manual or automatic
/// built-in scenario execution; project-file-update remains an explicit fixed application route.
/// </summary>
public sealed record TaskScenarioSelection(
    TaskScenarioSelectionSource Source,
    string? ScenarioId,
    string Task,
    string Reason)
{
    public bool UsesScenario => Source is TaskScenarioSelectionSource.Manual or TaskScenarioSelectionSource.Automatic;
}

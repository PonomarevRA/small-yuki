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
    IReadOnlyList<DelegationSnippet>? Snippets = null);

/// <summary>Visible artifact from a fixed scenario stage; it is not hidden reasoning.</summary>
public sealed record TaskScenarioStageResult(
    string Step,
    string Output,
    bool IsTruncated,
    string? FinishReason);

/// <summary>Result of a local scenario with the caller-provided evidence retained as provenance.</summary>
public sealed record TaskScenarioRunResult(
    string ScenarioId,
    string ModelProfile,
    IReadOnlyList<TaskScenarioStageResult> Stages,
    string FinalAnswer,
    IReadOnlyList<DelegationEvidenceRef> Evidence,
    bool ContextWasTruncated);

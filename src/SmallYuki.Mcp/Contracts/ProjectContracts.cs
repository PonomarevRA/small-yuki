namespace SmallYuki.Mcp;

/// <summary>Persistent metadata for one static application created inside the configured workspace.</summary>
public sealed record LocalProject(
    string Id,
    string Name,
    string AppType,
    string Summary,
    string RelativeRoot,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ProjectChatMessage> Messages);

/// <summary>A user or assistant message that belongs to one local project discussion.</summary>
public sealed record ProjectChatMessage(
    string Role,
    string Content,
    DateTimeOffset CreatedAt,
    bool WasTruncated = false,
    string? FinishReason = null,
    CompletionMetadata? Completion = null,
    ResponseTruncation? Truncation = null);

/// <summary>Input for a project-scoped local chat turn.</summary>
public sealed record ProjectChatRequest(string? Message, bool PrepareFileUpdate = false);

/// <summary>Returned chat turn together with its project identifier and explicit output boundary.</summary>
public sealed record ProjectChatResponse(
    string ProjectId,
    string Message,
    bool WasTruncated,
    IReadOnlyList<OrchestrationPhase> Subchats,
    SimpleAppProposal? RevisionProposal = null,
    IReadOnlyList<AppDesignPhase>? RevisionPhases = null,
    TaskScenarioSelection? Scenario = null,
    CompletionMetadata? Completion = null,
    ResponseTruncation? Truncation = null);

/// <summary>Read-only local file selected from a registered project for browser preview.</summary>
public sealed record ProjectPreviewFile(string AbsolutePath, string ContentType);

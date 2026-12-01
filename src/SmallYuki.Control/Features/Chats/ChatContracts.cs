using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

internal sealed record ChatRequest(string? Message, string? ChatId = null, string? IconProfileId = null, int? IconVariantCount = null, bool? IconStrictSilhouette = null, string? ProjectId = null);
internal sealed record CreateChatRequest(string? Title, string? ProjectId = null);
internal sealed record ChatContextModeRequest(string Mode);
internal sealed record ChatSessionDetails(LocalChatSession Chat, IReadOnlyList<InteractionHistoryEntry> Entries);

/// <summary>UI chat payload. Truncation metadata is explicit so incomplete local generations are never presented as complete.</summary>
internal sealed record ChatResponse(
    string Message,
    IReadOnlyList<OrchestrationPhase> Subchats,
    bool IsTruncated,
    string? FinishReason,
    TaskDecomposition? Decomposition = null,
    string? ChatId = null,
    ChatContextBudget? Context = null,
    ResponseTruncation? Truncation = null,
    IReadOnlyList<ChatAttachment>? Attachments = null,
    TaskScenarioSelection? Scenario = null,
    CompletionMetadata? Completion = null,
    TaskRunAdmission? TaskRun = null,
    IconGeneration? Icons = null,
    MermaidDiagramResult? Mermaid = null,
    string? SelfLearningSkillId = null,
    bool? WasNewlyLearnedSkill = null,
    McpWorkflowResult? McpWorkflow = null,
    WorkspaceProjectContextSummary? WorkspaceProject = null);

internal static class ChatAttachmentContentTypes
{
    /// <summary>Returns a conservative text content type; downloads are always sent with attachment disposition.</summary>
    internal static string For(string kind) => kind.ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".md" or ".markdown" => "text/markdown; charset=utf-8",
        ".js" or ".mjs" or ".cjs" => "text/javascript; charset=utf-8",
        _ => "text/plain; charset=utf-8"
    };
}

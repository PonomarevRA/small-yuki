namespace SmallYuki.Mcp;

/// <summary>Persisted bounded record of a completed model interaction.</summary>
/// <remarks>
/// Character counts describe the original value before local history limits were applied. This makes a
/// deliberately shortened history entry visible to API consumers instead of looking complete.
/// </remarks>
public sealed record InteractionHistoryEntry(
    DateTimeOffset CreatedAt,
    string Operation,
    string Input,
    string Output,
    bool InputTruncated = false,
    bool OutputTruncated = false,
    int InputCharacters = 0,
    int OutputCharacters = 0,
    string? ChatId = null,
    ResponseTruncation? OutputTruncation = null,
    IReadOnlyList<ChatAttachment>? Attachments = null,
    InteractionProcessHistory? Process = null,
    InteractionHistoryIconGeneration? Icons = null);

/// <summary>
/// Replay-safe, content-free record of a completed local process. It deliberately contains neither a run
/// capability nor prompts, model output, virtual-role text, filesystem names, or hidden reasoning.
/// </summary>
public sealed record InteractionProcessHistory(
    string FormatId,
    string Status,
    IReadOnlyList<InteractionProcessStage> Stages,
    InteractionProcessCoverage Coverage,
    IReadOnlyList<InteractionProcessArtifact> Artifacts,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? CompletedAt = null,
    IReadOnlyList<InteractionProcessSubtask>? Subtasks = null);

public sealed record InteractionProcessStage(string Id, string Label, string Status);
public sealed record InteractionProcessCoverage(int Planned, int Completed, int Omitted);
public sealed record InteractionProcessArtifact(string Id, string Kind, string Label, string Status, string? StageId = null);
/// <summary>Host-owned subtask accounting; it has no prompt, request body, or model text.</summary>
public sealed record InteractionProcessSubtask(string Id, string Label, string Status, string StageId);

/// <summary>Persisted icon source is normalized SVG only. PNG is intentionally absent and is generated locally on download.</summary>
public sealed record InteractionHistoryIconGeneration(IReadOnlyList<InteractionHistoryIconVariant> Variants, string ProfileId);
public sealed record InteractionHistoryIconVariant(string Id, string Title, string Svg, int? QualityScore = null, string? QualityNote = null, string? Provenance = null);

/// <summary>Explicit reason why a visible response is incomplete; it never promises that a recoverable source exists.</summary>
public sealed record ResponseTruncation(
    string Kind,
    string Message,
    int? OriginalCharacters = null,
    bool ContinuationLimitReached = false)
{
    public const string GenerationLimit = "generation-limit";
    public const string HistoryStorageLimit = "history-storage-limit";
    public const string StructuredCoverageIncomplete = "structured-coverage-incomplete";

    /// <summary>Creates the user-facing fact for a model generation stopped by its configured output limit.</summary>
    public static ResponseTruncation ForGenerationLimit(string? finishReason, bool continuationLimitReached = false, bool noProgressDetected = false) => new(
        GenerationLimit,
        noProgressDetected
            ? "Продолжение не добавило нового текста; видимый результат сохранён как неполный."
            : continuationLimitReached
            ? "Генерация остановлена после всех разрешённых продолжений. Уточните или разделите запрос, если ответ всё ещё неполный."
            : string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase)
                ? "Генерация остановлена по лимиту ответа; видимый текст может быть неполным."
                : "Генерация была прервана до завершения; видимый текст может быть неполным.",
        ContinuationLimitReached: continuationLimitReached);

    /// <summary>Creates the user-facing fact for a bounded local history copy.</summary>
    public static ResponseTruncation ForHistoryStorage(int originalCharacters) => new(
        HistoryStorageLimit,
        "Сохранённая копия ответа сокращена локальным лимитом; полный текст не сохранён.",
        originalCharacters);

    /// <summary>Creates a factual, host-owned notice when independent request parts did not all finish.</summary>
    public static ResponseTruncation ForCoverageIncomplete(int completed, int planned) => new(
        StructuredCoverageIncomplete,
        $"Обработано {completed} из {planned} частей запроса; неполные части отмечены в результате."
    );
}

/// <summary>Server-verified normal-chat attachment. URLs carry only an opaque signed token, never a workspace path.</summary>
public sealed record ChatAttachment(
    string Token,
    string Name,
    string Kind,
    int Bytes,
    string PreviewUrl,
    string DownloadUrl);

/// <summary>Raw-text attachment preview. HTML, Markdown, and JavaScript are never executed by this contract.</summary>
public sealed record ChatAttachmentPreview(
    string Name,
    string Kind,
    string Content,
    int OriginalCharacters,
    bool IsTruncated);

/// <summary>Locally persisted UI conversation with optional immutable working-project ownership. Legacy static-app discussions stay separate.</summary>
public sealed record LocalChatSession(
    string Id,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? ProjectId = null,
    McpWorkflowScope? McpScope = null,
    string ContextMode = "recent");

/// <summary>
/// Conservative, deterministic context-window estimate. Token values are estimates, not tokenizer telemetry.
/// Stored conversation size is shown separately from the small host-selected subset that normal Control chat may
/// send to llama.cpp; other chats, legacy static-app discussions and MCP/ACP operation histories are excluded.
/// </summary>
public sealed record ChatContextBudget(
    int ContextWindowTokens,
    int ReservedCompletionTokens,
    int AvailableInputTokens,
    int EstimatedInputTokens,
    int RemainingInputTokensEstimate,
    int UsagePercent,
    bool RequiresCompression,
    int CurrentRequestCharacters,
    int CurrentRequestTokensEstimate,
    int InstructionTokensEstimate,
    int BehaviorRulesTokensEstimate,
    int StoredSessionCharacters,
    int StoredSessionTokensEstimate,
    bool HistoryIsAutomaticallySentToModel,
    string EstimationMethod,
    string Notice,
    int SelectedConversationCharacters = 0,
    int SelectedConversationTurns = 0,
    ChatConversationContextOmission? ConversationOmission = null,
    int CompactedConversationCharacters = 0,
    int CompactedConversationTurns = 0,
    ConversationGraphReceipt? Graph = null);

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
    IReadOnlyList<ChatAttachment>? Attachments = null);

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

/// <summary>Locally persisted metadata for one normal UI conversation. Project conversations are stored separately.</summary>
public sealed record LocalChatSession(
    string Id,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Conservative, deterministic context-window estimate. Token values are estimates, not tokenizer telemetry.
/// Stored conversation size is shown separately from the small host-selected subset that normal Control chat may
/// send to llama.cpp; project, MCP, ACP, and scenario histories are never selected here.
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
    ChatConversationContextOmission? ConversationOmission = null);

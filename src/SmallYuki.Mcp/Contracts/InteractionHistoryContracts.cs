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
public sealed record ResponseTruncation(string Kind, string Message, int? OriginalCharacters = null)
{
    public const string GenerationLimit = "generation-limit";
    public const string HistoryStorageLimit = "history-storage-limit";

    /// <summary>Creates the user-facing fact for a model generation stopped by its configured output limit.</summary>
    public static ResponseTruncation ForGenerationLimit(string? finishReason) => new(
        GenerationLimit,
        string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase)
            ? "Генерация остановлена по лимиту ответа. Полного продолжения на сервере нет: уточните или разделите запрос."
            : "Ответ модели был сокращён до сохранения. Полного продолжения на сервере нет: уточните или разделите запрос.");

    /// <summary>Creates the user-facing fact for a bounded local history copy.</summary>
    public static ResponseTruncation ForHistoryStorage(int originalCharacters) => new(
        HistoryStorageLimit,
        "Сохранённая копия ответа сокращена локальным лимитом; полный текст не сохранён.",
        originalCharacters);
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
/// Stored conversation size is shown separately because normal chat history is not automatically sent to llama.cpp.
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
    string Notice);

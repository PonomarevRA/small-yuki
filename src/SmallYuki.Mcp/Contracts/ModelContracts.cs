using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Normalized response returned by the local OpenAI-compatible llama-server endpoint.</summary>
/// <param name="Content">Non-empty generated text.</param>
/// <param name="Usage">Optional accounting supplied by llama-server.</param>
/// <param name="IsTruncated">True when llama-server ended generation because it reached its token limit.</param>
/// <param name="FinishReason">The raw, non-secret finish reason reported by llama-server when available.</param>
public sealed record LlamaResult(string Content, Usage Usage, bool IsTruncated = false, string? FinishReason = null);

/// <summary>
/// Live state of the model admission gate shared by one Small Yuki host process.
/// It is deliberately not a cross-process queue or broker.
/// </summary>
public sealed record ModelQueueStatus(int Waiting, int Active, int Limit, string Scope = "in-process");

/// <summary>Fixed, non-user-controlled categories used by private local model metrics.</summary>
public enum ModelRequestKind
{
    General,
    Summary,
    Extraction,
    Orchestration,
    AppDesign
}

/// <summary>Final lifecycle phase of an opt-in private metric sample.</summary>
public enum ModelMetricPhase
{
    Completed,
    CancelledBeforeAdmission,
    CancelledAfterAdmission,
    RejectedByAdmission,
    Failed
}

/// <summary>
/// A bounded, in-memory measurement of one model attempt. It intentionally contains no prompt, output,
/// evidence, path, source, task, request, or user identifier.
/// </summary>
public sealed record PrivateModelMetric(
    ModelRequestKind Kind,
    int SystemInstructionCharacters,
    int InputCharacters,
    int RequestedOutputTokens,
    int? OutputCharacters,
    long LatencyMilliseconds,
    ModelMetricPhase Phase,
    string? Escalation)
{
    public int? MeasuredPromptTokens { get; init; }
    public int? RuntimePromptTokens { get; init; }
    public int? RuntimeCompletionTokens { get; init; }
    public int? CachedPromptTokens { get; init; }
}

/// <summary>Safe snapshot of opt-in, in-memory local model measurements.</summary>
public sealed record PrivateModelMetricsSnapshot(bool Enabled, IReadOnlyList<PrivateModelMetric> Samples);

/// <summary>Optional token accounting provided by llama-server.</summary>
public sealed record Usage(int? PromptTokens, int? CompletionTokens, int? TotalTokens)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? CachedPromptTokens { get; init; }

    public static Usage From(JsonElement element) => new(
        ReadInt(element, "prompt_tokens"),
        ReadInt(element, "completion_tokens"),
        ReadInt(element, "total_tokens"))
    {
        CachedPromptTokens = element.TryGetProperty("prompt_tokens_details", out var details) &&
            details.ValueKind == JsonValueKind.Object ? ReadInt(details, "cached_tokens") : null
    };

    private static int? ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;
}

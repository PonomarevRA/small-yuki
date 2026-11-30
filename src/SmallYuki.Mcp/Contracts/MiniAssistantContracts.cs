using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Explicit one-shot operation. ApprovedRead is only valid for kind approved_read; no kind is inferred from text.</summary>
public sealed record MiniAssistantRequest(string Kind, string Input, MiniAssistantApprovedRead? ApprovedRead = null,
    string[]? CandidateIds = null);

/// <summary>A caller-approved read, still subject to the separate host-owned read-only registry and the existing MCP policy/allowlist.</summary>
public sealed record MiniAssistantApprovedRead(string ServerId, string ToolName, JsonElement Arguments, bool Approved);

/// <summary>Host limits. Character budgets count UTF-16 code units, not tokens, bytes, or transport allocations.</summary>
public sealed record MiniAssistantOptions
{
    public int MaximumInputCharacters { get; init; } = 2_000;
    public int MaximumArgumentCharacters { get; init; } = 4_000;
    public int MaximumToolResultCharacters { get; init; } = 4_000;
    public int MaximumOutputCharacters { get; init; } = 2_000;
    public int MaximumOutputTokens { get; init; } = 192;
    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Rejects invalid host configuration before any request is accepted.</summary>
    internal void Validate()
    {
        CheckRange(MaximumInputCharacters, 1, 8_000, nameof(MaximumInputCharacters));
        CheckRange(MaximumArgumentCharacters, 2, 16_000, nameof(MaximumArgumentCharacters));
        CheckRange(MaximumToolResultCharacters, 1, 16_000, nameof(MaximumToolResultCharacters));
        CheckRange(MaximumOutputCharacters, 1, 8_000, nameof(MaximumOutputCharacters));
        CheckRange(MaximumOutputTokens, 16, 512, nameof(MaximumOutputTokens));
        if (TotalTimeout < TimeSpan.FromMilliseconds(50) || TotalTimeout > TimeSpan.FromSeconds(30))
        {
            throw new ArgumentOutOfRangeException(nameof(TotalTimeout));
        }
    }

    /// <summary>Enforces an inclusive host budget without silently widening or clamping it.</summary>
    private static void CheckRange(int value, int minimum, int maximum, string name)
    {
        if (value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }
}

/// <summary>Dispatch knowledge supplied by the trusted adapter, never inferred from an exception or model output.</summary>
public enum MiniAssistantDispatch
{
    NotDispatched,
    Confirmed,
    Unknown
}

/// <summary>
/// Adapter receipt. Confirmed means a tools/call was actually sent, not that it succeeded.
/// Content is the normalized MCP content array. The adapter must retain existing policy, exact allowlist,
/// and transport checks; this receipt does not grant permission or impose a transport-memory cap.
/// </summary>
public sealed record MiniAssistantReadOutcome(
    MiniAssistantDispatch Dispatch,
    JsonElement Content,
    bool IsError = false,
    bool IsTruncated = false);

/// <summary>
/// Trusted one-read seam. Implementations perform at most one tools/call, honor cancellation,
/// and report NotDispatched for known pre-dispatch failures and Unknown when dispatch cannot be proven.
/// No production adapter or public wiring is installed by the mini-assistant module.
/// </summary>
public interface IMiniAssistantReadExecutor
{
    /// <summary>Executes one explicitly approved request through the existing approved MCP boundary.</summary>
    Task<MiniAssistantReadOutcome> ExecuteAsync(ApprovedMcpToolCall request, CancellationToken cancellationToken);
}

/// <summary>Literal extraction evidence, validated by the host against the supplied input.</summary>
public sealed record MiniAssistantExtractItem(string Value, string Evidence);

/// <summary>
/// Host-owned provenance. ActualCall null means dispatch is unknown, false means known not dispatched.
/// ModelCalls and ToolAttempted count entered seams; ConfirmedToolCalls counts only host-confirmed dispatch.
/// Error is a fixed local code, never a raw exception or remote response.
/// </summary>
public sealed record MiniAssistantProvenance(
    bool ToolAttempted,
    bool? ActualCall,
    int ConfirmedToolCalls,
    string? ServerId,
    string? ToolName,
    string? Error,
    bool Truncated);

/// <summary>
/// One-shot outcome. Status is completed, rejected, invalid_output, tool_failed, timed_out, cancelled, or failed.
/// Non-completed outcomes have no usable generated content; extraction is available only after strict validation.
/// </summary>
public sealed record MiniAssistantResult(
    string Status,
    string? Content,
    IReadOnlyList<MiniAssistantExtractItem> Items,
    int ModelCalls,
    MiniAssistantProvenance Provenance);


/// <summary>Safe public budgets in UTF-16 characters, output tokens and total milliseconds; no prompts or target configuration.</summary>
public sealed record MiniAssistantBudgets(int MaximumInputCharacters, int MaximumArgumentCharacters,
    int MaximumToolResultCharacters, int MaximumOutputCharacters, int MaximumOutputTokens, long TotalTimeoutMilliseconds);

/// <summary>Relevant existing local policy flags; no capability is granted by this snapshot.</summary>
public sealed record MiniAssistantPolicy(bool SummarizeEnabled, bool ExtractEnabled, bool McpClientEnabled);

/// <summary>Eligible exact pair only, without command, arguments, environment, working directory or fingerprint.</summary>
public sealed record MiniAssistantEligibleRead(string ServerId, string ToolName);

/// <summary>Read-only public discovery. EligibleReads reflects one validated snapshot and is rechecked at actual dispatch.</summary>
public sealed record MiniAssistantCapabilities(string SchemaVersion, MiniAssistantBudgets Budgets,
    MiniAssistantPolicy Policy, IReadOnlyList<MiniAssistantEligibleRead> EligibleReads, string? Error);

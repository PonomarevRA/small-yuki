namespace SmallYuki.Mcp;

/// <summary>
/// Host-owned assembly for a length-limited answer. It merges only an exact suffix/prefix overlap and never asks
/// the model to interpret earlier output. The result exposes a truthful terminal state instead of a misleading
/// completed-looking message.
/// </summary>
public static class CompletionAssembler
{
    public static CompletionAssembly Assemble(
        IReadOnlyList<LlamaResult> parts,
        int continuationsUsed,
        int continuationCap,
        bool noProgressDetected = false)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0) throw new ArgumentException("At least one completion part is required.", nameof(parts));

        var assembled = parts[0].Content ?? string.Empty;
        for (var index = 1; index < parts.Count; index++)
        {
            var next = parts[index].Content ?? string.Empty;
            var merged = MergeExactOverlap(assembled, next);
            if (merged.Length == assembled.Length && next.Length > 0)
            {
                noProgressDetected = true;
                break;
            }

            assembled = merged;
        }

        var latest = parts[^1];
        var isLengthLimited = IsLengthLimited(latest);
        var status = noProgressDetected
            ? CompletionStatus.Interrupted
            : isLengthLimited
                ? CompletionStatus.Partial
                : latest.IsTruncated
                    ? CompletionStatus.Interrupted
                    : CompletionStatus.Complete;
        return new CompletionAssembly(
            assembled,
            status,
            latest.IsTruncated,
            latest.FinishReason,
            continuationsUsed,
            continuationCap,
            isLengthLimited && continuationsUsed >= continuationCap,
            noProgressDetected);
    }

    public static bool IsLengthLimited(LlamaResult result) =>
        result.IsTruncated && string.Equals(result.FinishReason, "length", StringComparison.OrdinalIgnoreCase);

    public static string MergeExactOverlap(string accumulated, string continuation)
    {
        if (string.IsNullOrEmpty(accumulated)) return continuation;
        if (string.IsNullOrEmpty(continuation)) return accumulated;

        var maximum = Math.Min(accumulated.Length, continuation.Length);
        for (var overlap = maximum; overlap > 0; overlap--)
        {
            if (accumulated.AsSpan(accumulated.Length - overlap, overlap).SequenceEqual(continuation.AsSpan(0, overlap)))
            {
                return accumulated + continuation[overlap..];
            }
        }

        return accumulated + "\n\n" + continuation;
    }
}

public enum CompletionStatus
{
    Complete,
    Partial,
    Interrupted
}

/// <summary>Typed final completion state that can be persisted and returned by chat without guessing completion.</summary>
public sealed record CompletionAssembly(
    string Content,
    CompletionStatus Status,
    bool IsTruncated,
    string? FinishReason,
    int ContinuationsUsed,
    int ContinuationCap,
    bool ContinuationLimitReached,
    bool NoProgressDetected);

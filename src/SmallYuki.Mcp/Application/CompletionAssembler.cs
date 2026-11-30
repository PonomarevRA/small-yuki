namespace SmallYuki.Mcp;

/// <summary>
/// Host-owned assembly for a length-limited answer. Native prefill parts join verbatim, while legacy text
/// continuations merge an exact suffix/prefix overlap. The result retains the runtime terminal state;
/// assembly never asks the model to reinterpret earlier output.
/// </summary>
public static class CompletionAssembler
{
    /// <summary>Assembles completed segments and retains the final runtime stop condition.</summary>
    /// <param name="parts">Ordered nonempty collection of generated parts.</param>
    /// <param name="continuationsUsed">Completed continuation calls.</param>
    /// <param name="continuationCap">Host allowance for further segments.</param>
    /// <param name="noProgressDetected">Whether the caller already observed stalled generation.</param>
    /// <param name="appendVerbatim">True for native assistant prefill, which may stop inside a word; false for legacy overlap assembly.</param>
    /// <returns>Complete, partial or interrupted text with host-owned metadata.</returns>
    /// <exception cref="ArgumentException">No generated part is available.</exception>
    /// <exception cref="ArgumentNullException">The part collection is null.</exception>
    public static CompletionAssembly Assemble(
        IReadOnlyList<LlamaResult> parts,
        int continuationsUsed,
        int continuationCap,
        bool noProgressDetected = false,
        bool appendVerbatim = false)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0) throw new ArgumentException("At least one completion part is required.", nameof(parts));

        var assembled = parts[0].Content ?? string.Empty;
        for (var index = 1; index < parts.Count; index++)
        {
            var next = parts[index].Content ?? string.Empty;
            // Native prefill can stop mid-word; preserve the exact next characters rather than insert a separator.
            var merged = appendVerbatim ? assembled + next : MergeExactOverlap(assembled, next);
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

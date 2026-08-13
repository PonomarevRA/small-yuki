namespace SmallYuki.Mcp;

/// <summary>Process-local counters for the bounded review protocol. They deliberately retain no prompt, snippet, path, or model output.</summary>
internal static class EvidenceReviewMetrics
{
    private static long _modelCalls;
    private static long _inconclusive;
    private static long _completed;
    private static long _schemaInvalid;

    public static void ModelCall() => Interlocked.Increment(ref _modelCalls);
    public static void Inconclusive() => Interlocked.Increment(ref _inconclusive);
    public static void Completed() => Interlocked.Increment(ref _completed);
    public static void SchemaInvalid() => Interlocked.Increment(ref _schemaInvalid);
    internal static EvidenceReviewMetricSnapshot Snapshot() => new(Interlocked.Read(ref _modelCalls), Interlocked.Read(ref _inconclusive), Interlocked.Read(ref _completed), Interlocked.Read(ref _schemaInvalid));
}

internal sealed record EvidenceReviewMetricSnapshot(long ModelCalls, long Inconclusive, long Completed, long SchemaInvalid);

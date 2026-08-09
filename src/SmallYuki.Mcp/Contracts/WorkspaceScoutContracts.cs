namespace SmallYuki.Mcp;

/// <summary>
/// Internal, path-safe outcome of a bounded workspace scan. It is deliberately separate from the public
/// orchestration response so a caller can report whether scanning was limited without receiving a host path.
/// </summary>
internal sealed record WorkspaceScoutScanResult(
    WorkspaceScoutScanStatus Status,
    IReadOnlyList<WorkspaceFileCandidate> Candidates,
    int EntriesScanned,
    int UnsafeOrInaccessibleEntriesSkipped)
{
    internal bool IsTruncated => Status is WorkspaceScoutScanStatus.EntryLimitReached or WorkspaceScoutScanStatus.CandidateLimitReached;
}

/// <summary>Path-safe status for workspace scanning; no member contains a filesystem path.</summary>
internal enum WorkspaceScoutScanStatus
{
    NotCodeTask,
    Completed,
    CompletedWithSkippedEntries,
    EntryLimitReached,
    CandidateLimitReached,
    WorkspaceUnavailable
}

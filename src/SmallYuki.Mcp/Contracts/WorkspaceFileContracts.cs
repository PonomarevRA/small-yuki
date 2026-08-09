namespace SmallYuki.Mcp;

/// <summary>A single UTF-8 text file to create or replace in the configured workspace.</summary>
public sealed record WorkspaceFileWrite(string Path, string Content);

/// <summary>Caller-prepared set of workspace files that must pass validation as one batch.</summary>
public sealed record WorkspaceFileBatch(IReadOnlyList<WorkspaceFileWrite>? Files);

/// <summary>Metadata describing an applied workspace batch without retaining file contents.</summary>
public sealed record WorkspaceFileApplyResult(
    IReadOnlyList<WorkspaceFileManifestEntry> Files,
    int CreatedCount,
    int OverwrittenCount,
    int TotalBytes);

/// <summary>Safe history-friendly manifest entry for one written file.</summary>
public sealed record WorkspaceFileManifestEntry(string Path, int Bytes, bool Overwritten);

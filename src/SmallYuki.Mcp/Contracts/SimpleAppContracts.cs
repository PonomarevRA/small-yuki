namespace SmallYuki.Mcp;

/// <summary>Request for a no-write static application proposal.</summary>
public sealed record SimpleAppProposalRequest(string? Task, string? ProjectName, string? AppType);

/// <summary>A model-generated static file which is still subject to the bounded app proposal checks.</summary>
public sealed record GeneratedStaticAppFile(string Path, string Content);

/// <summary>Safe preview of one generated file. Source content remains internal until an approved apply.</summary>
public sealed record SimpleAppPlannedFile(string Path, string Purpose, string Operation, int Bytes, string ContentSha256, string TargetState, string? BeforeSha256, string Preview);

/// <summary>Immutable, short-lived preview returned before any workspace mutation.</summary>
public sealed record SimpleAppProposal(
    string ProposalId,
    string ProjectName,
    string AppType,
    string Summary,
    IReadOnlyList<SimpleAppPlannedFile> Files,
    IReadOnlyList<string> Warnings,
    DateTimeOffset ExpiresAt,
    string? WorkspaceProjectId = null,
    string? WorkspaceRoot = null);

/// <summary>Explicit confirmation required to consume and apply a prepared proposal.</summary>
public sealed record SimpleAppApplyRequest(string? ProposalId, bool Approved);

/// <summary>Result of applying one previously previewed simple application proposal.</summary>
public sealed record SimpleAppApplyResult(
    string ProposalId,
    string ProjectName,
    string AppType,
    WorkspaceFileApplyResult Manifest);

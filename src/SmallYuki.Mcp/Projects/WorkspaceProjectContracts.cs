namespace SmallYuki.Mcp;

/// <summary>A caller-registered working folder; metadata grants no file writes, commands or MCP capabilities.</summary>
public sealed record WorkspaceProject(string Id, string Name, string RootPath, string Instructions,
    string? AtlasProjectId, string? TasksSpaceId, bool Archived, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Explicit operator input for attaching an existing folder. No folder or repository is created.</summary>
public sealed record AttachWorkspaceProject(string Name, string RootPath, string? Instructions = null,
    string? AtlasProjectId = null, string? TasksSpaceId = null);

/// <summary>Editable project preferences; the root cannot be retargeted underneath existing conversations.</summary>
public sealed record UpdateWorkspaceProject(string Name, string? Instructions = null, string? AtlasProjectId = null,
    string? TasksSpaceId = null, bool Archived = false, DateTimeOffset? ExpectedUpdatedAt = null);

/// <summary>Bounded source snapshot built only from one freshly validated registered root.</summary>
public sealed record WorkspaceProjectContext(WorkspaceProject Project, string Data,
    IReadOnlyList<DelegationSnippet> Snippets, IReadOnlyList<string> Files, bool IsTruncated);

/// <summary>Visible context receipt contains names/counts only, not another project's source or transcript.</summary>
public sealed record WorkspaceProjectContextSummary(string ProjectId, string Name, string RootPath,
    IReadOnlyList<string> Files, int Characters, bool IsTruncated);

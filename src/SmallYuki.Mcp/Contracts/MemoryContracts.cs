namespace SmallYuki.Mcp;

/// <summary>Explicit user-approved local memory write request.</summary>
public sealed record MemoryWrite(string Kind, string Title, string Content, string[]? Tags, string? Source);

/// <summary>Explicit caller-supplied knowledge with provenance. It never identifies or reads a source itself.</summary>
public sealed record KnowledgeImport(string Title, string Content, string SourceLabel, DateOnly SourceDate, string[]? Tags);

/// <summary>One project-scoped LanceDB memory item.</summary>
public sealed record MemoryItem(
    string Id,
    string ProjectId,
    string Kind,
    string Title,
    string Content,
    string[] Tags,
    string? Source,
    DateTimeOffset CreatedAt,
    DateOnly? SourceDate = null,
    string? Fingerprint = null);

/// <summary>Outcome of an explicit knowledge import; <c>Inserted</c> is false when this project already has the fingerprint.</summary>
public sealed record KnowledgeImportResult(MemoryItem Item, bool Inserted);

/// <summary>Compact local knowledge search result.</summary>
public sealed record MemorySearchHit(string Id, string Title, string Content, string? Source, double? Score);

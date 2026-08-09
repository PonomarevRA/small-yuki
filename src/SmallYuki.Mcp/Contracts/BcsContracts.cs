namespace SmallYuki.Mcp;

/// <summary>One explicitly approved Confluence search through the configured BCS gateway.</summary>
public sealed record BcsSearchRequest(string? Query, bool Approved);

/// <summary>Provenance-bearing BCS search result; output is MCP data, not a local model response.</summary>
public sealed record BcsSearchResult(
    string ServerId,
    string ToolName,
    string Provenance,
    bool IsError,
    bool IsTruncated,
    string Output);

/// <summary>Trusted text returned by an explicitly invoked BCS search and bounded before it reaches the local model.</summary>
public sealed record BcsGroundedEvidence(
    string ServerId,
    string ToolName,
    string Query,
    string Content,
    bool IsTruncated);

/// <summary>Result of an explicit BCS tool-catalog diagnostic.</summary>
public sealed record BcsDiagnostics(
    string ServerId,
    string ToolName,
    string Provenance,
    bool Enabled,
    bool Configured,
    bool ToolAllowed,
    bool ToolAdvertised,
    DateTimeOffset CheckedAt);

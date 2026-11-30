using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>A tool advertised by a configured MCP server and allowed by Yuki's local configuration.</summary>
public sealed record ApprovedMcpTool(string ServerId, string Name, string? Title, string? Description)
{
    /// <summary>Advertised argument schema; metadata is untrusted and never grants read or write authority.</summary>
    public JsonElement? InputSchema { get; init; }
}

/// <summary>An explicit human-approved external MCP invocation. The local model never creates this request itself.</summary>
public sealed record ApprovedMcpToolCall(string ServerId, string ToolName, JsonElement Arguments);

/// <summary>
/// Bounded result of an explicit MCP call. <see cref="Content"/> is the normalized top-level MCP content array;
/// it is always an array. Only explicitly read-granted workflows may project successful text into model evidence.
/// </summary>
public sealed record ApprovedMcpToolResult(
    string ServerId,
    string ToolName,
    bool IsError,
    [property: Obsolete("Use Content, IsError, IsTruncated, and Reason. ResultJson is retained only for compatibility.")]
    string ResultJson,
    bool IsTruncated)
{
    /// <summary>Normalized top-level MCP content. An empty array denotes no safely usable content.</summary>
    public JsonElement Content { get; init; } = JsonSerializer.SerializeToElement(Array.Empty<object>());

    /// <summary>Stable outcome metadata: completed, tool_failed, truncated, or invalid_result.</summary>
    public string? Reason { get; init; }
}

/// <summary>Configuration-only status that does not start a child MCP process.</summary>
public sealed record McpClientStatus(bool Enabled, IReadOnlyList<string> ConfiguredServerIds);

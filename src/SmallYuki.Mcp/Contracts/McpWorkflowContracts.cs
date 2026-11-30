using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>An explicit local MCP task; server/project identities are supplied by the caller, never inferred from model prose.</summary>
public sealed record McpWorkflowRequest(string Kind, string ServerId, string Question,
    string? ProjectId = null, string? Query = null, string? SpaceId = null, string? ProjectName = null);

/// <summary>Host-owned source identity. A citation identifies supplied evidence, not the semantic truth of generated prose.</summary>
public sealed record McpWorkflowSource(string Id, string ServerId, string ToolName, string? File = null,
    int? Line = null, string? NodeId = null, string? SnapshotId = null);

/// <summary>A fixed host receipt, without tool arguments, raw replies, model reasoning or credentials.</summary>
public sealed record McpWorkflowCall(string ServerId, string ToolName, string Status);

/// <summary>Visible workflow output with independent execution receipts and an optional protected static-site proposal.</summary>
public sealed record McpWorkflowResult(string Status, string Answer, IReadOnlyList<McpWorkflowSource> Sources,
    IReadOnlyList<McpWorkflowCall> Calls, string? Error = null, SimpleAppProposal? Proposal = null, McpWorkflowScope? Scope = null,
    McpWorkflowPattern? Pattern = null);

/// <summary>Bound host recipe and fresh schema identity; descriptive metadata, never a tool grant or a resume token.</summary>
public sealed record McpWorkflowPattern(string Id, string SchemaFingerprint, IReadOnlyList<string> Stages, int MaximumCalls);

/// <summary>Confirmed Atlas binding for a single UI chat; it is navigation state, never a tool grant.</summary>
public sealed record McpWorkflowScope(string ServerId, string ProjectId, string? ProjectName,
    string SnapshotId, string Kind, string? Query = null);

/// <summary>Addressed, read-granted session. Implementations recheck grants and target pins before each call.</summary>
public interface IMcpWorkflowReadSession
{
    /// <summary>Returns only fresh advertised tools that have exact operator-reviewed read grants.</summary>
    Task<IReadOnlyList<ApprovedMcpTool>> ListAsync(CancellationToken token);
    /// <summary>Dispatches one granted read with structured arguments; it never retries ambiguous execution.</summary>
    Task<ApprovedMcpToolResult> CallAsync(string toolName, JsonElement arguments, CancellationToken token);
}

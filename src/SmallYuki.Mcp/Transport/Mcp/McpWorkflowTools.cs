using System.ComponentModel;
using ModelContextProtocol.Server;

namespace SmallYuki.Mcp;

/// <summary>Explicit workflow entry point; no server installation, grant mutation, shell or arbitrary file write is exposed.</summary>
[McpServerToolType]
public static class McpWorkflowTools
{
    /// <summary>Runs one addressed read workflow with host-owned transitions, budgets and citations.</summary>
    [McpServerTool(Name = "run_mcp_task", Title = "Run bounded MCP task", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Use configured local MCP reads for atlas code questions, api method descriptions, tasks summaries, design-guided static-site previews, or a generic read tool. Requires exact operator read grants pinned to target configuration. Kinds: atlas|api|atlas-project|tasks|design|read. Atlas/api require projectId and query. atlas-project resolves an exact projectName or configured projectId for a bounded project overview. Generic reads expose one selected schema; no model-driven writes or server configuration. <=6 dispatches, 90s deadline. Site output is a protected preview, not applied files or design qualification.")]
    public static Task<McpWorkflowResult> RunAsync(McpWorkflowService service, McpWorkflowRequest request, CancellationToken token) =>
        service.RunAsync(request, token);
}

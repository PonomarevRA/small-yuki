using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Binds host-reviewed recipes to fresh read-granted MCP schemas before model selection or dispatch.
/// </summary>
internal static class McpWorkflowPatterns
{
    /// <summary>
    /// Prepares the selected recipe from live descriptors; a recipe never creates a permission or infers tool semantics.
    /// </summary>
    /// <param name="kind">Validated host workflow kind.</param>
    /// <param name="tools">Fresh advertised descriptors already filtered by exact read grants.</param>
    /// <returns>A schema-versioned execution receipt with bounded steps.</returns>
    /// <exception cref="InvalidOperationException">A required tool or its argument schema is unavailable.</exception>
    internal static McpWorkflowPattern Bind(string kind, IReadOnlyList<ApprovedMcpTool> tools)
    {
        var (required, stages, limit) = kind switch
        {
            "atlas-callers" => (new[] { "list_projects", "search_nodes", "describe_node" },
                new[] { "resolve-project", "find-target", "read-source", "read-incoming-if-granted", "render-evidence" }, 8),
            "atlas-project" => (new[] { "list_projects", "search_nodes" },
                new[] { "resolve-project", "search-representatives", "answer-with-sources" }, 6),
            "atlas" or "api" => (new[] { "search_nodes", "describe_node" },
                new[] { "find-symbol", "select-method", "read-source", "answer-with-sources" }, 6),
            "tasks" => (new[] { "tasks_list", "tasks_get" },
                new[] { "list-tasks", "select-task", "read-task", "answer-with-sources" }, 6),
            "design" => (new[] { "design_brief", "design_rule_section" },
                new[] { "read-brief", "read-rules", "prepare-preview" }, 6),
            _ => (Array.Empty<string>(), new[] { "select-granted-tool", "validate-arguments", "read", "answer-with-sources" }, 6)
        };
        foreach (var name in required)
        {
            var tool = tools.SingleOrDefault(item => item.Name == name)
                ?? throw new InvalidOperationException("mcp_tool_not_read_granted");
            if (tool.InputSchema is not { ValueKind: JsonValueKind.Object })
                throw new InvalidOperationException("mcp_schema_missing");
        }
        // No process-wide plan cache: reconnects, changed grants and changed schemas rebind on every run.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var tool in tools.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            var descriptor = JsonSerializer.Serialize(new { tool.Name, Schema = tool.InputSchema });
            hash.AppendData(Encoding.UTF8.GetBytes(descriptor + "\n"));
        }
        return new("mcp/" + kind + "/v1", Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), stages, limit);
    }
}

using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>One bounded workflow's fresh schemas, execution budget and host-owned receipts.</summary>
internal sealed class McpWorkflowRun(IMcpWorkflowReadSession session, string serverId)
{
    private IReadOnlyList<ApprovedMcpTool> _tools = [];
    internal List<McpWorkflowCall> Calls { get; } = [];
    internal List<McpWorkflowSource> Sources { get; } = [];
    internal IReadOnlyList<ApprovedMcpTool> Tools => _tools;
    internal McpWorkflowScope? Scope { get; set; }
    internal string? PartialAnswer { get; set; }
    internal McpWorkflowPattern? Pattern { get; private set; }

    /// <summary>Binds a known recipe after fresh discovery, before executing any of its tools.</summary>
    internal void Bind(string kind) => Pattern = McpWorkflowPatterns.Bind(kind, _tools);

    /// <summary>Loads only read-granted descriptors; an empty catalog does not call the model or infer permission.</summary>
    internal async Task InitializeAsync(CancellationToken token)
    {
        _tools = await McpWorkflowAwait.ResultAsync(session.ListAsync(token), token);
        if (_tools.Count == 0) throw new InvalidOperationException("mcp_no_read_grants");
    }

    /// <summary>Checks advertised schema and the configured bounded call cap before dispatch; retains only normalized successful text.</summary>
    /// <param name="name">Exact recipe or model-selected tool name.</param>
    /// <param name="arguments">Bounded JSON object from host bindings or the selected tool's argument stage.</param>
    /// <param name="token">Whole-run cancellation.</param>
    /// <returns>Normalized text blocks without executing links, resources or media.</returns>
    internal async Task<string> ReadAsync(string name, JsonElement arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Calls.Count >= (Pattern?.MaximumCalls ?? 6)) throw new InvalidOperationException("mcp_step_limit");
        var tool = _tools.SingleOrDefault(item => item.Name == name)
            ?? throw new InvalidOperationException("mcp_tool_not_read_granted");
        if (arguments.GetRawText().Length > 8_000 || tool.InputSchema is not { } schema || !McpArguments.Valid(arguments, schema))
            throw new InvalidOperationException("mcp_invalid_arguments");
        var receipt = new McpWorkflowCall(serverId, name, "dispatch_unknown");
        Calls.Add(receipt);
        var result = await McpWorkflowAwait.ResultAsync(session.CallAsync(name, arguments, token), token);
        token.ThrowIfCancellationRequested();
        var status = result.IsTruncated ? "truncated" : result.IsError ? "tool_failed" : result.Reason ?? "invalid_result";
        Calls[^1] = receipt with { Status = status };
        if (status != "completed") throw new InvalidOperationException("mcp_read_not_completed");
        var parts = new List<string>();
        var length = 0;
        foreach (var block in result.Content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out var type) || type.GetString() != "text" ||
                !block.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException("mcp_nontext_result");
            var value = text.GetString()!;
            length += value.Length;
            if (length > 90_000) throw new InvalidOperationException("mcp_result_limit");
            parts.Add(value);
        }
        if (parts.Count == 0) throw new InvalidOperationException("mcp_empty_result");
        return string.Join('\n', parts);
    }

    /// <summary>Adds a source from confirmed tool execution; source fields never come from the final model answer.</summary>
    internal McpWorkflowSource Source(string tool, string? file = null, int? line = null, string? node = null, string? snapshot = null)
    {
        var source = new McpWorkflowSource("S" + (Sources.Count + 1), serverId, tool, file, line, node, snapshot);
        Sources.Add(source);
        return source;
    }
}

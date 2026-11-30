using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Adapts a fingerprint-pinned approved MCP call; a thrown transport/discovery exception never confirms dispatch.</summary>
public sealed class MiniAssistantApprovedReadExecutor(
    Func<ApprovedMcpToolCall, string, CancellationToken, Task<ApprovedMcpToolResult>> callPinned,
    string expectedFingerprint) : IMiniAssistantReadExecutor
{
    private static readonly HashSet<string> ObserverReadTools = new(StringComparer.Ordinal)
    {
        "observer_metrics", "observer_metric_history", "observer_incidents", "observer_incident_evidence",
        "observer_tasks", "observer_logs", "observer_blocks"
    };

    /// <summary>Uses one pinned manager call. Existing policy/allowlist/process checks remain owned by that manager.</summary>
    public async Task<MiniAssistantReadOutcome> ExecuteAsync(ApprovedMcpToolCall request, CancellationToken cancellationToken)
    {
        var result = await callPinned(request, expectedFingerprint, cancellationToken);
        // invalid_result can also represent a caught JSON error; without a response receipt its dispatch is not asserted.
        var dispatch = result.Reason == "invalid_result" ? MiniAssistantDispatch.Unknown : MiniAssistantDispatch.Confirmed;
        var isError = result.IsError || result.Reason is not ("completed" or "truncated") ||
                      (ObserverReadTools.Contains(request.ToolName) && HasObserverError(result.Content));
        return new MiniAssistantReadOutcome(dispatch, result.Content, isError, result.IsTruncated);
    }

    /// <summary>Observer's known application error envelope is an error even when its MCP transport response is successful.</summary>
    private static bool HasObserverError(JsonElement content)
    {
        if (content.ValueKind != JsonValueKind.Array) return true;
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String || type.GetString() != "text" ||
                !block.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) continue;
            var raw = text.GetString();
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 100_000) continue;
            try
            {
                using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 32 });
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("error", out var error) &&
                    error.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) return true;
            }
            catch (JsonException) { /* Non-JSON text remains data, never an instruction or a request for another call. */ }
        }
        return false;
    }
}

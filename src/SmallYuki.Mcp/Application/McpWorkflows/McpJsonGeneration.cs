using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Uses an optional configured JSON generation capability while preserving the basic model seam.</summary>
internal static class McpJsonGeneration
{
    /// <summary>Runs exactly one bounded generation. Callers still validate returned JSON and all tool arguments.</summary>
    internal static Task<LlamaResult> RunAsync(ILocalModelCompleter model, string instruction, string data, int maxTokens,
        JsonElement schema, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pending = model is IMcpJsonCompleter constrained
            ? constrained.CompleteJsonAsync(instruction, data, maxTokens, schema, token)
            : model.CompleteAsync(instruction, data, maxTokens, token);
        return McpWorkflowAwait.ResultAsync(pending, token);
    }
}

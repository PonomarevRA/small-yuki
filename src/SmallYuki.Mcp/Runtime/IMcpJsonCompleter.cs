using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Optional structured-generation seam; endpoint capability is host configuration, never a model claim.</summary>
internal interface IMcpJsonCompleter
{
    /// <summary>Runs one generation using the configured schema support, without fallback or a second hidden request.</summary>
    Task<LlamaResult> CompleteJsonAsync(string instruction, string data, int maxTokens, JsonElement schema, CancellationToken token);
}

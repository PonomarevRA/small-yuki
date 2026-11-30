using System.Net.Http.Json;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Checks the rendered input and the wire output reserve against the configured model window.</summary>
internal static class LlamaPromptBudget
{
    /// <summary>Measures an ordinary generation using the same loopback server and messages as the completion.</summary>
    internal static async Task<int> EnsureFitsAsync(HttpClient http, LlamaCompletionRequest request, int window, CancellationToken token)
    {
        using var template = await http.PostAsJsonAsync("/apply-template", new
        {
            messages = request.Messages,
            chat_template_kwargs = request.ChatTemplateKwargs,
            add_generation_prompt = true
        }, token);
        template.EnsureSuccessStatusCode();
        using var rendered = await template.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: token);
        if (rendered is null || !rendered.RootElement.TryGetProperty("prompt", out var prompt) ||
            prompt.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(prompt.GetString()))
            throw new InvalidOperationException("The runtime returned no rendered prompt.");

        using var response = await http.PostAsJsonAsync("/tokenize", new
        {
            content = prompt.GetString(),
            add_special = true,
            parse_special = true
        }, token);
        response.EnsureSuccessStatusCode();
        using var encoded = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: token);
        if (encoded is null || !encoded.RootElement.TryGetProperty("tokens", out var tokens) ||
            tokens.ValueKind != JsonValueKind.Array || tokens.GetArrayLength() == 0)
            throw new InvalidOperationException("The runtime returned no prompt tokens.");
        var count = tokens.GetArrayLength();
        if ((long)count + request.MaxTokens > window)
            throw new InvalidOperationException("The rendered prompt and output reserve exceed the configured context window.");
        return count;
    }
}

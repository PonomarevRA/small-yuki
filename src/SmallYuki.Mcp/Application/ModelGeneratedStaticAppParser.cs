using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Extracts the narrowly scoped static-app source contract from a local-model response.</summary>
internal static class ModelGeneratedStaticAppParser
{
    public static IReadOnlyList<GeneratedStaticAppFile> Parse(string? response)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            throw new InvalidOperationException("Yuki returned no source code. No files were prepared.");
        }

        var json = ExtractJson(response);
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("Yuki did not return the required files array. No files were prepared.");
            }

            return files.EnumerateArray().Select(file =>
            {
                if (!file.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String ||
                    !file.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidOperationException("Each generated file must contain string path and content fields.");
                }

                return new GeneratedStaticAppFile(path.GetString()!, content.GetString()!);
            }).ToArray();
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("Yuki returned invalid source JSON. No files were prepared; try again.", exception);
        }
    }

    private static string ExtractJson(string response)
    {
        var trimmed = response.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var newline = trimmed.IndexOf('\n');
            var closingFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (newline >= 0 && closingFence > newline)
            {
                trimmed = trimmed[(newline + 1)..closingFence].Trim();
            }
        }

        var first = trimmed.IndexOf('{');
        var last = trimmed.LastIndexOf('}');
        return first >= 0 && last > first ? trimmed[first..(last + 1)] : trimmed;
    }
}

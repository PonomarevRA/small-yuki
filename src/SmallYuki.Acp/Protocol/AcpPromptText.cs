using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Acp;

/// <summary>Extracts textual ACP content while deliberately ignoring non-text client payloads.</summary>
internal static class AcpPromptText
{
    public static string Extract(JsonElement parameters)
    {
        var fragments = new List<string>();
        Collect(parameters, fragments);
        return TextLimits.Require(string.Join("\n", fragments), "prompt", TextLimits.SummaryMaximum);
    }

    private static void Collect(JsonElement element, List<string> fragments)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
            {
                fragments.Add(text.GetString() ?? string.Empty);
            }

            foreach (var property in element.EnumerateObject())
            {
                if (property.Name != "text")
                {
                    Collect(property.Value, fragments);
                }
            }
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                Collect(item, fragments);
            }
        }
    }
}

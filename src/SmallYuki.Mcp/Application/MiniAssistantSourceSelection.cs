using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Closed operation for selecting references from one caller-supplied candidate packet.</summary>
internal static class MiniAssistantSourceSelection
{
    internal const string Kind = "select_source_ids";
    private static readonly HashSet<string> KnownIds =
        Enumerable.Range(1, 16).Select(index => $"S{index}").ToHashSet(StringComparer.Ordinal);

    /// <summary>Validates the request-local allowlist before any model call.</summary>
    internal static bool ValidCandidates(string[]? ids) =>
        ids is { Length: >= 1 and <= 16 } && ids.All(KnownIds.Contains) &&
        ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;

    /// <summary>Builds the bounded response schema from the request-local allowlist.</summary>
    internal static LlamaJsonConstraint Constraint(string[] ids) => new(new
    {
        type = "json_schema",
        json_schema = new
        {
            name = "source_ids",
            strict = true,
            schema = new
            {
                type = "object",
                required = new[] { "ids" },
                additionalProperties = false,
                properties = new
                {
                    ids = new { type = "array", minItems = 1, maxItems = ids.Length,
                        items = new { type = "string", @enum = ids } }
                }
            }
        }
    });

    /// <summary>Checks final JSON independently of the runtime grammar and rejects duplicate or foreign IDs.</summary>
    internal static bool ValidOutput(string content, string[] candidates)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("ids", out var ids) || ids.ValueKind != JsonValueKind.Array ||
                ids.GetArrayLength() == 0 || ids.GetArrayLength() > candidates.Length)
                return false;

            var remaining = candidates.ToHashSet(StringComparer.Ordinal);
            foreach (var id in ids.EnumerateArray())
            {
                if (id.ValueKind != JsonValueKind.String || !remaining.Remove(id.GetString()!)) return false;
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

/// <summary>Optional capability for one constrained selection with the short local model profile.</summary>
internal interface ISourceSelectionCompleter
{
    Task<LlamaResult> SelectSourceIdsAsync(string input, string[] candidates, int maxTokens, CancellationToken cancellationToken);
}

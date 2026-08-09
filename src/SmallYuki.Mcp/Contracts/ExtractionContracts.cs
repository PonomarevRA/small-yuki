using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Content-free diagnostic returned when a local extraction response cannot be repaired into the fixed schema.
/// The identifier is generated for this request only and must not be persisted as history, memory, or telemetry.
/// </summary>
public sealed record ExtractionDiagnostic(string Code, string Stage, string DiagnosticId, bool RepairAttempted);

/// <summary>Closed validation contract for all <c>extract_items</c> kinds.</summary>
internal static class ExtractionSchemas
{
    private const int MaximumItems = 32;
    private const int MaximumValueCharacters = 600;
    private const int MaximumEvidenceCharacters = 1_200;

    /// <summary>
    /// Parses one model response and requires an array of objects with exactly value, evidence, and confidence.
    /// The selected extraction kind controls prompt semantics only; its output shape is intentionally stable.
    /// </summary>
    public static bool TryValidate(string content, bool isTruncated, out JsonElement items, out string diagnosticCode)
    {
        items = default;
        diagnosticCode = isTruncated ? "truncated" : "invalid-json";
        if (isTruncated)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(content, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                diagnosticCode = "schema-invalid";
                return false;
            }

            var entries = document.RootElement.EnumerateArray().ToArray();
            if (entries.Length > MaximumItems || entries.Any(item => !IsItem(item)))
            {
                diagnosticCode = "schema-invalid";
                return false;
            }

            items = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Creates an empty array for a failed result without exposing a model response.</summary>
    public static JsonElement EmptyItems()
    {
        using var document = JsonDocument.Parse("[]");
        return document.RootElement.Clone();
    }

    private static bool IsItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var properties = item.EnumerateObject().ToArray();
        if (properties.Length != 3 || properties.Any(property => property.Name is not ("value" or "evidence" or "confidence")))
        {
            return false;
        }

        var values = properties.ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
        return values.ContainsKey("value") && values.ContainsKey("evidence") && values.ContainsKey("confidence") &&
               Text(values["value"], MaximumValueCharacters) &&
               Text(values["evidence"], MaximumEvidenceCharacters) &&
               Confidence(values["confidence"]);
    }

    private static bool Text(JsonElement value, int maximum) =>
        value.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(value.GetString()) &&
        value.GetString()!.Length <= maximum;

    private static bool Confidence(JsonElement value) =>
        value.ValueKind == JsonValueKind.String &&
        value.GetString() is "high" or "medium" or "low";
}

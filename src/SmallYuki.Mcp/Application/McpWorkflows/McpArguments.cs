using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Validates the bounded JSON-schema subset used by small-model MCP reads; unsupported references fail closed.</summary>
internal static class McpArguments
{
    /// <summary>Checks object arguments and declared types/required fields/enums/bounds before read dispatch.</summary>
    /// <param name="value">Model or host argument object.</param>
    /// <param name="schema">Fresh advertised tool schema; it never grants authority.</param>
    /// <returns>True when all supported constraints pass; false for unsupported references or malformed schema.</returns>
    internal static bool Valid(JsonElement value, JsonElement schema) =>
        value.ValueKind == JsonValueKind.Object && Check(value, schema, 0);

    /// <summary>Recursively checks bounded supported constraints without resolving external schemas or executing annotations.</summary>
    private static bool Check(JsonElement value, JsonElement schema, int depth)
    {
        if (depth > 10 || schema.ValueKind != JsonValueKind.Object) return false;
        foreach (var keyword in schema.EnumerateObject())
            if (!SupportedKeyword(keyword.Name)) return false;
        foreach (var union in new[] { "anyOf", "oneOf" })
        {
            if (!schema.TryGetProperty(union, out var alternatives)) continue;
            if (alternatives.ValueKind != JsonValueKind.Array || alternatives.GetArrayLength() > 16) return false;
            var matches = 0;
            foreach (var option in alternatives.EnumerateArray()) if (Check(value, option, depth + 1)) matches++;
            if (matches == 0 || (union == "oneOf" && matches != 1)) return false;
        }
        if (schema.TryGetProperty("enum", out var choices) &&
            (choices.ValueKind != JsonValueKind.Array || !choices.EnumerateArray().Any(item => JsonElement.DeepEquals(item, value)))) return false;
        if (schema.TryGetProperty("type", out var type) && !TypeMatches(value, type)) return false;
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (schema.TryGetProperty("required", out var required))
            {
                if (required.ValueKind != JsonValueKind.Array) return false;
                foreach (var name in required.EnumerateArray())
                    if (name.ValueKind != JsonValueKind.String || !value.TryGetProperty(name.GetString()!, out _)) return false;
            }
            schema.TryGetProperty("properties", out var properties);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) return false;
                if (properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(property.Name, out var child))
                {
                    if (!Check(property.Value, child, depth + 1)) return false;
                }
                else if (schema.TryGetProperty("additionalProperties", out var additional))
                {
                    if (additional.ValueKind == JsonValueKind.False) return false;
                    if (additional.ValueKind == JsonValueKind.Object && !Check(property.Value, additional, depth + 1)) return false;
                }
            }
        }
        if (value.ValueKind == JsonValueKind.Array)
        {
            if (!Bound(schema, "minItems", value.GetArrayLength(), minimum: true) || !Bound(schema, "maxItems", value.GetArrayLength(), minimum: false)) return false;
            if (schema.TryGetProperty("items", out var itemSchema))
                foreach (var item in value.EnumerateArray()) if (!Check(item, itemSchema, depth + 1)) return false;
        }
        if (value.ValueKind == JsonValueKind.String)
        {
            var length = value.GetString()!.Length;
            if (!Bound(schema, "minLength", length, true) || !Bound(schema, "maxLength", length, false)) return false;
            // These constraints need a complete schema engine, so unsupported formats are not guessed.
            if (schema.TryGetProperty("pattern", out _) || schema.TryGetProperty("format", out _)) return false;
        }
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) &&
            (!Bound(schema, "minimum", number, true) || !Bound(schema, "maximum", number, false))) return false;
        return true;
    }

    /// <summary>Rejects unsupported validation assertions instead of silently claiming full JSON Schema validation.</summary>
    private static bool SupportedKeyword(string key) => key is
        "$schema" or "$id" or "$comment" or "$defs" or "definitions" or
        "title" or "description" or "default" or "examples" or "deprecated" or "readOnly" or "writeOnly" or
        "type" or "enum" or "anyOf" or "oneOf" or "properties" or "required" or "additionalProperties" or
        "items" or "minItems" or "maxItems" or "minLength" or "maxLength" or "minimum" or "maximum" ||
        key.StartsWith("x-", StringComparison.Ordinal);

    /// <summary>Matches JSON primitive kinds or a bounded union of kinds.</summary>
    private static bool TypeMatches(JsonElement value, JsonElement type)
    {
        if (type.ValueKind == JsonValueKind.Array) return type.EnumerateArray().Any(item => TypeMatches(value, item));
        if (type.ValueKind != JsonValueKind.String) return false;
        return type.GetString() switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "string" => value.ValueKind == JsonValueKind.String,
            "number" => value.ValueKind == JsonValueKind.Number,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "null" => value.ValueKind == JsonValueKind.Null,
            _ => false
        };
    }

    /// <summary>Applies an inclusive numeric bound if one is advertised.</summary>
    private static bool Bound(JsonElement schema, string key, double value, bool minimum) =>
        !schema.TryGetProperty(key, out var limit) ||
        (limit.ValueKind == JsonValueKind.Number && limit.TryGetDouble(out var number) && (minimum ? value >= number : value <= number));
}

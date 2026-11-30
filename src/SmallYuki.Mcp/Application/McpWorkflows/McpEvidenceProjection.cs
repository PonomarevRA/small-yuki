using System.Text;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Projects tool evidence deterministically so a weak model does not receive giant metadata trees or instructions from descriptions.</summary>
internal static class McpEvidenceProjection
{
    /// <summary>Serializes selected substantive fields into a bounded source block and explicitly marks any projection limit.</summary>
    internal static string Node(JsonElement node, int limit)
    {
        var text = new StringBuilder();
        if (node.TryGetProperty("signature", out var signature)) text.AppendLine(signature.GetString());
        if (node.TryGetProperty("documentation", out var docs) && docs.TryGetProperty("summary", out var summary))
            text.AppendLine(summary.GetString());
        if (node.TryGetProperty("methodFlow", out var methodFlow)) AppendOperations(methodFlow, text, 0);
        else if (node.TryGetProperty("controlFlow", out var flow) && flow.TryGetProperty("terminals", out var terminals))
            foreach (var terminal in terminals.EnumerateArray())
                if (terminal.TryGetProperty("text", out var statement)) text.AppendLine(statement.GetString());
        if (!node.TryGetProperty("methodFlow", out _) && text.Length < limit && node.TryGetProperty("events", out var events))
            foreach (var call in events.EnumerateArray().Take(12))
                if (call.TryGetProperty("sourceExpression", out var expression)) text.AppendLine(expression.GetString());
                else if (call.TryGetProperty("text", out var statement)) text.AppendLine(statement.GetString());
        return Bounded(text.ToString(), limit);
    }

    /// <summary>Collects actual source operations, omitting bulky AST coordinates and duplicate call metadata.</summary>
    private static void AppendOperations(JsonElement element, StringBuilder text, int depth)
    {
        if (depth > 12 || text.Length > 8_000) return;
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray()) AppendOperations(child, text, depth + 1);
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("sourceStatement", out var source) && source.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(source.GetString()))
                text.AppendLine(source.GetString());
            else if (element.TryGetProperty("kind", out var kind) && kind.GetString() != "call" &&
                element.TryGetProperty("label", out var label) && label.ValueKind == JsonValueKind.String)
                text.AppendLine(label.GetString());
            if (element.TryGetProperty("condition", out var condition) && condition.ValueKind == JsonValueKind.String)
                text.AppendLine("if (" + condition.GetString() + ")");
            foreach (var key in new[] { "steps", "arms", "then", "else", "body" })
                if (element.TryGetProperty(key, out var children)) AppendOperations(children, text, depth + 1);
        }
    }

    /// <summary>Keeps initial evidence characters, making omitted content explicit rather than implying full coverage.</summary>
    internal static string Bounded(string text, int limit)
    {
        if (text.Length <= limit) return text;
        const string marker = "\n[Host projection limit: omitted source is unknown.]";
        var end = Math.Max(0, limit - marker.Length);
        if (end > 0 && char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end] + marker;
    }

    /// <summary>Requires an actual JSON object from a service-specific recipe.</summary>
    internal static JsonElement Object(string text)
    {
        using var parsed = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 });
        if (parsed.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("mcp_expected_object");
        return parsed.RootElement.Clone();
    }
}

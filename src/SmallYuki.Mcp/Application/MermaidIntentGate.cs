using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>Routes explicit Mermaid commands and natural diagram requests before generic orchestration.</summary>
public static class MermaidIntentGate
{
    private static readonly Regex NaturalFlowchart = new(
        @"^(?:можешь\s+)?(?:создай|создать|построй|построить|сделай|сгенерируй|нарисуй)\s+(?:mermaid\s+)?(?:диаграмм(?:у|ы)?|блок[\s-]?схем(?:у|ы)?|flowchart|sequence\s+diagram)(?:\s*[-:]\s*|\s+(?:для\s+)?)(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex NaturalMermaid = new(
        @"^(?:можешь\s+)?(?:создай|создать|построй|построить|сделай|сгенерируй)\s+mermaid(?:\s*[-:]\s*|\s+(?:диаграмм(?:у|ы)?\s+)?(?:для\s+)?)(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    public static bool TrySelect(string? message, out MermaidIntent intent)
    {
        intent = default!;
        var text = message?.Trim() ?? string.Empty;
        if (text.StartsWith("/mermaid ", StringComparison.OrdinalIgnoreCase))
        {
            return TryCreate(CollapseWhitespace(text[9..]), MermaidDiagramKind.Auto, out intent);
        }

        if (text.StartsWith("/diagram ", StringComparison.OrdinalIgnoreCase))
        {
            return TryCreate(CollapseWhitespace(text[9..]), MermaidDiagramKind.Auto, out intent);
        }

        if (NaturalMermaid.Match(text) is { Success: true } mermaidMatch)
        {
            return TryCreate(CollapseWhitespace(mermaidMatch.Groups[1].Value), MermaidDiagramKind.Auto, out intent);
        }

        if (NaturalFlowchart.Match(text) is { Success: true } flowMatch)
        {
            var body = CollapseWhitespace(flowMatch.Groups[1].Value);
            var kind = InferKind(text, body);
            return TryCreate(body, kind, out intent);
        }

        if (ContainsStandaloneKeyword(text))
        {
            return TryCreate(text, InferKind(text, text), out intent);
        }

        return false;
    }

    private static bool ContainsStandaloneKeyword(string text)
    {
        if (text.StartsWith("/mermaid", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("/diagram", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return text.Contains("mermaid", StringComparison.OrdinalIgnoreCase) &&
               (text.Contains("диаграм", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("flowchart", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("sequence diagram", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("блок-схем", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("блок схем", StringComparison.OrdinalIgnoreCase));
    }

    private static MermaidDiagramKind InferKind(string fullText, string body)
    {
        // The Control renderer contract deliberately exposes only the verified flowchart subset.
        return MermaidDiagramKind.Flowchart;
    }

    private static bool TryCreate(string description, MermaidDiagramKind kind, out MermaidIntent intent)
    {
        intent = default!;
        description = CollapseWhitespace(description);
        if (description.Length is < 3 or > 900)
        {
            return false;
        }

        intent = new(description, kind);
        return true;
    }

    private static string CollapseWhitespace(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

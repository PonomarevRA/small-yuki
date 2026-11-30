using System.Text;

namespace SmallYuki.Mcp;

/// <summary>Closed, host-owned icons for a few literal primitive subjects. No user SVG, assets, or fuzzy matching enter this path.</summary>
internal static class HostIconTemplateCatalog
{
    private static readonly IReadOnlyDictionary<string, string[]> Templates = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["lighthouse"] = [
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M20 54h24L40 24H24Z\" fill=\"#24324a\"/><rect x=\"22\" y=\"17\" width=\"20\" height=\"8\" fill=\"#b6502b\"/><path d=\"M18 14h28\" stroke=\"#24324a\" stroke-width=\"3\"/><path d=\"M14 56h36\" stroke=\"#24324a\" stroke-width=\"4\"/></svg>",
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M22 53h20L39 25H25Z\" fill=\"none\" stroke=\"#24324a\" stroke-width=\"4\"/><circle cx=\"32\" cy=\"20\" r=\"7\" fill=\"#b6502b\"/><path d=\"M12 56h40M18 13l5 4M46 13l-5 4\" stroke=\"#24324a\" stroke-width=\"3\"/></svg>"],
        ["compass"] = [
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><circle cx=\"32\" cy=\"32\" r=\"22\" fill=\"none\" stroke=\"#24324a\" stroke-width=\"4\"/><path d=\"M39 25l-5 14-8 3 5-14Z\" fill=\"#b6502b\"/><circle cx=\"32\" cy=\"32\" r=\"3\" fill=\"#24324a\"/></svg>",
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><circle cx=\"32\" cy=\"32\" r=\"21\" fill=\"#fff\" stroke=\"#24324a\" stroke-width=\"4\"/><path d=\"M32 13v6M32 45v6M13 32h6M45 32h6\" stroke=\"#24324a\" stroke-width=\"3\"/><path d=\"M42 22L34 36l-12 6 8-14Z\" fill=\"#b6502b\"/></svg>"],
        ["gear"] = [
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M28 10h8l2 7 6 3 6-3 5 6-4 5 2 7 7 2v8l-7 2-2 7 4 5-5 6-6-3-6 3-2 7h-8l-2-7-6-3-6 3-5-6 4-5-2-7-7-2v-8l7-2 2-7-4-5 5-6 6 3 6-3Z\" fill=\"#24324a\"/><circle cx=\"32\" cy=\"32\" r=\"9\" fill=\"#fff\"/></svg>",
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M25 12h14v7l6 3 5-4 7 7-4 5 3 6h7v14h-7l-3 6 4 5-7 7-5-4-6 3v7H25v-7l-6-3-5 4-7-7 4-5-3-6H1V36h7l3-6-4-5 7-7 5 4 6-3Z\" fill=\"none\" stroke=\"#24324a\" stroke-width=\"3\"/><circle cx=\"32\" cy=\"43\" r=\"8\" fill=\"#b6502b\"/></svg>"],
        ["fish"] = [
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M12 32c8-13 25-16 36 0-11 16-28 13-36 0Z\" fill=\"#b6502b\"/><path d=\"M48 32l10-9v18Z\" fill=\"#24324a\"/><circle cx=\"23\" cy=\"29\" r=\"3\" fill=\"#fff\"/><path d=\"M30 20l5-7 5 8\" fill=\"none\" stroke=\"#24324a\" stroke-width=\"3\"/></svg>",
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><ellipse cx=\"29\" cy=\"32\" rx=\"19\" ry=\"13\" fill=\"none\" stroke=\"#24324a\" stroke-width=\"4\"/><path d=\"M46 32l11-10v20Z\" fill=\"#b6502b\"/><circle cx=\"20\" cy=\"28\" r=\"3\" fill=\"#24324a\"/><path d=\"M30 19l6-7 4 9\" fill=\"#b6502b\"/></svg>"],
        ["cat"] = [
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M16 28 20 10l12 9 12-9 4 18v17c-8 12-24 12-32 0Z\" fill=\"#b6502b\"/><circle cx=\"26\" cy=\"33\" r=\"3\" fill=\"#24324a\"/><circle cx=\"38\" cy=\"33\" r=\"3\" fill=\"#24324a\"/><path d=\"M32 39l-3 3h6Z M18 40h10M36 40h10M18 45h10M36 45h10\" fill=\"none\" stroke=\"#24324a\" stroke-width=\"2\"/></svg>",
            "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M17 25 22 9l10 10L42 9l5 16v20c-7 11-23 11-30 0Z\" fill=\"none\" stroke=\"#24324a\" stroke-width=\"4\"/><ellipse cx=\"26\" cy=\"33\" rx=\"2\" ry=\"4\" fill=\"#24324a\"/><ellipse cx=\"38\" cy=\"33\" rx=\"2\" ry=\"4\" fill=\"#24324a\"/><path d=\"M32 40l-3 3h6ZM17 41h10M37 41h10\" fill=\"none\" stroke=\"#b6502b\" stroke-width=\"3\"/></svg>"]
    };

    public static bool TryCreate(IconIntent intent, out IReadOnlyList<IconVariant> variants)
    {
        variants = [];
        if (!TryKey(intent.Description, out var key) || !Templates.TryGetValue(key, out var sources)) return false;
        var result = new List<IconVariant>(intent.VariantCount);
        for (var index = 0; index < intent.VariantCount; index++)
        {
            try
            {
                var svg = IconGenerationService.NormalizeSvg(sources[index % sources.Length]);
                if (IconSvgGeometryGuard.IsLikelyGenericPlaceholder(svg, out _)) return false;
                result.Add(new IconVariant($"host-{key}-{index + 1}", $"Вариант {index + 1}", "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)), Provenance: "host-template"));
            }
            catch (InvalidOperationException) { variants = []; return false; }
        }
        variants = result;
        return true;
    }

    private static bool TryKey(string description, out string key)
    {
        key = description.Trim().ToLowerInvariant().Replace('ё', 'е');
        key = key switch
        {
            "маяк" or "маяк на скале" or "lighthouse" => "lighthouse",
            "компас" or "compass" => "compass",
            "шестеренка" or "шестерёнка" or "шестеренка настроек" or "шестерёнка настроек" or "gear" or "gear settings" or "settings" => "gear",
            "рыба" or "рыбка" or "рыбки" or "fish" => "fish",
            "котенок" or "котенка" or "котенку" or "котенком" or "котенке" or "котята" or "cat" or "kitten" => "cat",
            _ => string.Empty
        };
        return key.Length > 0;
    }
}

using System.Security;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SmallYuki.Mcp;

/// <summary>Deterministically lays out slide copy and a validated icon into one host-owned SVG.</summary>
internal static class IconSlideComposer
{
    private const int SlideWidth = 960;
    private const int SlideHeight = 540;

    public static string Compose(SlideCopy copy, string iconSvg)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(copy.Title);
        var iconInner = ExtractIconMarkup(iconSvg);
        var title = EscapeText(copy.Title);
        var bullets = copy.Bullets.Take(3).Select(EscapeText).ToArray();
        var bulletMarkup = string.Join(
            string.Empty,
            bullets.Select((bullet, index) =>
                $"""<text x="340" y="{196 + (index * 44)}" fill="#5a6475" font-size="22" font-family="sans-serif">{bullet}</text>"""));

        var slide = $"""
            <svg viewBox="0 0 {SlideWidth} {SlideHeight}" xmlns="http://www.w3.org/2000/svg">
            <rect x="0" y="0" width="{SlideWidth}" height="{SlideHeight}" fill="#f7f4ef"/>
            <rect x="36" y="36" width="888" height="468" rx="24" fill="#ffffff" stroke="#24324a" stroke-width="2"/>
            <rect x="72" y="96" width="220" height="220" rx="20" fill="#eef2f8" stroke="#c7d0df" stroke-width="2"/>
            <g transform="translate(98 122) scale(2.1)">{iconInner}</g>
            <text x="340" y="112" fill="#24324a" font-size="34" font-family="sans-serif">{title}</text>
            {bulletMarkup}
            </svg>
            """;

        return IconGenerationService.NormalizeSvg(slide);
    }

    internal static bool TryParseSlideCopy(string source, out SlideCopy copy)
    {
        copy = default!;
        var titleMatch = Regex.Match(source, @"(?m)^TITLE:\s*(.+)\s*$", RegexOptions.CultureInvariant);
        if (!titleMatch.Success) return false;

        var bullets = Regex.Matches(source, @"(?m)^-\s+(.+?)\s*$")
            .Select(match => match.Groups[1].Value.Trim())
            .Where(item => item.Length is >= 2 and <= 160)
            .Take(3)
            .ToArray();
        if (bullets.Length == 0) return false;

        copy = new SlideCopy(titleMatch.Groups[1].Value.Trim()[..Math.Min(titleMatch.Groups[1].Value.Trim().Length, 120)], bullets);
        return copy.Title.Length > 0;
    }

    internal static string FormatSlideText(SlideCopy copy)
    {
        var lines = new List<string> { copy.Title, string.Empty };
        lines.AddRange(copy.Bullets.Select(bullet => $"• {bullet}"));
        return string.Join('\n', lines);
    }

    private static string ExtractIconMarkup(string iconSvg)
    {
        var document = XDocument.Parse(iconSvg);
        var root = document.Root ?? throw new InvalidOperationException();
        if (root.Name.LocalName != "svg") throw new InvalidOperationException();
        return string.Concat(root.Elements().Select(element => element.ToString(SaveOptions.DisableFormatting)));
    }

    private static string EscapeText(string value) => SecurityElement.Escape(value.Trim()) ?? string.Empty;
}

internal sealed record SlideCopy(string Title, IReadOnlyList<string> Bullets);

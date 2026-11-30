using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>Routes explicit icon commands and slide sub-commands before generic scenario selection.</summary>
public static class IconIntentGate
{
    private static readonly Regex NaturalIconFirstLine = new(
        @"^(?:можешь\s+)?(?:создай|создать|сгенерируй)\s+иконку(?:\s*[-:]\s*|\s+)?(.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NaturalSlideCommand = new(
        @"^(?:можешь\s+)?(?:создай|создать|сделай|сгенерируй)\s+(?:слайд|slide)(?:\s*[-:]\s*|\s+(?:для\s+)?(?:презентаци(?:и|я)\s+)?)?(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex IconSubjectInSlide = new(
        @"иконк(?:а|ой|у|и|е)?\s+(?:для\s+)?(.+?)(?:\.|$|,|\s+и\s+|\s+с\s+текст)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex FeatureHeader = new(
        @"^отличительные\s+черты",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool TrySelect(string? message, out IconIntent intent)
    {
        intent = default!;
        var text = message?.Trim() ?? string.Empty;
        if (text.StartsWith("/slide ", StringComparison.OrdinalIgnoreCase))
        {
            return TryCreateSlide(CollapseWhitespace(text[7..]), text, out intent);
        }

        var variants = text.StartsWith("/icon2 ", StringComparison.OrdinalIgnoreCase) ? 2 : text.StartsWith("/icon ", StringComparison.OrdinalIgnoreCase) ? 3 : 0;
        if (variants > 0)
        {
            var body = text[(variants == 2 ? 7 : 6)..];
            return TryCreateStandalone(ParseSlashDescription(body), variants, ExtractRequestedFeatures(text), out intent);
        }

        if (NaturalSlideCommand.Match(text) is { Success: true } slideMatch)
        {
            var brief = CollapseWhitespace(slideMatch.Groups[1].Value);
            return brief.Length > 0 && TryCreateSlide(brief, text, out intent);
        }

        if (!TryParseNaturalIconRequest(text, out var description, out var features))
        {
            return false;
        }

        return TryCreateStandalone(description, 3, features, out intent);
    }

    internal static IReadOnlyList<string> ExtractRequestedFeatures(string text)
    {
        var lines = SplitLines(text);
        if (lines.Length <= 1)
        {
            return [];
        }

        var features = new List<string>();
        var inFeatureSection = false;
        foreach (var line in lines.Skip(1))
        {
            if (FeatureHeader.IsMatch(line))
            {
                var remainder = Regex.Replace(
                    line,
                    @"^отличительные\s+черты(?:\s+силуэта)?\s*",
                    string.Empty,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
                if (remainder.Length is >= 2 and <= 120)
                {
                    features.Add(remainder);
                }

                inFeatureSection = true;
                continue;
            }

            if (TryParseFeatureLine(line, out var feature))
            {
                features.Add(feature);
                continue;
            }

            if (inFeatureSection && line.Length is >= 3 and <= 120)
            {
                features.Add(line);
            }
        }

        return features.Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToArray();
    }

    private static bool TryParseNaturalIconRequest(string text, out string description, out IReadOnlyList<string> features)
    {
        description = string.Empty;
        features = [];
        var lines = SplitLines(text);
        if (lines.Length == 0 || !NaturalIconFirstLine.IsMatch(lines[0]))
        {
            return false;
        }

        var firstMatch = NaturalIconFirstLine.Match(lines[0]);
        var inlineSubject = firstMatch.Groups[1].Value.Trim();
        features = ExtractRequestedFeatures(text);
        if (inlineSubject.Length > 0)
        {
            description = inlineSubject;
            return true;
        }

        if (lines.Length > 1)
        {
            var second = lines[1];
            if (FeatureHeader.IsMatch(second))
            {
                var subjectFromHeader = Regex.Replace(
                    second,
                    @"^отличительные\s+черты(?:\s+силуэта)?\s*",
                    string.Empty,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
                description = subjectFromHeader.Length > 0
                    ? subjectFromHeader
                    : CollapseWhitespace(string.Join(' ', lines.Skip(1)));
            }
            else
            {
                description = second;
            }

            var subject = description;
            features = features.Where(item => !string.Equals(item, subject, StringComparison.OrdinalIgnoreCase)).ToArray();
            return description.Length > 0;
        }

        return false;
    }

    private static string ParseSlashDescription(string body)
    {
        var lines = SplitLines(body);
        return lines.Length == 0 ? string.Empty : CollapseWhitespace(lines[0]);
    }

    private static bool TryCreateStandalone(string description, int variants, IReadOnlyList<string>? requestedFeatures, out IconIntent intent)
    {
        intent = default!;
        description = CollapseWhitespace(description);
        if (description.Length is < 1 or > 500)
        {
            throw new ArgumentException("Icon description must contain from 1 through 500 characters.", nameof(description));
        }

        intent = new IconIntent(description, variants, RequestedFeatures: requestedFeatures is { Count: > 0 } ? requestedFeatures : null);
        return true;
    }

    private static bool TryCreateSlide(string brief, string source, out IconIntent intent)
    {
        intent = default!;
        if (brief.Length is < 1 or > 500) throw new ArgumentException("Slide brief must contain from 1 through 500 characters.", nameof(source));
        var iconDescription = ExtractIconDescription(brief);
        if (iconDescription.Length is < 1 or > 500) throw new ArgumentException("Slide icon description must contain from 1 through 500 characters.", nameof(source));
        intent = new IconIntent(iconDescription, 2, IconRequestKind.Slide, brief, ExtractRequestedFeatures(source));
        return true;
    }

    internal static string ExtractIconDescription(string slideBrief)
    {
        var iconMatch = IconSubjectInSlide.Match(slideBrief);
        if (iconMatch.Success)
        {
            var extracted = CollapseWhitespace(iconMatch.Groups[1].Value);
            if (extracted.Length > 0) return extracted;
        }

        var normalized = CollapseWhitespace(Regex.Replace(
            slideBrief,
            @"\b(?:для|презентаци(?:и|я)|слайд(?:а|)?|про|о|об|with|for|presentation|slide)\b",
            " ",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        normalized = StripLeadingIconWord(normalized);
        return normalized.Length > 0 ? normalized[..Math.Min(normalized.Length, 500)] : slideBrief[..Math.Min(slideBrief.Length, 500)];
    }

    private static bool TryParseFeatureLine(string line, out string feature)
    {
        feature = string.Empty;
        if (line.StartsWith("- ", StringComparison.Ordinal))
        {
            feature = line[2..].Trim();
            return feature.Length is >= 2 and <= 120;
        }

        var numbered = Regex.Match(line, @"^\d+[.)]\s+(.+)$");
        if (numbered.Success)
        {
            feature = numbered.Groups[1].Value.Trim();
            return feature.Length is >= 2 and <= 120;
        }

        return false;
    }

    private static string[] SplitLines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string StripLeadingIconWord(string value)
    {
        if (value.StartsWith("иконка ", StringComparison.OrdinalIgnoreCase)) return value[7..].TrimStart();
        if (value.StartsWith("icon ", StringComparison.OrdinalIgnoreCase)) return value[5..].TrimStart();
        return value;
    }

    private static string CollapseWhitespace(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

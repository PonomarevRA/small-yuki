using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>Provides a bounded language hint without translating or interpreting the user's request.</summary>
public static class RequestLanguage
{
    /// <summary>Matches the request's prose writing system, excluding Latin paths and dotted/kebab project identifiers.</summary>
    public static string ResponseInstruction(string request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request);

        // An English project/tool name must not outweigh a short Russian instruction that names it.
        var prose = Regex.Replace(request, @"\b[A-Za-z0-9_]+(?:[-./][A-Za-z0-9_]+)+\b", "", RegexOptions.CultureInvariant);
        var cyrillic = prose.Count(character => character is >= '\u0400' and <= '\u04ff');
        var latin = prose.Count(character => character is >= 'A' and <= 'Z' or >= 'a' and <= 'z');

        if (cyrillic > latin)
        {
            return "Respond entirely in Russian, matching the user's request. Do not switch languages.";
        }

        if (latin > cyrillic)
        {
            return "Respond entirely in English, matching the user's request. Do not switch languages.";
        }

        return "Respond entirely in the same natural language as the user's request. Do not switch languages.";
    }
}

using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>
/// Recognizes a user's explicit request to use the fixed BCS search route. This is deterministic on purpose:
/// the local model never decides whether external MCP traffic may start.
/// </summary>
public static class BcsChatQueryParser
{
    private static readonly Regex BcsMarker = new(@"\b(?:bcs(?:-mcp)?|bcs-mcp-gateway)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LeadingSearchRequest = new(@"^\s*(?:(?:проверь(?:те)?|найди(?:те)?|ищи(?:те)?|поиск|search|find)\s+(?:через|в|по)?\s*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LeadingDefinitionRequest = new(@"^\s*(?:(?:что\s+такое|что\s+значит|определи(?:те)?|расскажи(?:те)?\s+про|what\s+is|define)\s+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Returns <see langword="true"/> only for an explicit BCS invocation in the user's current message.</summary>
    public static bool IsExplicitInvocation(string? message) => !string.IsNullOrWhiteSpace(message) && BcsMarker.IsMatch(message);

    /// <summary>Extracts search terms without asking the model to rewrite the user's request.</summary>
    public static string ExtractSearchQuery(string message)
    {
        var withoutMarker = BcsMarker.Replace(TextLimits.Require(message, nameof(message), 4_000), " ");
        var withoutVerb = LeadingSearchRequest.Replace(withoutMarker, string.Empty);
        var withoutDefinitionLead = LeadingDefinitionRequest.Replace(withoutVerb, string.Empty);
        return withoutDefinitionLead.Trim(' ', '\t', '\r', '\n', ':', ';', ',', '.', '?', '!', '«', '»', '\"', '\'');
    }
}

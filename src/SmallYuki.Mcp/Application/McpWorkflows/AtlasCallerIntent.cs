using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>
/// Recognizes current caller questions before old conversation topics or prompt skills can answer them.
/// </summary>
internal static class AtlasCallerIntent
{
    /// <summary>
    /// Routes explicit caller lookups, preserving a named project as unresolved catalog data.
    /// </summary>
    /// <param name="message">Current human question, never prior model prose.</param>
    /// <param name="routing">Configured Atlas target and optional authoritative project.</param>
    /// <param name="scope">Confirmed same-chat navigation, or null.</param>
    /// <returns>A caller request, or null for other intentions.</returns>
    internal static McpWorkflowRequest? Select(string message, McpWorkflowRouting routing, McpWorkflowScope? scope)
    {
        var text = message.Trim();
        var opening = Regex.IsMatch(text, @"^(?:а\s+)?(?:найди|покажи|где|кто|find|show|where|who)\b", RegexOptions.IgnoreCase);
        var calls = Regex.IsMatch(text, @"(?:где|кто).*(?:вызыва|использу)|мест[ао].*(?:вызов|использован)|\bвызов(?:а|ы|ов)?\b|callers?|call\s*sites?|where.*(?:called|used)", RegexOptions.IgnoreCase);
        var atlas = Regex.IsMatch(text, @"\b(?:атлас(?:а|е|ом)?|code[- ]atlas|код[- ]атлас)\b", RegexOptions.IgnoreCase);
        if (!opening || !calls || (!atlas && scope is null && routing.AtlasProject is null)) return null;
        var name = Regex.Match(text, @"\b(?:в\s+(?:проекте\s+)?|про\s+|in\s+)(?<name>[A-Za-z0-9][A-Za-z0-9_.-]{2,79})", RegexOptions.IgnoreCase);
        var symbol = Regex.Match(text, @"(?:вызывается|вызывает|вызывают|вызываются|вызов(?:ы|ов)?|callers?\s+of)\s+[`«""']?(?<symbol>[A-Za-z_][A-Za-z0-9_.]{1,79})", RegexOptions.IgnoreCase);
        string? query = null;
        if (symbol.Success) query = symbol.Groups["symbol"].Value.TrimEnd('.');
        if (query?.Contains('.') == true) query = query.Split('.')[^2];
        return new("atlas-callers", scope?.ServerId ?? routing.AtlasServer, message, routing.AtlasProject ?? scope?.ProjectId,
            query, ProjectName: name.Success ? name.Groups["name"].Value.TrimEnd('.') : scope?.ProjectName);
    }
    /// <summary>
    /// Prevents an unsupported explicit Atlas lookup from being answered using stale conversational recollection.
    /// </summary>
    /// <param name="message">Current human message.</param>
    /// <returns>True for a leading lookup verb explicitly addressing Atlas.</returns>
    internal static bool IsExplicitLookup(string message) =>
        Regex.IsMatch(message.Trim(), @"^(?:найди|покажи|find|show)\b", RegexOptions.IgnoreCase) &&
        Regex.IsMatch(message, @"\b(?:атлас(?:а|е|ом)?|code[- ]atlas|код[- ]атлас)\b", RegexOptions.IgnoreCase);

}

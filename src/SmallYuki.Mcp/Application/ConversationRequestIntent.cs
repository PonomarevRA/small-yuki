using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>Recognizes bounded RU/EN explanations without inferring a topic, tool grant, or answer.</summary>
internal static class ConversationRequestIntent
{
    private static readonly string[] Openings =
    [
        "что", "кто", "как", "почему", "зачем", "сколько", "чем отличается", "в чем", "в чём",
        "расскажи", "объясни", "поясни", "какой", "какая", "какое", "какие", "когда", "где", "what", "who", "how", "why", "explain", "describe", "tell me"
    ];
    private static readonly Regex WorkAction = new(
        @"(?:^|[,.!?;:\r\n]|\b(?:и|затем|также|and|then|also)\s+)\s*(?:пожалуйста\s+|please\s+)?(?:исправ\p{L}*|измени\p{L}*|удали\p{L}*|создай\p{L}*|добав\p{L}*|реализ\p{L}*|запусти\p{L}*|выполни\p{L}*|найди\p{L}*|открой\p{L}*|сохрани\p{L}*|обнови\p{L}*|установи\p{L}*|опубликуй\p{L}*|сделай\p{L}*|напиши\p{L}*|проверь\p{L}*|настрой(?:те)?|мигрир\p{L}*|задепло\p{L}*|скачай\p{L}*|нарисуй\p{L}*|сгенерируй\p{L}*|configure|migrate|download|draw|generate|deploy|publish|install|implement|modify|change|delete|remove|add|create|run|write|edit|fix|open|find|check|save|update)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex SourceReference = new(
        @"\b(?:в\s+(?:этом\s+|текущем\s+|выбранном\s+|нашем\s+|моем\s+|моём\s+)?(?:проекте|репозитории|файле|коде)|in\s+(?:(?:this|current|selected|our|my|the)\s+)?(?:project|repository|repo|file|codebase))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Regex FileReference = new(
        @"(?:\b(?:файл\p{L}*|file|code\s+from)\s+[`""']?(?:[\p{L}\p{N}_.-]+[/\\])*|(?:^|[\s`])(?:[\p{L}\p{N}_.-]+[/\\])+)[\p{L}\p{N}_.-]+\.[\p{L}]{1,10}\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex BareAbbreviation = new(
        @"^\s*(?:(?i:что\s+(?:такое|означает|значит)|what\s+is))\s+[\p{Lu}][\p{Lu}\p{N}]{1,9}\s*[?.!]?\s*$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Requests a subject area for a bare all-caps definition only when no related context was selected.</summary>
    public static bool NeedsSubjectArea(string message, ChatConversationContext? context) =>
        (context is null || context.Turns.Count == 0 && context.Summary is null) && BareAbbreviation.IsMatch(message);

    /// <summary>Returns false for explicit commands, source navigation, or mixed explanation/action requests.</summary>
    public static bool IsInformational(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        var text = message.TrimStart();
        if (text.StartsWith("пожалуйста ", StringComparison.OrdinalIgnoreCase)) text = text[11..].TrimStart();
        else if (text.StartsWith("please ", StringComparison.OrdinalIgnoreCase)) text = text[7..].TrimStart();
        var hasOpening = false;
        foreach (var opening in Openings)
        {
            if (!text.StartsWith(opening, StringComparison.OrdinalIgnoreCase)) continue;
            if (text.Length > opening.Length && char.IsLetterOrDigit(text[opening.Length])) continue;
            hasOpening = true;
            break;
        }
        return hasOpening && !WorkAction.IsMatch(text) && !SourceReference.IsMatch(text) && !FileReference.IsMatch(text);
    }
}

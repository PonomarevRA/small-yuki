namespace SmallYuki.Mcp;

/// <summary>Recognizes conversational continuation openings; it does not infer a new topic or select a skill.</summary>
public static class ConversationFollowUpIntent
{
    private static readonly string[] Openings =
    [
        "а", "ещё", "еще", "поновее", "новее", "более", "другой", "другое", "другие", "почему", "подробнее", "поподробнее",
        "and", "what about", "another", "more", "newer", "why", "tell me more"
    ];

    /// <summary>Returns true for a complete leading continuation phrase, preserving explicit slash commands.</summary>
    /// <param name="message">Current user text; history presence is checked separately by the chat owner.</param>
    public static bool Matches(string message)
    {
        var text = message.TrimStart();
        foreach (var opening in Openings)
        {
            if (!text.StartsWith(opening, StringComparison.OrdinalIgnoreCase)) continue;
            if (text.Length == opening.Length) return true;
            if (!char.IsLetterOrDigit(text[opening.Length])) return true;
        }

        return false;
    }
}

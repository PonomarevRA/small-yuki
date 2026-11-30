namespace SmallYuki.Mcp;

/// <summary>Derives bounded quoted excerpts from older same-chat turns without a model call or journal rewrite.</summary>
public static class ConversationContextCompactor
{
    public const int MaximumCharacters = 1_200;

    /// <summary>Keeps an opening topic anchor and the newest omitted excerpts that fit; incomplete assistant output is excluded.</summary>
    /// <param name="older">Chronological same-chat records omitted from whole-turn replay.</param>
    /// <param name="characterBudget">Available digest characters after reserving model output and recent turns.</param>
    /// <returns>An explicitly extractive digest, or null when no useful complete user excerpt fits.</returns>
    public static ChatConversationSummary? Compact(IReadOnlyList<InteractionHistoryEntry> older, int characterBudget)
    {
        var budget = Math.Min(MaximumCharacters, Math.Max(0, characterBudget));
        if (budget < 96 || older.Count == 0) return null;
        var candidates = new List<InteractionHistoryEntry>();
        foreach (var entry in older)
            if (!entry.InputTruncated && !string.IsNullOrWhiteSpace(entry.Input)) candidates.Add(entry);
        if (candidates.Count == 0) return null;
        var selected = new SortedDictionary<int, string>();
        var sourceCharacters = 0;
        var used = 0;
        // The opening topic is useful even after many short follow-ups; newer omitted turns fill the rest.
        for (var step = 0; step < candidates.Count; step++)
        {
            var index = step == 0 ? 0 : candidates.Count - step;
            var entry = candidates[index];
            var incomplete = entry.OutputTruncated || entry.OutputTruncation is not null || string.IsNullOrWhiteSpace(entry.Output);
            var userLimit = Math.Min(130, Math.Max(24, budget / 3));
            var assistantLimit = Math.Min(190, Math.Max(24, budget - userLimit - 48));
            var assistant = incomplete ? "[incomplete assistant omitted]" : Clip(entry.Output, assistantLimit);
            var excerpt = $"User excerpt: {Clip(entry.Input, userLimit)}\nAssistant excerpt: {assistant}";
            var separator = selected.Count == 0 ? 0 : 2;
            if (used + separator + excerpt.Length > budget) continue;
            selected[index] = excerpt;
            sourceCharacters += entry.Input.Length + entry.Output.Length;
            used += separator + excerpt.Length;
        }
        if (selected.Count == 0) return null;
        return new("extractive/v1", string.Join("\n\n", selected.Values), selected.Count, sourceCharacters,
            candidates.Count - selected.Count);
    }

    /// <summary>Clips a literal excerpt without splitting a UTF-16 surrogate pair or claiming it is a complete statement.</summary>
    private static string Clip(string text, int limit)
    {
        text = text.Trim();
        if (text.Length <= limit) return text;
        var end = limit - 1;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end] + "…";
    }
}

/// <summary>Quoted older text, not verified semantic memory; omitted counts never imply full historical coverage.</summary>
public sealed record ChatConversationSummary(string FormatId, string Content, int TurnsCovered,
    int SourceCharacters, int OmittedOlderTurns);

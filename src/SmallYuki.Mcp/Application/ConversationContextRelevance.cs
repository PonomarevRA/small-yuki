using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>Conservatively omits unrelated history for self-contained questions; it is not a semantic graph.</summary>
internal static class ConversationContextRelevance
{
    private static readonly Regex Words = new(@"[\p{L}\p{N}_]+", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex OrdinalReference = new(@"^(?:перв|втор|предыдущ|последн)\p{L}*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex ItemReference = new(@"^(?:вариант|пункт|элемент|опци|option|item|choice)\p{L}*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Definition = new(@"^\s*(?:пожалуйста\s+|please\s+)?(?:что\s+(?:такое|означает|значит)|what\s+(?:is|are|does))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly HashSet<string> References = new(StringComparer.OrdinalIgnoreCase)
    {
        "я", "мы", "мой", "моя", "мои", "наш", "наша", "это", "этот", "эта", "эти", "того", "там", "выше", "ранее",
        "подробнее", "поподробнее", "ещё", "еще", "проще", "короче", "пример", "примере",
        "получилось", "получено", "результат", "результаты", "продвигается", "насчет", "насчёт",
        "он", "она", "оно", "они", "его", "её", "ее", "их", "ним", "ней", "него", "нему", "нём", "нем", "неё", "ему", "ей",
        "i", "we", "my", "our", "this", "that", "it", "those", "earlier", "previous", "again", "more", "example",
        "he", "she", "they", "him", "her", "them", "its", "these", "his", "their", "first", "second", "former", "latter", "last", "another"
    };
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "что", "кто", "как", "почему", "зачем", "сколько", "чем", "такое", "такой", "такая", "какое", "какой", "какие",
        "расскажи", "объясни", "поясни", "пожалуйста", "может", "можно", "будет", "это", "или", "про", "для", "при", "без",
        "what", "who", "how", "why", "explain", "describe", "tell", "me", "please", "is", "are", "does", "can", "the", "a", "an", "to", "of", "and", "or", "in"
    };

    /// <summary>Skips only an explicit question with subject words absent from all available same-chat user turns.</summary>
    /// <remarks>References and elliptical follow-ups retain the existing bounded chronological replay. No history is deleted.</remarks>
    public static bool ShouldOmit(string? draft, IReadOnlyList<InteractionHistoryEntry> entries)
    {
        if (entries.Count == 0 || !ConversationRequestIntent.IsInformational(draft)) return false;
        var subjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Words.Matches(draft!))
        {
            var word = match.Value;
            if (References.Contains(word) || OrdinalReference.IsMatch(word) || ItemReference.IsMatch(word)) return false;
            if (word.Length > 2 && !StopWords.Contains(word)) subjects.Add(word);
        }
        // Short elliptical questions ("what happened?", "как работает?") have no clear new subject.
        // A definition names its own subject; other questions need at least two subject words.
        if (subjects.Count == 0 || subjects.Count < 2 && !Definition.IsMatch(draft!)) return false;
        foreach (var entry in entries)
        {
            foreach (Match match in Words.Matches(entry.Input))
                if (subjects.Contains(match.Value)) return false;
            // The assistant can introduce a subject which the next question names explicitly.
            if (entry.OutputTruncated || entry.OutputTruncation is not null) continue;
            foreach (Match match in Words.Matches(entry.Output))
                if (subjects.Contains(match.Value)) return false;
        }
        return true;
    }

    /// <summary>Keeps short continuations in the newest explicit topic while permitting a named return to older subjects.</summary>
    /// <remarks>Only the latest replay window is inspected for a boundary. The journal and earlier excerpts remain available.</remarks>
    public static IReadOnlyList<InteractionHistoryEntry> SelectCurrentTopic(string? draft, IReadOnlyList<InteractionHistoryEntry> entries)
    {
        var oldestCandidate = Math.Max(1, entries.Count - ChatConversationContextBuilder.MaximumPriorTurns);
        for (var index = entries.Count - 1; index >= oldestCandidate; index--)
        {
            var previous = entries.Take(index).ToArray();
            if (!ShouldOmit(entries[index].Input, previous)) continue;
            var current = entries.Skip(index).ToArray();
            // Comparisons may name both an archived subject and the current one; keep their supporting turns.
            if (MentionsSubject(draft, previous)) return entries;
            if (Regex.IsMatch(draft ?? string.Empty, @"\b(?:ранее|раньше|вспомни|начале|earlier|previously|recall)\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) return entries;
            return current;
        }
        return entries;
    }

    /// <summary>Looks for named subjects, excluding grammatical references that do not identify a topic.</summary>
    private static bool MentionsSubject(string? draft, IReadOnlyList<InteractionHistoryEntry> entries)
    {
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match word in Words.Matches(draft ?? string.Empty))
        {
            if (word.Length <= 2 || StopWords.Contains(word.Value) || References.Contains(word.Value) ||
                OrdinalReference.IsMatch(word.Value) || ItemReference.IsMatch(word.Value)) continue;
            words.Add(word.Value);
        }
        if (words.Count == 0) return false;
        foreach (var entry in entries)
        {
            foreach (Match word in Words.Matches(entry.Input))
                if (words.Contains(word.Value)) return true;
            if (entry.OutputTruncated || entry.OutputTruncation is not null) continue;
            foreach (Match word in Words.Matches(entry.Output))
                if (words.Contains(word.Value)) return true;
        }
        return false;
    }
}

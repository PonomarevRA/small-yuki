using System.Globalization;

namespace SmallYuki.Mcp;

/// <summary>Ranks learned skills by request fit, recency, and usage frequency.</summary>
public static class SelfLearningSkillRanker
{
    private const int MaxSelectorCandidates = 6;

    public static IReadOnlyList<SelfLearningSkillDefinition> RankLearnedCandidates(
        string message,
        IReadOnlyList<SelfLearningSkillDefinition> skills,
        IReadOnlyDictionary<string, SkillUsageStats> usage)
    {
        var learned = skills.Where(item => item.IsSelfLearned).ToArray();
        return learned
            .Select(skill => new RankedSkill(skill, Score(message, skill, usage)))
            .OrderByDescending(item => item.Score.Relevance)
            .ThenByDescending(item => item.Score.Recency * 0.45 + item.Score.Frequency * 0.55)
            .ThenByDescending(item => item.Score.CreatedAtTicks)
            .Take(MaxSelectorCandidates)
            .Select(item => item.Skill)
            .ToArray();
    }

    public static SelfLearningSkillDefinition? ResolveAmbiguousMatch(
        string message,
        IReadOnlyList<SelfLearningSkillDefinition> matches,
        IReadOnlyDictionary<string, SkillUsageStats> usage) =>
        matches.Count switch
        {
            0 => null,
            1 => matches[0],
            _ => matches
                .OrderByDescending(skill => Score(message, skill, usage).Relevance)
                .ThenByDescending(skill => Score(message, skill, usage).Recency * 0.45 + Score(message, skill, usage).Frequency * 0.55)
                .ThenByDescending(skill => Score(message, skill, usage).CreatedAtTicks)
                .First()
        };

    internal static SkillRankScore Score(
        string message,
        SelfLearningSkillDefinition skill,
        IReadOnlyDictionary<string, SkillUsageStats> usage)
    {
        usage.TryGetValue(skill.Id, out var stats);
        var relevance = RelevanceScore(message, skill);
        var recency = RecencyScore(stats?.LastUsedAtUtc, skill.CreatedAtUtc);
        var frequency = FrequencyScore(stats?.UseCount ?? 0);
        var createdAtTicks = ParseTicks(skill.CreatedAtUtc);
        return new(relevance, recency, frequency, createdAtTicks);
    }

    private static double RelevanceScore(string message, SelfLearningSkillDefinition skill)
    {
        var normalized = message.Trim();
        var triggerHits = skill.TriggerPhrases.Count(trigger => SelfLearningSkillMatcher.MatchesTrigger(normalized, trigger));
        if (triggerHits > 0)
        {
            return 1.0 + (triggerHits - 1) * 0.05;
        }

        var terms = Tokenize(normalized);
        if (terms.Count == 0)
        {
            return 0;
        }

        var haystack = Tokenize(string.Join(' ', skill.TriggerPhrases.Concat([skill.Description, skill.Title])));
        var overlap = terms.Count(term => haystack.Contains(term));
        return overlap / (double)terms.Count;
    }

    private static double RecencyScore(string? lastUsedAtUtc, string? createdAtUtc)
    {
        var ticks = Math.Max(ParseTicks(lastUsedAtUtc), ParseTicks(createdAtUtc));
        if (ticks <= 0)
        {
            return 0;
        }

        var ageDays = Math.Max(0, (DateTimeOffset.UtcNow - new DateTimeOffset(ticks, TimeSpan.Zero)).TotalDays);
        return 1.0 / (1.0 + ageDays / 7.0);
    }

    private static double FrequencyScore(int useCount) =>
        useCount <= 0 ? 0 : Math.Log10(useCount + 1) / Math.Log10(101);

    private static long ParseTicks(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed.UtcDateTime.Ticks
            : 0;

    private static HashSet<string> Tokenize(string value) =>
        value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.ToLowerInvariant())
            .Where(item => item.Length >= 3)
            .ToHashSet(StringComparer.Ordinal);

    private sealed record RankedSkill(SelfLearningSkillDefinition Skill, SkillRankScore Score);

    internal sealed record SkillRankScore(double Relevance, double Recency, double Frequency, long CreatedAtTicks);
}

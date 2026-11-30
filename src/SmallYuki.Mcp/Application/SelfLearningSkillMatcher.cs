namespace SmallYuki.Mcp;

/// <summary>Deterministic trigger matching before any model-based skill selection.</summary>
public static class SelfLearningSkillMatcher
{
    public static SelfLearningSkillDefinition? TryMatch(string message, IReadOnlyList<SelfLearningSkillDefinition> skills)
    {
        var normalized = message.Trim();
        var matches = skills
            .Where(skill => skill.TriggerPhrases.Any(trigger => ContainsTrigger(normalized, trigger)))
            .ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public static IReadOnlyList<SelfLearningSkillDefinition> FindCandidates(string message, IReadOnlyList<SelfLearningSkillDefinition> skills)
    {
        var normalized = message.Trim();
        return skills.Where(skill => skill.TriggerPhrases.Any(trigger => ContainsTrigger(normalized, trigger))).ToArray();
    }

    private static bool ContainsTrigger(string message, string trigger)
    {
        if (trigger.StartsWith("/", StringComparison.Ordinal))
        {
            return message.StartsWith(trigger, StringComparison.OrdinalIgnoreCase);
        }

        return message.Contains(trigger, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool MatchesTrigger(string message, string trigger) => ContainsTrigger(message, trigger);
}

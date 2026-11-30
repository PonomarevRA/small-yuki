using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>Parses and validates a bounded self-learning skill proposal from the local model.</summary>
public static class SelfLearningSkillProvisioner
{
    public static bool TryParseProposal(string source, out SelfLearningSkillDefinition skill)
    {
        skill = default!;
        var name = ReadLine(source, "NAME") ?? ReadLine(source, "SKILL_ID");
        var title = ReadLine(source, "TITLE");
        var description = ReadLine(source, "DESCRIPTION");
        var instructions = ReadBlock(source, "INSTRUCTIONS") is { Length: > 0 } block ? block : ReadBlock(source, "PROMPT");
        var triggers = ReadBullets(source, "TRIGGERS");
        if (name is null || title is null || description is null || instructions.Length == 0 || triggers.Length == 0)
        {
            return false;
        }

        try
        {
            skill = SelfLearningSkillStore.ValidateLearned(new SelfLearningSkillDefinition(
                name,
                title,
                description,
                SelfLearningSkillKind.Prompt,
                triggers,
                instructions,
                true,
                DateTimeOffset.UtcNow.ToString("O")));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string? ReadLine(string source, string key)
    {
        var match = Regex.Match(source, $"(?m)^{Regex.Escape(key)}:\\s*(.+?)\\s*$", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static string ReadBlock(string source, string key)
    {
        var match = Regex.Match(source, $"(?m)^{Regex.Escape(key)}:\\s*(.+)$", RegexOptions.Singleline | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.Trim() : string.Empty;
    }

    private static string[] ReadBullets(string source, string key)
    {
        var section = Regex.Match(source, $"(?m)^{Regex.Escape(key)}:\\s*$\\s*((?:-\\s.+\\s*)+)", RegexOptions.Singleline | RegexOptions.CultureInvariant);
        if (!section.Success) return [];
        return section.Groups[1].Value
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.StartsWith("- ", StringComparison.Ordinal) ? line[2..].Trim() : line.Trim())
            .Where(line => line.Length is >= 3 and <= 120)
            .Take(12)
            .ToArray();
    }
}

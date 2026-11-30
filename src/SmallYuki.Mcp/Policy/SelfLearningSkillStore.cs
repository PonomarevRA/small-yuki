using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>Loads builtin and self-learned OpenAI skill documents from separate on-disk catalogs.</summary>
public sealed class SelfLearningSkillStore(YukiOptions options)
{
    private static readonly Regex IdPattern = new("^[a-z][a-z0-9-]{1,47}$", RegexOptions.CultureInvariant);
    private readonly string _builtinDirectory = SkillPaths.BuiltinSkillsDirectory(options);
    private readonly string _learnedDirectory = SkillPaths.SelfLearningSkillsDirectory(options);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<SelfLearningSkillSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadUnsafeAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SelfLearningSkillSnapshot> SaveAsync(
        string? expectedRevision,
        SelfLearningSkillDefinition skill,
        CancellationToken cancellationToken)
    {
        var validated = ValidateLearned(skill);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = await ReadUnsafeAsync(cancellationToken);
            if (!string.Equals(expectedRevision, current.Revision, StringComparison.Ordinal))
            {
                throw new SelfLearningSkillRevisionConflictException();
            }

            if (current.Skills.Any(item => item.Id == validated.Id && !item.IsSelfLearned))
            {
                throw new ArgumentException("Cannot replace a built-in skill.", nameof(skill));
            }

            Directory.CreateDirectory(_learnedDirectory);
            var path = LearnedSkillPath(validated.Id);
            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, OpenAiSkillMapper.Serialize(OpenAiSkillMapper.ToDocument(validated)), cancellationToken);
            File.Move(temp, path, true);
            return await ReadUnsafeAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SelfLearningSkillSnapshot> DeleteLearnedAsync(
        string skillId,
        string? expectedRevision,
        CancellationToken cancellationToken)
    {
        var normalized = RequiredId(skillId);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = await ReadUnsafeAsync(cancellationToken);
            if (!string.Equals(expectedRevision, current.Revision, StringComparison.Ordinal))
            {
                throw new SelfLearningSkillRevisionConflictException();
            }

            var skill = current.Skills.SingleOrDefault(item => item.Id == normalized);
            if (skill is null)
            {
                return current;
            }

            if (!skill.IsSelfLearned)
            {
                throw new ArgumentException("Built-in skills cannot be deleted.", nameof(skillId));
            }

            var path = LearnedSkillPath(normalized);
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return await ReadUnsafeAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public static IReadOnlyList<SelfLearningSkillDefinition> SelectLearnedCandidates(
        string message,
        IReadOnlyList<SelfLearningSkillDefinition> skills,
        IReadOnlyDictionary<string, SkillUsageStats> usage) =>
        SelfLearningSkillRanker.RankLearnedCandidates(message, skills, usage);

    private async Task<SelfLearningSkillSnapshot> ReadUnsafeAsync(CancellationToken cancellationToken)
    {
        SkillCatalogBootstrap.EnsureBuiltinSkills(options);
        Directory.CreateDirectory(_builtinDirectory);
        Directory.CreateDirectory(_learnedDirectory);

        var builtin = await LoadDirectoryAsync(_builtinDirectory, cancellationToken);
        var learned = await LoadDirectoryAsync(_learnedDirectory, cancellationToken);
        var all = builtin.Concat(learned).OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', all.Select(item => item.Id + item.Description)))))[..16].ToLowerInvariant();
        return new(revision, all, _builtinDirectory, _learnedDirectory);
    }

    private static async Task<IReadOnlyList<SelfLearningSkillDefinition>> LoadDirectoryAsync(string directory, CancellationToken cancellationToken)
    {
        var skills = new List<SelfLearningSkillDefinition>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken);
            var document = OpenAiSkillMapper.Deserialize(json);
            var skill = OpenAiSkillMapper.ToDefinition(document);
            skills.Add(skill.IsSelfLearned ? ValidateLearned(skill) : ValidateBuiltin(skill));
        }

        return skills;
    }

    private string LearnedSkillPath(string id) => Path.Combine(_learnedDirectory, id + ".json");

    internal static SelfLearningSkillDefinition ValidateBuiltin(SelfLearningSkillDefinition skill)
    {
        var id = RequiredId(skill.Id);
        var title = Required(skill.Title, 80);
        var description = Required(skill.Description, 240);
        var triggers = NormalizeTriggers(skill.TriggerPhrases);
        if (skill.Kind is SelfLearningSkillKind.Icon or SelfLearningSkillKind.Slide or SelfLearningSkillKind.Mermaid)
        {
            return skill with { Id = id, Title = title, Description = description, TriggerPhrases = triggers, IsSelfLearned = false };
        }

        throw new ArgumentException("Built-in skills can only use icon, slide, or mermaid kinds.", nameof(skill));
    }

    internal static SelfLearningSkillDefinition ValidateLearned(SelfLearningSkillDefinition skill)
    {
        if (!skill.IsSelfLearned)
        {
            throw new ArgumentException("Only self-learned skills can be persisted in the self-learning catalog.", nameof(skill));
        }

        var id = RequiredId(skill.Id);
        var title = Required(skill.Title, 80);
        var description = Required(skill.Description, 240);
        var triggers = NormalizeTriggers(skill.TriggerPhrases);
        if (skill.Kind != SelfLearningSkillKind.Prompt)
        {
            throw new ArgumentException("Self-learned skills can only use the prompt kind.", nameof(skill));
        }

        var prompt = Required(skill.PromptTemplate, 2_000);
        return skill with
        {
            Id = id,
            Title = title,
            Description = description,
            TriggerPhrases = triggers,
            PromptTemplate = prompt,
            IsSelfLearned = true,
            CreatedAtUtc = skill.CreatedAtUtc ?? DateTimeOffset.UtcNow.ToString("O")
        };
    }

    internal static string RequiredId(string? value)
    {
        var id = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IdPattern.IsMatch(id))
        {
            throw new ArgumentException("Skill name must be lowercase ASCII with optional hyphens.", nameof(value));
        }

        return id;
    }

    internal static string Required(string? value, int maximum)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length < 2 || text.Length > maximum)
        {
            throw new ArgumentException($"Skill text must contain from 2 through {maximum} characters.");
        }

        return text;
    }

    internal static string[] NormalizeTriggers(IReadOnlyList<string>? triggers)
    {
        var result = triggers?
            .Select(item => item?.Trim().ToLowerInvariant() ?? string.Empty)
            .Where(item => item.Length is >= 3 and <= 120)
            .Distinct(StringComparer.Ordinal)
            .Take(12)
            .ToArray() ?? [];
        if (result.Length == 0)
        {
            throw new ArgumentException("At least one trigger phrase is required.");
        }

        return result;
    }
}

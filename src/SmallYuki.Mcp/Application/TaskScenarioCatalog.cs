using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>
/// Stores a small declarative scenario catalog. A scenario can select only code-owned stages: its title and
/// description are never interpolated into a model instruction, so registering one cannot grant new authority.
/// </summary>
public sealed class TaskScenarioCatalog
{
    private const int MaximumCustomScenarios = 32;
    private static readonly Regex IdPattern = new("^[a-z][a-z0-9-]{1,47}$", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly IReadOnlyDictionary<string, TaskScenarioInfo> BuiltIns =
        new Dictionary<string, TaskScenarioInfo>(StringComparer.Ordinal)
        {
            ["review"] = new("review", "Review", "Evidence-first review with an independent final check.", ["analyze", "review", "summarize"], true),
            ["summarize"] = new("summarize", "Summarize", "Extract the structure, write a concise summary, then check coverage.", ["analyze", "summarize", "review"], true),
            ["analyze"] = new("analyze", "Analyze", "Frame the question, analyze supplied evidence, and state a checked recommendation.", ["analyze", "decide", "review"], true),
            ["plan"] = new("plan", "Plan", "Turn supplied constraints into a small actionable plan and review it.", ["analyze", "plan", "review"], true),
            ["acceptance"] = new("acceptance", "Acceptance criteria", "Derive testable criteria and independently check their coverage.", ["analyze", "test", "review"], true),
            ["decision"] = new("decision", "Decision brief", "Compare supplied options, make a bounded recommendation, and check assumptions.", ["analyze", "decide", "review"], true)
        };

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TaskScenarioCatalog(YukiOptions options)
    {
        _path = Path.Combine(options.DataPath, "task-scenarios.json");
    }

    /// <summary>Returns built-ins first and then any caller-approved local additions.</summary>
    public async Task<IReadOnlyList<TaskScenarioInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var custom = await ReadCustomAsync(cancellationToken);
        return [.. BuiltIns.Values.OrderBy(item => item.Id, StringComparer.Ordinal), .. custom.OrderBy(item => item.Id, StringComparer.Ordinal)];
    }

    public async Task<TaskScenarioInfo> GetAsync(string? id, CancellationToken cancellationToken)
    {
        var normalized = NormalizeId(id);
        if (BuiltIns.TryGetValue(normalized, out var builtIn))
        {
            return builtIn;
        }

        var scenario = (await ReadCustomAsync(cancellationToken)).SingleOrDefault(item => item.Id == normalized);
        return scenario ?? throw new KeyNotFoundException($"Task scenario '{normalized}' was not found.");
    }

    /// <summary>Registers one declarative local scenario after deterministic validation and atomic persistence.</summary>
    public async Task<TaskScenarioInfo> RegisterAsync(TaskScenarioDefinition definition, CancellationToken cancellationToken)
    {
        var validated = Validate(definition);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = await ReadCustomUnsafeAsync(cancellationToken);
            if (BuiltIns.ContainsKey(validated.Id))
            {
                throw new ArgumentException("Built-in task scenarios cannot be replaced.", nameof(definition));
            }

            var index = current.FindIndex(item => item.Id == validated.Id);
            if (index < 0 && current.Count >= MaximumCustomScenarios)
            {
                throw new InvalidOperationException($"At most {MaximumCustomScenarios} custom task scenarios can be registered.");
            }

            if (index >= 0)
            {
                current[index] = validated;
            }
            else
            {
                current.Add(validated);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporaryPath = _path + ".tmp";
            await using (var stream = File.Create(temporaryPath))
            {
                await JsonSerializer.SerializeAsync(stream, current, SerializerOptions, cancellationToken);
            }

            File.Move(temporaryPath, _path, overwrite: true);
            return validated;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<TaskScenarioInfo>> ReadCustomAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadCustomUnsafeAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<TaskScenarioInfo>> ReadCustomUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        await using var stream = File.OpenRead(_path);
        var stored = await JsonSerializer.DeserializeAsync<List<TaskScenarioInfo>>(stream, SerializerOptions, cancellationToken) ?? [];
        if (stored.Count > MaximumCustomScenarios)
        {
            throw new InvalidOperationException("The persisted task scenario catalog exceeds its safe limit.");
        }

        return stored.Select(item => Validate(new TaskScenarioDefinition(item.Id, item.Title, item.Description, item.Steps)) with { IsBuiltIn = false }).ToList();
    }

    private static TaskScenarioInfo Validate(TaskScenarioDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var id = NormalizeId(definition.Id);
        var title = Required(definition.Title, "title", 80);
        var description = Required(definition.Description, "description", 240);
        var steps = definition.Steps?.Select(step => step?.Trim().ToLowerInvariant() ?? string.Empty).ToArray() ?? [];
        if (steps.Length is < 2 or > 5 || steps.Any(step => !TaskScenarioRunner.IsSupportedStep(step)))
        {
            throw new ArgumentException("A scenario must contain from two through five supported steps.", nameof(definition));
        }

        if (steps[^1] is not ("review" or "summarize" or "decide"))
        {
            throw new ArgumentException("The final scenario step must be review, summarize, or decide.", nameof(definition));
        }

        return new TaskScenarioInfo(id, title, description, steps, false);
    }

    private static string NormalizeId(string? value)
    {
        var id = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IdPattern.IsMatch(id))
        {
            throw new ArgumentException("Scenario id must use lowercase letters, digits, and hyphens (2-48 characters).", nameof(value));
        }

        return id;
    }

    private static string Required(string? value, string name, int maximum)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length < 2 || text.Length > maximum)
        {
            throw new ArgumentException($"Scenario {name} must contain from 2 through {maximum} characters.", name);
        }

        return text;
    }
}

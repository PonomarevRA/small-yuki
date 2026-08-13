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
    private readonly string _path;
    private readonly ExtensionCatalog _extensions;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TaskScenarioCatalog(YukiOptions options, ExtensionCatalog? extensions = null)
    {
        _path = Path.Combine(options.DataPath, "task-scenarios.json");
        _extensions = extensions ?? new ExtensionCatalog(options);
    }

    /// <summary>Returns enabled TypeScript-package scenarios and then legacy caller-approved local additions.</summary>
    public async Task<IReadOnlyList<TaskScenarioInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var custom = await ReadCustomAsync(cancellationToken);
        var extensions = await _extensions.ListEnabledScenariosAsync(cancellationToken);
        var extensionScenarios = extensions.Select(item => new TaskScenarioInfo(item.Id, item.Title, item.Description, item.Steps, item.IsFirstParty));
        var duplicate = extensionScenarios.Select(item => item.Id).Intersect(custom.Select(item => item.Id), StringComparer.Ordinal).FirstOrDefault();
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Legacy scenario '{duplicate}' conflicts with an enabled extension scenario.");
        }

        return [.. extensionScenarios.OrderBy(item => item.Id, StringComparer.Ordinal), .. custom.OrderBy(item => item.Id, StringComparer.Ordinal)];
    }

    public async Task<TaskScenarioInfo> GetAsync(string? id, CancellationToken cancellationToken)
    {
        var normalized = NormalizeId(id);
        var extension = (await _extensions.ListEnabledScenariosAsync(cancellationToken)).SingleOrDefault(item => item.Id == normalized);
        if (extension is not null) return new TaskScenarioInfo(extension.Id, extension.Title, extension.Description, extension.Steps, extension.IsFirstParty);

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
            if ((await _extensions.ListEnabledScenariosAsync(cancellationToken)).Any(item => item.Id == validated.Id))
            {
                throw new ArgumentException("An enabled extension scenario cannot be replaced.", nameof(definition));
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

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmallYuki.Mcp;

/// <summary>
/// Loads local TypeScript extension manifests without executing TypeScript. Packages are discovered only from the
/// host-controlled application bundle and data directory, and all capability dispatch remains code-owned.
/// </summary>
public sealed class ExtensionCatalog
{
    private const string SchemaVersion = "1";
    private const int MaximumExtensions = 64;
    private static readonly Regex IdPattern = new("^[a-z][a-z0-9-]{1,47}$", RegexOptions.CultureInvariant);
    private static readonly Regex Sha256Pattern = new("^[a-f0-9]{64}$", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly string _statePath;
    private readonly string _bundledRoot;
    private readonly string _installedRoot;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, bool> _activeStates = new(StringComparer.Ordinal);
    private bool _activeStateCaptured;

    public ExtensionCatalog(YukiOptions options)
    {
        _statePath = Path.Combine(options.DataPath, "extensions-state.json");
        _bundledRoot = Path.Combine(AppContext.BaseDirectory, "extensions");
        _installedRoot = Path.Combine(options.DataPath, "extensions");
    }

    public async Task<IReadOnlyList<YukiExtensionInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var packages = await LoadAsync(cancellationToken);
        return packages.Select(package => package.Info).OrderBy(info => info.Id, StringComparer.Ordinal).ToArray();
    }

    public async Task<IReadOnlyList<ExtensionScenario>> ListEnabledScenariosAsync(CancellationToken cancellationToken)
    {
        var packages = await LoadAsync(cancellationToken);
        return packages.Where(package => package.Info.IsActive && package.Manifest is not null)
            .SelectMany(package => package.Manifest!.Scenarios ?? [])
            .Select(scenario => new ExtensionScenario(scenario.Id!, scenario.Title!, scenario.Description!, scenario.Steps!, true))
            .OrderBy(scenario => scenario.Id, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<IReadOnlyList<YukiExtensionToolInfo>> ListEnabledToolsAsync(CancellationToken cancellationToken)
    {
        var packages = await LoadAsync(cancellationToken);
        return packages.Where(package => package.Info.IsActive && package.Manifest is not null)
            .SelectMany(package => (package.Manifest!.McpTools ?? []).Select(tool => new YukiExtensionToolInfo(
                package.Info.Id,
                tool.Id!,
                ExtensionToolRegistry.CreateName(package.Info.Id, tool.Id!),
                tool.Title!,
                tool.Description!,
                tool.Kind!,
                tool.ScenarioId)))
            .OrderBy(tool => tool.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Persists only enablement. Package content and authority are never mutable through this API.</summary>
    public async Task<YukiExtensionStateChange> SetEnabledAsync(string? extensionId, bool enabled, CancellationToken cancellationToken)
    {
        var id = NormalizeId(extensionId, "extension id");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var packages = await LoadUnsafeAsync(cancellationToken);
            var package = packages.SingleOrDefault(item => item.Info.Id == id)
                ?? throw new KeyNotFoundException($"Extension '{id}' was not found.");
            if (package.Info.IsFirstParty && !enabled)
            {
                throw new InvalidOperationException("First-party extensions cannot be disabled.");
            }

            var states = await ReadStatesUnsafeAsync(cancellationToken);
            states[id] = enabled;
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var temporaryPath = _statePath + ".tmp";
            await using (var stream = File.Create(temporaryPath))
            {
                await JsonSerializer.SerializeAsync(stream, states, SerializerOptions, cancellationToken);
            }

            File.Move(temporaryPath, _statePath, overwrite: true);
            return new YukiExtensionStateChange(id, enabled);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<LoadedExtension>> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await LoadUnsafeAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<LoadedExtension>> LoadUnsafeAsync(CancellationToken cancellationToken)
    {
        var states = await ReadStatesUnsafeAsync(cancellationToken);
        var locations = EnumeratePackageLocations();
        if (locations.Count > MaximumExtensions)
        {
            throw new InvalidOperationException($"At most {MaximumExtensions} extension packages are supported.");
        }

        var loaded = new List<LoadedExtension>(locations.Count);
        foreach (var location in locations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                RejectLinkedPackagePath(location.PackageDirectory, location.PackageDirectory);
                RejectLinkedPackagePath(location.PackageDirectory, location.ManifestPath);
                var source = await File.ReadAllTextAsync(location.ManifestPath, cancellationToken);
                var manifest = ParseManifest(source, location.ManifestPath);
                ValidateManifest(manifest, location.PackageDirectory);
                var id = manifest.Id!;
                if (loaded.Any(item => item.Info.Id == id))
                {
                    throw new InvalidOperationException($"Extension id '{id}' is installed more than once.");
                }

                // Marketplace packages are inert until an explicit approved enable action writes state. A bundled
                // first-party package is part of the host release and remains available as the compatibility base.
                var isEnabled = location.IsFirstParty || states.TryGetValue(id, out var configured) && configured;
                if (!_activeStateCaptured) _activeStates[id] = isEnabled;
                var isActive = _activeStates.TryGetValue(id, out var active) && active;
                var capabilities = new List<string>();
                if ((manifest.Scenarios?.Count ?? 0) > 0) capabilities.Add("task-scenarios");
                if ((manifest.McpTools?.Count ?? 0) > 0) capabilities.Add("mcp-tools");
                loaded.Add(new LoadedExtension(manifest, new YukiExtensionInfo(
                    id, manifest.Name!, manifest.Version!, manifest.Description!, isEnabled, location.IsFirstParty,
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant(), capabilities,
                    isEnabled ? (isActive ? "enabled" : "restart-required") : (isActive ? "restart-required" : "disabled"),
                    null,
                    isActive,
                    isEnabled != isActive)));
            }
            catch (Exception exception) when (!location.IsFirstParty && exception is not OperationCanceledException)
            {
                // A marketplace package must fail closed in isolation. It remains visible as disabled so the user
                // can repair or remove it, while another local extension cannot lose service.
                loaded.Add(CreateInvalidPackage(location, FailureCode(exception)));
            }
        }

        _activeStateCaptured = true;
        return DisableScenarioCollisions(loaded);
    }

    private List<ExtensionLocation> EnumeratePackageLocations()
    {
        var locations = new List<ExtensionLocation>();
        AddLocations(_bundledRoot, isFirstParty: true, locations);
        AddLocations(_installedRoot, isFirstParty: false, locations);
        return locations;
    }

    private static void AddLocations(string root, bool isFirstParty, List<ExtensionLocation> locations)
    {
        if (!Directory.Exists(root)) return;
        foreach (var directory in Directory.EnumerateDirectories(root).OrderBy(path => path, StringComparer.Ordinal))
        {
            var manifestPath = Path.Combine(directory, "extension.ts");
            if (File.Exists(manifestPath)) locations.Add(new(directory, manifestPath, isFirstParty));
        }
    }

    private async Task<Dictionary<string, bool>> ReadStatesUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_statePath)) return new(StringComparer.Ordinal);
        await using var stream = File.OpenRead(_statePath);
        return await JsonSerializer.DeserializeAsync<Dictionary<string, bool>>(stream, SerializerOptions, cancellationToken)
            ?? new(StringComparer.Ordinal);
    }

    private static YukiExtensionManifest ParseManifest(string source, string path)
    {
        const string prefix = "export const extensionManifest = ";
        const string suffix = " as const;";
        var trimmed = source.Trim();
        if (!trimmed.StartsWith(prefix, StringComparison.Ordinal) || !trimmed.EndsWith(suffix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Extension manifest '{path}' must be a single declarative TypeScript export.");
        }

        var json = trimmed[prefix.Length..^suffix.Length];
        try
        {
            using var document = JsonDocument.Parse(json);
            ValidateJsonShape(document.RootElement);
            return JsonSerializer.Deserialize<YukiExtensionManifest>(json, SerializerOptions)
                ?? throw new InvalidOperationException($"Extension manifest '{path}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"Extension manifest '{path}' is not strict JSON data.", exception);
        }
    }

    private static void ValidateManifest(YukiExtensionManifest manifest, string packageDirectory)
    {
        if (!string.Equals(manifest.SchemaVersion, SchemaVersion, StringComparison.Ordinal))
            throw new InvalidOperationException("Extension manifest schemaVersion must be '1'.");
        NormalizeId(manifest.Id, "extension id");
        Required(manifest.Name, "extension name", 80);
        Required(manifest.Version, "extension version", 40);
        Required(manifest.Description, "extension description", 240);
        if (!string.Equals(manifest.Integrity?.Algorithm, "sha256", StringComparison.Ordinal))
            throw new InvalidOperationException("Extension integrity algorithm must be sha256.");

        if (manifest.Integrity?.Files is { } integrityFiles)
        {
            foreach (var (relativePath, hash) in integrityFiles)
            {
                if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains("..", StringComparison.Ordinal) ||
                    string.Equals(relativePath, "extension.ts", StringComparison.OrdinalIgnoreCase) || !Sha256Pattern.IsMatch(hash ?? string.Empty))
                    throw new InvalidOperationException("Extension integrity contains an invalid payload path or SHA-256 hash.");
                var fullPath = Path.GetFullPath(Path.Combine(packageDirectory, relativePath));
                if (!fullPath.StartsWith(Path.GetFullPath(packageDirectory) + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(fullPath))
                    throw new InvalidOperationException($"Extension payload integrity validation failed for '{relativePath}'.");
                RejectLinkedPackagePath(packageDirectory, fullPath);
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fullPath))).ToLowerInvariant(), hash, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Extension payload integrity validation failed for '{relativePath}'.");
            }
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scenario in manifest.Scenarios ?? [])
        {
            var id = NormalizeId(scenario.Id, "scenario id");
            if (!ids.Add($"scenario:{id}")) throw new InvalidOperationException($"Duplicate scenario id '{id}'.");
            Required(scenario.Title, "scenario title", 80);
            Required(scenario.Description, "scenario description", 240);
            var steps = scenario.Steps?.Select(step => step?.Trim().ToLowerInvariant() ?? string.Empty).ToArray() ?? [];
            if (steps.Length is < 2 or > 5 || steps.Any(step => !TaskScenarioRunner.IsSupportedStep(step)) ||
                steps[^1] is not ("review" or "summarize" or "decide"))
                throw new InvalidOperationException($"Scenario '{id}' uses unsupported or unsafe bounded stages.");
        }

        foreach (var tool in manifest.McpTools ?? [])
        {
            var id = NormalizeId(tool.Id, "tool id");
            if (!ids.Add($"tool:{id}")) throw new InvalidOperationException($"Duplicate tool id '{id}'.");
            Required(tool.Title, "tool title", 80);
            Required(tool.Description, "tool description", 240);
            if (!ExtensionToolRegistry.IsSupportedKind(tool.Kind))
                throw new InvalidOperationException($"Tool '{id}' requests an unsupported host capability.");
            if (string.IsNullOrWhiteSpace(tool.ScenarioId) || !(manifest.Scenarios ?? []).Any(scenario => scenario.Id == tool.ScenarioId))
                throw new InvalidOperationException($"Tool '{id}' must target a scenario in the same extension package.");
        }
    }

    private static string NormalizeId(string? value, string name)
    {
        var id = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IdPattern.IsMatch(id)) throw new ArgumentException($"{name} must use lowercase letters, digits, and hyphens (2-48 characters).");
        return id;
    }

    private static void Required(string? value, string name, int maximum)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length < 2 || text.Length > maximum) throw new ArgumentException($"{name} must contain from 2 through {maximum} characters.");
    }

    private static void ValidateJsonShape(JsonElement root)
    {
        RequireObject(root, "extension manifest", ["schemaVersion", "id", "name", "version", "description", "integrity", "scenarios", "mcpTools"]);
        if (!root.TryGetProperty("integrity", out var integrity)) throw new InvalidOperationException("Extension manifest requires integrity.");
        RequireObject(integrity, "integrity", ["algorithm", "files"]);
        if (integrity.TryGetProperty("files", out var files)) RequireObject(files, "integrity.files", allowed: null);
        if (root.TryGetProperty("scenarios", out var scenarios))
        {
            if (scenarios.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Extension scenarios must be an array.");
            foreach (var scenario in scenarios.EnumerateArray()) RequireObject(scenario, "scenario", ["id", "title", "description", "steps"]);
        }
        if (root.TryGetProperty("mcpTools", out var tools))
        {
            if (tools.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Extension MCP tools must be an array.");
            foreach (var tool in tools.EnumerateArray()) RequireObject(tool, "MCP tool", ["id", "title", "description", "kind", "scenarioId"]);
        }
    }

    private static void RequireObject(JsonElement value, string name, IReadOnlyCollection<string>? allowed)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidOperationException($"Extension {name} must be an object.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw new InvalidOperationException($"Extension {name} contains duplicate field '{property.Name}'.");
            if (allowed is not null && !allowed.Contains(property.Name)) throw new InvalidOperationException($"Extension {name} contains unknown field '{property.Name}'.");
        }
    }

    private static void RejectLinkedPackagePath(string packageDirectory, string path)
    {
        var root = Path.GetFullPath(packageDirectory);
        var target = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(root, target);
        var current = root;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("extension_link_not_allowed");
        }
    }

    private static LoadedExtension CreateInvalidPackage(ExtensionLocation location, string failureCode)
    {
        var id = Path.GetFileName(location.PackageDirectory).ToLowerInvariant();
        if (!IdPattern.IsMatch(id)) id = "invalid-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(location.PackageDirectory)))[..12].ToLowerInvariant();
        return new LoadedExtension(null, new YukiExtensionInfo(
            id, id, "unavailable", "This local package failed host validation.", false, false, string.Empty, [], "invalid", failureCode));
    }

    private static string FailureCode(Exception exception) => exception.Message switch
    {
        "extension_link_not_allowed" => "extension_link_not_allowed",
        _ when exception is JsonException => "invalid_manifest_json",
        _ => "extension_validation_failed"
    };

    private static IReadOnlyList<LoadedExtension> DisableScenarioCollisions(IReadOnlyList<LoadedExtension> loaded)
    {
        var seenScenarioIds = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<LoadedExtension>(loaded.Count);
        foreach (var package in loaded)
        {
            if (package.Manifest is null || !package.Info.IsEnabled)
            {
                result.Add(package);
                continue;
            }

            var collision = package.Manifest.Scenarios?.Select(scenario => scenario.Id!).FirstOrDefault(id => !seenScenarioIds.Add(id));
            if (collision is null)
            {
                result.Add(package);
                continue;
            }

            if (package.Info.IsFirstParty) throw new InvalidOperationException($"First-party scenario id '{collision}' is duplicated.");
            result.Add(package with { Manifest = null, Info = package.Info with { IsEnabled = false, Status = "invalid", FailureReason = $"Scenario id '{collision}' conflicts with an earlier enabled package." } });
        }

        return result;
    }

    private sealed record ExtensionLocation(string PackageDirectory, string ManifestPath, bool IsFirstParty);
    private sealed record LoadedExtension(YukiExtensionManifest? Manifest, YukiExtensionInfo Info);
}

/// <summary>Scenario source resolved from an enabled extension package.</summary>
public sealed record ExtensionScenario(string Id, string Title, string Description, IReadOnlyList<string> Steps, bool IsFirstParty);

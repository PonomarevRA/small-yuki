using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.ModelSetup;

/// <summary>Resolves bundled model identities and atomically remembers the last successful selection outside the app bundle.</summary>
public sealed class LocalModelCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly string _selectionPath;
    public IReadOnlyList<ModelManifest> Models { get; }

    /// <summary>Loads the original manifest plus optional bundled alternatives; catalog filenames stay under the models directory.</summary>
    public LocalModelCatalog(string manifestPath, string dataRoot)
    {
        _selectionPath = Path.Combine(dataRoot, "selected-model.json");
        var primary = ModelManifestReader.Load(manifestPath);
        var models = new List<ModelManifest> { primary };
        var catalogPath = Path.Combine(Path.GetDirectoryName(manifestPath)!, "model-catalog.json");
        if (File.Exists(catalogPath))
        {
            var additional = JsonSerializer.Deserialize<ModelManifest[]>(File.ReadAllText(catalogPath), JsonOptions)
                ?? throw new InvalidOperationException("Model catalog is empty.");
            models.AddRange(additional);
        }
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var model in models)
        {
            ModelManifestReader.Validate(model);
            if (Path.GetFileName(model.FileName) != model.FileName || model.FileName.Contains('\\') ||
                !identities.Add(Identity(model)))
                throw new InvalidOperationException("Model catalog contains an unsafe filename or duplicate identity.");
        }
        Models = models.AsReadOnly();
    }

    /// <summary>Uses only a known bundled identity; missing or damaged selection state falls back to the original model.</summary>
    public ModelManifest ReadSelected()
    {
        try
        {
            if (File.Exists(_selectionPath))
            {
                var id = JsonSerializer.Deserialize<string>(File.ReadAllText(_selectionPath));
                foreach (var model in Models) if (Identity(model) == id) return model;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
        return Models[0];
    }

    /// <summary>Commits selection after startup succeeds; a failed write leaves the previous complete file intact.</summary>
    public void SaveSelected(ModelManifest model)
    {
        if (!Models.Contains(model)) throw new ArgumentException("Unknown model.", nameof(model));
        Directory.CreateDirectory(Path.GetDirectoryName(_selectionPath)!);
        var temporary = _selectionPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(Identity(model)));
            File.Move(temporary, _selectionPath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static string Identity(ModelManifest model) => string.IsNullOrWhiteSpace(model.Id) ? model.FileName : model.Id;

    /// <summary>Excludes partial and truncated downloads from selectable installed models.</summary>
    public static bool IsInstalled(ModelManifest model, string path) => File.Exists(path) &&
        (model.SizeBytes is null || new FileInfo(path).Length == model.SizeBytes);
}

/// <summary>Public selection state contains catalog labels and readiness, never caller-controlled paths or commands.</summary>
public sealed record LocalModelChoice(string Id, string Name, string FileName, bool Installed, string MemoryHint);
public sealed record LocalModelSelection(string? ActiveId, bool Busy, bool CanSwitch, string Message, IReadOnlyList<LocalModelChoice> Models)
{
    public ModelRuntimeInfo? Runtime { get; init; }
}
public sealed record SelectLocalModelRequest(string ModelId);
public sealed record ModelSelectionResult(bool Accepted, string Message);

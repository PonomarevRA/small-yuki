using System.Text.Json;

namespace SmallYuki.Mcp;

public sealed record ModelManifest
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public long? SizeBytes { get; init; }
    public string MemoryHint { get; init; } = string.Empty;
    public string Alias { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public string Sha256 { get; init; } = string.Empty;
}

public static class ModelManifestReader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static ModelManifest Load(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException("Model manifest was not found.", manifestPath);
        }

        var manifest = JsonSerializer.Deserialize<ModelManifest>(File.ReadAllText(manifestPath), JsonOptions)
            ?? throw new InvalidOperationException("Model manifest is empty.");
        if (string.IsNullOrWhiteSpace(manifest.DownloadUrl) && !string.IsNullOrWhiteSpace(manifest.Source))
        {
            manifest = manifest with
            {
                DownloadUrl = $"{manifest.Source.TrimEnd('/')}/resolve/main/{manifest.FileName}"
            };
        }

        Validate(manifest);
        return manifest;
    }

    public static void Validate(ModelManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(manifest.FileName) ||
            string.IsNullOrWhiteSpace(manifest.DownloadUrl) ||
            string.IsNullOrWhiteSpace(manifest.Sha256) ||
            manifest.Sha256.Length != 64)
        {
            throw new InvalidOperationException("Model manifest is incomplete.");
        }

        if (!Uri.TryCreate(manifest.DownloadUrl, UriKind.Absolute, out var downloadUri) ||
            downloadUri.Scheme is not "http" and not "https")
        {
            throw new InvalidOperationException("Model manifest download URL must be absolute HTTP(S).");
        }
    }
}

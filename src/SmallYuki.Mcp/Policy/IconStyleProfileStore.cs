using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Separate bounded local profile store. Profiles affect icon appearance only, never prompts or capabilities.</summary>
public sealed class IconStyleProfileStore(YukiOptions options)
{
    private const int MaxCustomProfiles = 20;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly IconStyleProfile[] BuiltIns =
    [new("minimal", "Minimal", "mono", 2, false, true), new("rounded", "Rounded", "ocean", 2, true, true), new("bold", "Bold", "sunset", 4, true, true)];
    private readonly string _path = Path.Combine(options.DataPath, "icon-style-profiles.json");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IconStyleProfilesSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken); try { return await ReadAsync(cancellationToken); } finally { _gate.Release(); }
    }
    public async Task<IconStyleProfilesSnapshot> SaveAsync(string? expectedRevision, IReadOnlyList<IconStyleProfile>? profiles, CancellationToken cancellationToken)
    {
        var normalized = Normalize(profiles);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = await ReadAsync(cancellationToken);
            if (!string.Equals(expectedRevision, current.Revision, StringComparison.Ordinal)) throw new IconProfilesRevisionConflictException();
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(new Persisted(normalized), Json), cancellationToken);
            File.Move(temp, _path, true);
            return CreateSnapshot(normalized);
        }
        finally { _gate.Release(); }
    }
    public async Task<(IconStyleProfile Profile, string Revision)> ResolveAsync(string? id, CancellationToken cancellationToken)
    {
        var snapshot = await GetAsync(cancellationToken);
        var profile = snapshot.Profiles.SingleOrDefault(item => item.Id == (id?.Trim().ToLowerInvariant() ?? "minimal"));
        return profile is null ? throw new ArgumentException("The selected icon style profile was not found.", nameof(id)) : (profile, snapshot.Revision);
    }
    private async Task<IconStyleProfilesSnapshot> ReadAsync(CancellationToken token)
    {
        if (!File.Exists(_path)) return CreateSnapshot([]);
        await using var stream = File.OpenRead(_path);
        return CreateSnapshot(Normalize((await JsonSerializer.DeserializeAsync<Persisted>(stream, Json, token))?.Profiles));
    }
    private static IconStyleProfilesSnapshot CreateSnapshot(IReadOnlyList<IconStyleProfile> custom)
    {
        var all = BuiltIns.Concat(custom).ToArray();
        var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(custom, Json))))[..16].ToLowerInvariant();
        return new(revision, all, MaxCustomProfiles);
    }
    private static IconStyleProfile[] Normalize(IReadOnlyList<IconStyleProfile>? profiles)
    {
        var result = new List<IconStyleProfile>();
        foreach (var raw in profiles ?? [])
        {
            var id = raw.Id?.Trim().ToLowerInvariant() ?? string.Empty;
            var name = raw.Name?.Trim() ?? string.Empty;
            var palette = raw.Palette?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z][a-z0-9-]{1,31}$") || BuiltIns.Any(x => x.Id == id) || name.Length is < 2 or > 48 || palette is not ("mono" or "ocean" or "sunset") || raw.StrokeWidth is < 1 or > 8 || result.Any(x => x.Id == id))
                throw new ArgumentException("Icon profiles must have a unique safe id, bounded name, supported palette, and stroke width from 1 through 8.", nameof(profiles));
            result.Add(new IconStyleProfile(id, name, palette, raw.StrokeWidth, raw.Rounded, false));
        }
        if (result.Count > MaxCustomProfiles) throw new ArgumentException($"At most {MaxCustomProfiles} custom icon profiles are allowed.", nameof(profiles));
        return result.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
    }
    private sealed record Persisted(IReadOnlyList<IconStyleProfile>? Profiles);
}

using System.Globalization;

namespace SmallYuki.Observability;

/// <summary>Shared per-user journals remain independent of workspace and LanceDB configuration.</summary>
public sealed record ObservabilityOptions
{
    public string Directory { get; }
    public bool Enabled { get; }
    public long ActivityMaxBytes { get; }
    public long TechnicalMaxBytes { get; }

    /// <summary>Rejects roots/relative paths and quotas outside 64KiB–500MB activity / 128KiB–100MB technical, before any I/O.</summary>
    public ObservabilityOptions(string Directory, bool Enabled = true, long ActivityMaxBytes = 50_000_000, long TechnicalMaxBytes = 100_000_000)
    {
        if (string.IsNullOrWhiteSpace(Directory) || Directory.Length > 4096 || Directory.Contains('\0') || !Path.IsPathFullyQualified(Directory) ||
            ActivityMaxBytes is < 65536 or > 500_000_000 || TechnicalMaxBytes is < 131072 or > 100_000_000)
            throw new ArgumentException("Invalid observability configuration.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Directory));
        if (path == Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!)) throw new ArgumentException("Invalid observability configuration.");
        this.Directory = JournalPaths.CanonicalDirectory(path); this.Enabled = Enabled;
        this.ActivityMaxBytes = ActivityMaxBytes; this.TechnicalMaxBytes = TechnicalMaxBytes;
    }

    /// <summary>Reads only explicit producer settings; no Observer origin, source registration or live content configuration is read.</summary>
    public static ObservabilityOptions FromEnvironment(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var enabled = environment("SMALL_YUKI_OBSERVABILITY_ENABLED");
        if (enabled is not null && !bool.TryParse(enabled, out _)) throw new ArgumentException("Invalid observability configuration.");
        var directory = environment("SMALL_YUKI_OBSERVABILITY_DIR");
        if (string.IsNullOrWhiteSpace(directory))
            directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SmallYuki", "observability");
        return new(directory, enabled is null || bool.Parse(enabled),
            Quota(environment("SMALL_YUKI_ACTIVITY_MAX_BYTES"), 50_000_000), Quota(environment("SMALL_YUKI_TECHNICAL_MAX_BYTES"), 100_000_000));
    }

    /// <summary>Parses only bounded numeric syntax; the shared constructor enforces both quota ranges.</summary>
    private static long Quota(string? value, long fallback)
    {
        return value is null ? fallback : long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
    }
}

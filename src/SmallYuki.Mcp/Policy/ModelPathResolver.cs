namespace SmallYuki.Mcp;

/// <summary>Resolves persistent data locations and model file paths for first-run setup.</summary>
public static class ModelPathResolver
{
    public static string ResolveHome()
    {
        var configured = Environment.GetEnvironmentVariable("SMALL_YUKI_HOME");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured);
        }

        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "small-yuki");
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library",
                "Application Support",
                "small-yuki");
        }

        var stateHome = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        var basePath = string.IsNullOrWhiteSpace(stateHome)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state")
            : stateHome;
        return Path.Combine(basePath, "small-yuki");
    }

    public static bool IsModelPathExplicit() =>
        string.Equals(Environment.GetEnvironmentVariable("SMALL_YUKI_MODEL_PATH_EXPLICIT"), "1", StringComparison.Ordinal);

    public static bool ShouldAutoDownloadModel() =>
        string.Equals(Environment.GetEnvironmentVariable("SMALL_YUKI_AUTO_DOWNLOAD_MODEL"), "1", StringComparison.Ordinal);

    public static string ResolveManifestPath(string contentRootPath)
    {
        var bundled = Path.Combine(contentRootPath, "models", "model-manifest.json");
        if (File.Exists(bundled))
        {
            return bundled;
        }

        var repository = Path.GetFullPath(Path.Combine(contentRootPath, "..", "..", "..", "models", "model-manifest.json"));
        if (File.Exists(repository))
        {
            return repository;
        }

        throw new FileNotFoundException("Model manifest was not found near the Control host.", bundled);
    }

    public static string ResolveModelPath(ModelManifest manifest)
    {
        var configured = Environment.GetEnvironmentVariable("SMALL_YUKI_MODEL_PATH");
        if (IsModelPathExplicit() && !string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured);
        }

        return Path.Combine(ResolveHome(), "models", manifest.FileName);
    }

    public static string ResolveLlamaServerPath(string? bundleBinDirectory = null)
    {
        var configured = Environment.GetEnvironmentVariable("SMALL_YUKI_LLAMA_SERVER_BIN");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured);
        }

        var runtimeCandidate = Path.Combine(ResolveHome(), "runtime", OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server");
        if (File.Exists(runtimeCandidate))
        {
            return runtimeCandidate;
        }

        if (!string.IsNullOrWhiteSpace(bundleBinDirectory))
        {
            var bundled = Path.Combine(bundleBinDirectory, OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server");
            if (File.Exists(bundled))
            {
                return bundled;
            }
        }

        return runtimeCandidate;
    }
}

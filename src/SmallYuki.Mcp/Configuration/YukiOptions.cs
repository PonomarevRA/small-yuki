namespace SmallYuki.Mcp;

public sealed record YukiOptions(
    string LlamaBaseUrl,
    string Model,
    string DataPath,
    string ProjectId,
    int RequestTimeoutSeconds,
    string WorkspaceRoot,
    int QueueLimit,
    int ContextWindowTokens = YukiOptions.DefaultContextWindowTokens,
    int FinalResponseTokens = YukiOptions.DefaultFinalResponseTokens,
    int MaximumResponseContinuations = YukiOptions.DefaultMaximumResponseContinuations,
    bool PrivateMetricsEnabled = false,
    string ModelProfile = "small",
    bool ReviewJsonSchemaConstraintEnabled = false,
    bool SupportsThinking = false,
    bool? EnableThinking = null,
    bool McpJsonSchemaConstraintEnabled = false,
    bool ExactPromptBudgetEnabled = false)
{
    /// <summary>
    /// Default llama.cpp context size. It matches the bundled launch scripts and the measured local-runtime
    /// baseline; callers can use <c>SMALL_YUKI_CONTEXT_SIZE</c> when launching both processes together.
    /// </summary>
    public const int DefaultContextWindowTokens = 8_192;
    /// <summary>Per-call output budget for a final answer. It is intentionally independent from short planning phases.</summary>
    public const int DefaultFinalResponseTokens = 2_048;
    /// <summary>Maximum extra calls used only when llama-server reports that a final answer hit its output limit.</summary>
    public const int DefaultMaximumResponseContinuations = 32;

    /// <summary>
    /// Captures model, context, continuation and capability settings for this host process.
    /// Thinking is enabled by default only when support is explicitly declared; changing a model requires a host restart.
    /// </summary>
    /// <returns>Validated loopback/workspace settings with bounded operational budgets.</returns>
    /// <exception cref="InvalidOperationException">Endpoint, workspace or model-profile settings are unsupported.</exception>
    public static YukiOptions FromEnvironment()
    {
        var llamaBaseUrl = Environment.GetEnvironmentVariable("SMALL_YUKI_LLAMA_BASE_URL") ?? "http://127.0.0.1:8081/v1/";
        var uri = new Uri(llamaBaseUrl, UriKind.Absolute);
        if (!uri.IsLoopback || uri.Scheme != Uri.UriSchemeHttp)
        {
            throw new InvalidOperationException("SMALL_YUKI_LLAMA_BASE_URL must be an HTTP loopback address.");
        }

        var configuredWorkspace = Environment.GetEnvironmentVariable("SMALL_YUKI_WORKSPACE_ROOT");
        if (string.IsNullOrWhiteSpace(configuredWorkspace))
        {
            throw new InvalidOperationException("SMALL_YUKI_WORKSPACE_ROOT must name an absolute existing workspace directory.");
        }

        return new YukiOptions(
            llamaBaseUrl,
            Environment.GetEnvironmentVariable("SMALL_YUKI_MODEL") ?? "small-yuki-local",
            Environment.GetEnvironmentVariable("SMALL_YUKI_DATA_PATH") ?? Path.GetFullPath("data/lancedb"),
            Environment.GetEnvironmentVariable("SMALL_YUKI_PROJECT_ID") ?? "default",
            int.TryParse(Environment.GetEnvironmentVariable("SMALL_YUKI_REQUEST_TIMEOUT_SECONDS"), out var timeout) && timeout is > 0 and <= 600 ? timeout : 240,
            NormalizeWorkspaceRoot(configuredWorkspace),
            int.TryParse(Environment.GetEnvironmentVariable("SMALL_YUKI_QUEUE_LIMIT"), out var queueLimit) && queueLimit is > 0 and <= 100 ? queueLimit : 16,
            int.TryParse(Environment.GetEnvironmentVariable("SMALL_YUKI_CONTEXT_SIZE"), out var contextWindow) && contextWindow is >= 1_024 and <= 131_072
                ? contextWindow
                : DefaultContextWindowTokens,
            int.TryParse(Environment.GetEnvironmentVariable("SMALL_YUKI_MAX_RESPONSE_TOKENS"), out var finalResponseTokens) && finalResponseTokens is >= 256 and <= 4_096
                ? finalResponseTokens
                : DefaultFinalResponseTokens,
            int.TryParse(Environment.GetEnvironmentVariable("SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS"), out var continuationCount) && continuationCount is >= 0 and <= 128
                ? continuationCount
                : DefaultMaximumResponseContinuations,
            string.Equals(Environment.GetEnvironmentVariable("SMALL_YUKI_PRIVATE_METRICS_ENABLED"), "true", StringComparison.OrdinalIgnoreCase),
            ParseModelProfile(Environment.GetEnvironmentVariable("SMALL_YUKI_MODEL_PROFILE")),
            string.Equals(Environment.GetEnvironmentVariable("SMALL_YUKI_REVIEW_JSON_SCHEMA_CONSTRAINT"), "true", StringComparison.OrdinalIgnoreCase),
            string.Equals(Environment.GetEnvironmentVariable("SMALL_YUKI_MODEL_SUPPORTS_THINKING"), "true", StringComparison.OrdinalIgnoreCase),
            bool.TryParse(Environment.GetEnvironmentVariable("SMALL_YUKI_ENABLE_THINKING"), out var thinking) ? thinking : null,
            string.Equals(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_JSON_SCHEMA_CONSTRAINT"), "true", StringComparison.OrdinalIgnoreCase),
            string.Equals(Environment.GetEnvironmentVariable("SMALL_YUKI_EXACT_PROMPT_BUDGET"), "true", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Validates the host-owned workspace before any component can enumerate or read its contents.</summary>
    internal static string NormalizeWorkspaceRoot(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Path.IsPathRooted(workspaceRoot))
        {
            throw new InvalidOperationException("SMALL_YUKI_WORKSPACE_ROOT must be an absolute path.");
        }

        var requestedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        var requestedDirectory = new DirectoryInfo(requestedPath);
        if (!requestedDirectory.Exists)
        {
            throw new InvalidOperationException("SMALL_YUKI_WORKSPACE_ROOT must name an existing directory.");
        }

        // The configured root itself must be host-owned, never an alias. Platform aliases in an ancestor (for
        // example macOS /var -> /private/var) are canonicalized below so temporary workspaces remain usable.
        if (IsReparsePoint(requestedDirectory))
        {
            throw new InvalidOperationException("SMALL_YUKI_WORKSPACE_ROOT cannot be a symbolic link or reparse point.");
        }

        return CanonicalizeAncestorAliases(requestedPath);
    }

    private static string CanonicalizeAncestorAliases(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath) ?? throw new InvalidOperationException("Workspace root has no filesystem root.");
        var relativePath = Path.GetRelativePath(root, fullPath);
        var current = root;
        var segments = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < segments.Length; index++)
        {
            current = Path.Combine(current, segments[index]);

            // The final segment was checked by the caller and must never be resolved: a configured symlink root
            // is rejected rather than silently accepted under its target.
            if (index == segments.Length - 1)
            {
                continue;
            }

            var directory = new DirectoryInfo(current);
            if (!IsReparsePoint(directory))
            {
                continue;
            }

            var target = directory.ResolveLinkTarget(returnFinalTarget: true) as DirectoryInfo;
            if (target is null || !target.Exists)
            {
                throw new InvalidOperationException("SMALL_YUKI_WORKSPACE_ROOT contains an unresolved ancestor alias.");
            }

            current = Path.TrimEndingDirectorySeparator(target.FullName);
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    private static bool IsReparsePoint(FileSystemInfo info) =>
        info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static string ParseModelProfile(string? value)
    {
        var profile = value?.Trim().ToLowerInvariant();
        return profile switch
        {
            null or "" or "small" => "small",
            "medium" or "large" => profile,
            _ => throw new InvalidOperationException("SMALL_YUKI_MODEL_PROFILE must be small, medium, or large.")
        };
    }
}

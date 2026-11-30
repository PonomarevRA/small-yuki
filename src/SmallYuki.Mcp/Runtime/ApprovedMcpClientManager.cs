using SmallYuki.Observability;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;

namespace SmallYuki.Mcp;

/// <summary>
/// Connects only to explicitly configured local stdio MCP servers. It intentionally has no model-facing
/// function-calling integration: a caller must submit an <see cref="ApprovedMcpToolCall"/> itself.
/// </summary>
public sealed class ApprovedMcpClientManager(YukiOptions options, LocalPolicyStore policy, ILogger<ApprovedMcpClientManager> logger, OperationJournal? journal = null)
{
    private const int MaximumArgumentsChars = 24_000;
    private const int MaximumResultChars = 100_000;
    private static readonly HashSet<string> AllowedEnvironmentKeys = new(StringComparer.Ordinal) { "HOME", "USER", "PATH", "PYTHONPATH" };
    private readonly string _configurationPath = Path.GetFullPath(
        Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")
        ?? Path.Combine(options.DataPath, "mcp-servers.json"));
    private readonly SemaphoreSlim _configurationGate = new(1, 1);

    /// <summary>
    /// Reads the local configuration only. This never starts an MCP child process.
    /// </summary>
    public async Task<McpClientConfiguration> GetConfigurationAsync(CancellationToken cancellationToken)
    {
        await _configurationGate.WaitAsync(cancellationToken);
        try
        {
            var configuration = await McpClientConfigurationLoader.LoadAsync(_configurationPath, cancellationToken);
            var servers = NormalizeServers(configuration.Servers ?? Array.Empty<ApprovedMcpServer>());
            ValidateServers(servers);
            return new McpClientConfiguration(servers.ToArray());
        }
        finally
        {
            _configurationGate.Release();
        }
    }

    /// <summary>
    /// Validates and atomically saves the local stdio allowlist. It never connects to or executes a configured server.
    /// </summary>
    public async Task SaveConfigurationAsync(McpClientConfiguration configuration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var servers = NormalizeServers(configuration.Servers ?? Array.Empty<ApprovedMcpServer>());
        ValidateServers(servers);

        await _configurationGate.WaitAsync(cancellationToken);
        try
        {
            await McpClientConfigurationLoader.SaveAsync(
                new McpClientConfiguration(servers.ToArray()),
                _configurationPath,
                cancellationToken);
        }
        finally
        {
            _configurationGate.Release();
        }
    }

    public async Task<IReadOnlyList<ApprovedMcpTool>> ListToolsAsync(CancellationToken cancellationToken)
    {
        await policy.EnsureEnabledAsync(YukiCapability.McpClient, cancellationToken);
        var servers = await LoadValidatedServersAsync(cancellationToken);
        var tools = new List<ApprovedMcpTool>();

        foreach (var server in servers)
        {
            using var timeout = CreateCallTimeout(cancellationToken);
            await using var client = await ConnectAsync(server, timeout.Token);
            var available = await client.ListToolsAsync(cancellationToken: timeout.Token);
            tools.AddRange(available
                .Where(tool => IsToolAllowed(server, tool.Name))
                .Select(tool => new ApprovedMcpTool(server.Id, tool.Name, tool.Title, tool.Description) { InputSchema = tool.JsonSchema.Clone() }));
        }

        return tools;
    }

    /// <summary>Discovers schemas for one pinned target without starting any unrelated configured server.</summary>
    /// <param name="serverId">Exact configured local server identity.</param>
    /// <param name="fingerprint">Reviewed target configuration fingerprint.</param>
    /// <param name="token">Caller cancellation and discovery deadline.</param>
    /// <returns>Only tools from the target's existing exact allowlist.</returns>
    public async Task<IReadOnlyList<ApprovedMcpTool>> ListPinnedToolsAsync(string serverId, string fingerprint, CancellationToken token)
    {
        await policy.EnsureEnabledAsync(YukiCapability.McpClient, token);
        var server = (await LoadValidatedServersAsync(token)).SingleOrDefault(item => item.Id == serverId)
            ?? throw new InvalidOperationException("MCP target is not configured.");
        if (MiniAssistantTargetFingerprint.Compute(server) != fingerprint)
            throw new InvalidOperationException("Reviewed MCP target configuration changed.");
        using var timeout = CreateCallTimeout(token);
        await using var client = await ConnectAsync(server, timeout.Token);
        var available = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var result = new List<ApprovedMcpTool>();
        foreach (var tool in available)
        {
            if (!IsToolAllowed(server, tool.Name)) continue;
            result.Add(new(server.Id, tool.Name, tool.Title, tool.Description) { InputSchema = tool.JsonSchema.Clone() });
        }
        return result;
    }

    /// <summary>Opens one pinned client and captures only its allowlisted catalog for a workflow.</summary>
    internal async Task<PinnedWorkflowMcpConnection> OpenPinnedWorkflowAsync(string serverId, string fingerprint, CancellationToken token)
    {
        var server = await ValidatePinnedWorkflowAsync(serverId, fingerprint, token);
        using var timeout = CreateCallTimeout(token);
        var client = await ConnectAsync(server, timeout.Token);
        PinnedWorkflowMcpConnection? connection = null;
        try
        {
            connection = new PinnedWorkflowMcpConnection(client);
            var available = await client.ListToolsAsync(cancellationToken: timeout.Token);
            connection.Tools = available.Where(tool => IsToolAllowed(server, tool.Name))
                .Select(tool => new ApprovedMcpTool(server.Id, tool.Name, tool.Title, tool.Description)
                    { InputSchema = tool.JsonSchema.Clone() }).ToArray();
            connection.EnsureCatalogCurrent();
            return connection;
        }
        catch
        {
            if (connection is null) await client.DisposeAsync();
            else await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Checks the current local policy and exact target pin without opening a process.</summary>
    internal async Task<ApprovedMcpServer> ValidatePinnedWorkflowAsync(string serverId, string fingerprint, CancellationToken token)
    {
        await policy.EnsureEnabledAsync(YukiCapability.McpClient, token);
        var server = (await LoadValidatedServersAsync(token)).SingleOrDefault(item => item.Id == serverId)
            ?? throw new InvalidOperationException("MCP target is not configured.");
        if (MiniAssistantTargetFingerprint.Compute(server) != fingerprint)
            throw new InvalidOperationException("Reviewed MCP target configuration changed.");
        return server;
    }

    /// <summary>Dispatches on the scoped client after repeating local policy and target validation.</summary>
    internal Task<ApprovedMcpToolResult> CallWorkflowToolAsync(ApprovedMcpToolCall request, string fingerprint,
        PinnedWorkflowMcpConnection connection, CancellationToken token) =>
        CallApprovedToolCoreAsync(request, fingerprint, token, connection);

    /// <summary>Performs one explicitly selected tool call under the existing policy and exact allowlist.</summary>
    public Task<ApprovedMcpToolResult> CallApprovedToolAsync(ApprovedMcpToolCall request, CancellationToken cancellationToken) =>
        CallApprovedToolCoreAsync(request, null, cancellationToken);

    /// <summary>
    /// Pins a mini-assistant call to the reviewed target configuration. The fingerprint is checked on
    /// the same validated snapshot used to connect; configuration changes cannot redirect this call.
    /// Executable bytes at a trusted path are not attested by this configuration fingerprint.
    /// </summary>
    public Task<ApprovedMcpToolResult> CallApprovedToolPinnedAsync(
        ApprovedMcpToolCall request, string expectedFingerprint, CancellationToken cancellationToken)
    {
        if (expectedFingerprint is null || expectedFingerprint.Length != 64 ||
            expectedFingerprint.Any(character => !char.IsAsciiHexDigitLower(character)))
        {
            throw new ArgumentException("A reviewed target fingerprint is required.", nameof(expectedFingerprint));
        }
        return CallApprovedToolCoreAsync(request, expectedFingerprint, cancellationToken);
    }

    /// <summary>Validates once, optionally verifies the reviewed identity, and connects using that exact local snapshot.</summary>
    private async Task<ApprovedMcpToolResult> CallApprovedToolCoreAsync(
        ApprovedMcpToolCall request, string? expectedFingerprint, CancellationToken cancellationToken,
        PinnedWorkflowMcpConnection? connection = null)
    {
        await policy.EnsureEnabledAsync(YukiCapability.McpClient, cancellationToken);
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        var server = (await LoadValidatedServersAsync(cancellationToken))
            .SingleOrDefault(candidate => string.Equals(candidate.Id, request.ServerId, StringComparison.Ordinal));
        if (server is null)
        {
            throw new InvalidOperationException($"MCP server '{request.ServerId}' is not configured.");
        }

        if (expectedFingerprint is not null &&
            !string.Equals(MiniAssistantTargetFingerprint.Compute(server), expectedFingerprint, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Reviewed MCP target configuration changed.");
        }

        if (!IsToolAllowed(server, request.ToolName))
        {
            throw new InvalidOperationException($"Tool '{request.ToolName}' is not approved for MCP server '{server.Id}'.");
        }

        using var timeout = CreateCallTimeout(cancellationToken);
        if (connection is not null)
        {
            connection.EnsureCatalogCurrent();
            if (!connection.Tools.Any(tool => tool.Name == request.ToolName))
                throw new InvalidOperationException("Approved tool is not in the pinned workflow catalog.");
            return await DispatchAsync(server, request, connection.Client, timeout.Token, cancellationToken);
        }

        await using var client = await ConnectAsync(server, timeout.Token);
        var available = await client.ListToolsAsync(cancellationToken: timeout.Token);
        if (!available.Any(tool => string.Equals(tool.Name, request.ToolName, StringComparison.Ordinal)))
            throw new InvalidOperationException($"Approved tool '{request.ToolName}' is not advertised by MCP server '{server.Id}'.");

        return await DispatchAsync(server, request, client, timeout.Token, cancellationToken);
    }

    /// <summary>Runs one already authorized dispatch and normalizes its bounded result.</summary>
    private async Task<ApprovedMcpToolResult> DispatchAsync(ApprovedMcpServer server, ApprovedMcpToolCall request,
        McpClient client, CancellationToken dispatchToken, CancellationToken cancellationToken)
    {
        using var observation = journal?.Begin("OutboundMcp", server.Id, request.ToolName);
        logger.LogInformation("Calling approved local MCP tool {ServerId}/{ToolName}", server.Id, request.ToolName);
        try
        {
            var result = await client.CallToolAsync(
                request.ToolName,
                ToArguments(request.Arguments),
                cancellationToken: dispatchToken);
            // This is JSON data, never HTML. Count actual Unicode text rather than six-character Cyrillic escapes.
            var resultJson = JsonSerializer.Serialize(result, new JsonSerializerOptions
                { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            var truncated = resultJson.Length > MaximumResultChars;
            var hasValidContent = false;
            var content = truncated ? EmptyContent() : ExtractContent(resultJson, out hasValidContent);
            var reason = truncated
                ? "truncated"
                : result.IsError == true
                    ? "tool_failed"
                    : hasValidContent
                        ? "completed"
                        : "invalid_result";

            observation?.Complete(reason == "completed" ? "succeeded" : "failed");
            return new ApprovedMcpToolResult(
                server.Id,
                request.ToolName,
                result.IsError == true,
                truncated ? JsonSerializer.Serialize(new { truncated = true, preview = resultJson[..MaximumResultChars] }) : resultJson,
                truncated)
            {
                Content = content,
                Reason = reason
            };
        }
        catch (JsonException)
        {
            observation?.Complete("failed");
            return InvalidResult(server.Id, request.ToolName);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            observation?.Complete("cancelled");
            throw;
        }
        catch
        {
            observation?.Complete("failed");
            throw;
        }
    }

    public async Task<McpClientStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var enabled = (await policy.GetAsync(cancellationToken)).IsEnabled(YukiCapability.McpClient);
        var servers = await LoadValidatedServersAsync(cancellationToken);
        return new McpClientStatus(enabled, servers.Select(server => server.Id).ToArray());
    }

    private async Task<IReadOnlyList<ApprovedMcpServer>> LoadValidatedServersAsync(CancellationToken cancellationToken)
    {
        var configuration = await GetConfigurationAsync(cancellationToken);
        return configuration.Servers ?? Array.Empty<ApprovedMcpServer>();
    }

    private void ValidateServers(IReadOnlyList<ApprovedMcpServer> servers)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var server in servers)
        {
            if (server is null)
            {
                throw new InvalidOperationException("MCP server configuration cannot contain null entries.");
            }

            ValidateServer(server, ids);
        }
    }

    private async Task<McpClient> ConnectAsync(ApprovedMcpServer server, CancellationToken cancellationToken)
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = server.Id,
            Command = server.Command,
            Arguments = server.SafeArguments.ToList(),
            WorkingDirectory = server.WorkingDirectory,
            // Do not leak credentials or proxy variables into a child MCP server.
            InheritEnvironmentVariables = false,
            EnvironmentVariables = ResolveEnvironment(server)
        });

        return await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
    }

    /// <summary>Validates an explicit local target and launch directory without starting its process or granting tools.</summary>
    private void ValidateServer(ApprovedMcpServer server, ISet<string> ids)
    {
        if (string.IsNullOrWhiteSpace(server.Id) || server.Id.Length > 100 || !ids.Add(server.Id))
        {
            throw new InvalidOperationException("Every configured MCP server must have a unique non-empty id.");
        }

        if (!Path.IsPathFullyQualified(server.Command) || !File.Exists(server.Command))
        {
            throw new InvalidOperationException($"MCP server '{server.Id}' command must be an existing absolute local file.");
        }

        if (server.SafeAllowedTools.Count == 0
            || server.SafeAllowedTools.Any(tool => string.IsNullOrWhiteSpace(tool) || tool.Length > 200 || tool.Contains('*'))
            || server.SafeAllowedTools.Distinct(StringComparer.Ordinal).Count() != server.SafeAllowedTools.Count)
        {
            throw new InvalidOperationException($"MCP server '{server.Id}' must have a non-empty, unique exact tool allowlist.");
        }

        if (server.SafeArguments.Count > 40 || server.SafeArguments.Any(argument => argument is null || argument.Length > 4_000))
        {
            throw new InvalidOperationException($"MCP server '{server.Id}' has invalid command arguments.");
        }

        if (server.SafeEnvironment.Count > 0 && !string.IsNullOrWhiteSpace(server.RuntimeProfile))
        {
            throw new InvalidOperationException($"MCP server '{server.Id}' must use either an explicit environment or a runtime profile, not both.");
        }

        if (server.SafeEnvironment.Count > AllowedEnvironmentKeys.Count
            || server.SafeEnvironment.Any(pair => !AllowedEnvironmentKeys.Contains(pair.Key) || !IsSafeEnvironmentValue(pair.Key, pair.Value)))
        {
            throw new InvalidOperationException($"MCP server '{server.Id}' environment can contain only bounded explicit HOME, USER, PATH and PYTHONPATH values.");
        }

        if (!string.IsNullOrWhiteSpace(server.RuntimeProfile))
        {
            throw new InvalidOperationException($"MCP server '{server.Id}' cannot use a runtime profile. Configure an explicit safe environment instead.");
        }

        if (server.WorkingDirectory is not null)
        {
            var workingDirectory = Path.GetFullPath(server.WorkingDirectory);
            var workspacePrefix = EnsureTrailingDirectorySeparator(options.WorkspaceRoot);
            var insideWorkspace = EnsureTrailingDirectorySeparator(workingDirectory).StartsWith(workspacePrefix, StringComparison.Ordinal);
            // An installed stdio agent can start beside its executable without touching a protected Documents folder.
            // This exact directory remains part of the reviewed target fingerprint; arbitrary external folders stay rejected.
            var besideExecutable = workingDirectory == Path.GetDirectoryName(Path.GetFullPath(server.Command)) &&
                Directory.Exists(workingDirectory) && (File.GetAttributes(workingDirectory) & FileAttributes.ReparsePoint) == 0;
            if (!Directory.Exists(workingDirectory) || (!insideWorkspace && !besideExecutable))
            {
                throw new InvalidOperationException($"MCP server '{server.Id}' working directory must be inside SMALL_YUKI_WORKSPACE_ROOT or exactly beside its executable.");
            }
        }
    }

    private static void ValidateRequest(ApprovedMcpToolCall request)
    {
        if (string.IsNullOrWhiteSpace(request.ServerId) || string.IsNullOrWhiteSpace(request.ToolName))
        {
            throw new ArgumentException("serverId and toolName are required.", nameof(request));
        }

        if (request.Arguments.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
        {
            throw new ArgumentException("MCP tool arguments must be a JSON object.", nameof(request));
        }

        if (request.Arguments.ValueKind != JsonValueKind.Undefined && request.Arguments.GetRawText().Length > MaximumArgumentsChars)
        {
            throw new ArgumentException($"MCP tool arguments must not exceed {MaximumArgumentsChars} characters.", nameof(request));
        }
    }

    private static IReadOnlyDictionary<string, object?> ToArguments(JsonElement arguments)
    {
        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return new Dictionary<string, object?>();
        }

        return arguments.EnumerateObject().ToDictionary(
            property => property.Name,
            property => (object?)property.Value.Clone(),
            StringComparer.Ordinal);
    }

    private static JsonElement ExtractContent(string resultJson, out bool hasValidContent)
    {
        using var document = JsonDocument.Parse(resultJson);
        if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "content", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.Array
                    && property.Value.GetArrayLength() > 0)
                {
                    hasValidContent = true;
                    return property.Value.Clone();
                }
            }
        }

        hasValidContent = false;
        return EmptyContent();
    }

    private static JsonElement EmptyContent() => JsonSerializer.SerializeToElement(Array.Empty<object>());

    private static ApprovedMcpToolResult InvalidResult(string serverId, string toolName) => new(
        serverId,
        toolName,
        false,
        JsonSerializer.Serialize(new { invalidResult = true }),
        false)
    {
        Content = EmptyContent(),
        Reason = "invalid_result"
    };

    private static bool IsToolAllowed(ApprovedMcpServer server, string toolName) =>
        server.SafeAllowedTools.Contains(toolName, StringComparer.Ordinal);

    private static IReadOnlyList<ApprovedMcpServer> NormalizeServers(IReadOnlyList<ApprovedMcpServer> servers) =>
        servers.ToArray();

    private static Dictionary<string, string?> ResolveEnvironment(ApprovedMcpServer server)
    {
        return server.SafeEnvironment.ToDictionary(pair => pair.Key, pair => (string?)pair.Value, StringComparer.Ordinal);
    }

    private static bool IsSafeEnvironmentValue(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4_096 || value.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            return false;
        }

        return key switch
        {
            "HOME" => Path.IsPathFullyQualified(value) && Directory.Exists(value),
            "USER" => value.All(character => char.IsLetterOrDigit(character) || character is '_' or '-'),
            "PATH" => value.Split(Path.PathSeparator, StringSplitOptions.None).All(Path.IsPathFullyQualified),
            "PYTHONPATH" => value.Split(Path.PathSeparator, StringSplitOptions.None).All(path => Path.IsPathFullyQualified(path) && Directory.Exists(path)),
            _ => false
        };
    }

    private CancellationTokenSource CreateCallTimeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(options.RequestTimeoutSeconds, 120)));
        return timeout;
    }

    private static string EnsureTrailingDirectorySeparator(string path) =>
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
}

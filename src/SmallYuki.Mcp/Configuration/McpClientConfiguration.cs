using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmallYuki.Mcp;

/// <summary>On-disk allowlist for child MCP processes. An absent file enables no external tools.</summary>
public sealed record McpClientConfiguration(IReadOnlyList<ApprovedMcpServer>? Servers)
{
    public static McpClientConfiguration Empty { get; } = new(Array.Empty<ApprovedMcpServer>());
}

/// <summary>One trusted local stdio MCP server and the only tools Yuki may call on it.</summary>
public sealed record ApprovedMcpServer(
    string Id,
    string Command,
    IReadOnlyList<string>? Arguments,
    string? WorkingDirectory,
    IReadOnlyList<string>? AllowedTools,
    IReadOnlyDictionary<string, string>? Environment = null,
    string? RuntimeProfile = null)
{
    [JsonIgnore]
    public IReadOnlyList<string> SafeArguments => Arguments ?? Array.Empty<string>();

    [JsonIgnore]
    public IReadOnlyList<string> SafeAllowedTools => AllowedTools ?? Array.Empty<string>();

    /// <summary>Explicit non-secret variables for a trusted child; an absent map remains empty.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, string> SafeEnvironment => Environment ?? new Dictionary<string, string>();
}

internal static class McpClientConfigurationLoader
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public static async Task<McpClientConfiguration> LoadAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return McpClientConfiguration.Empty;
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<McpClientConfiguration>(stream, SerializerOptions, cancellationToken)
            ?? McpClientConfiguration.Empty;
    }

    /// <summary>Persists a fully validated configuration with an atomic replacement.</summary>
    public static async Task SaveAsync(McpClientConfiguration configuration, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var temporaryPath = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temporaryPath))
            {
                await JsonSerializer.SerializeAsync(stream, configuration, SerializerOptions, cancellationToken);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}

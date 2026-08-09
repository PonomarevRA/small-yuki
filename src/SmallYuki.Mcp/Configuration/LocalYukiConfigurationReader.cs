using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Reads a small allowlisted projection of Yuki's own configuration. It never reads arbitrary files,
/// starts MCP servers, or returns command paths and environment values.
/// </summary>
public sealed class LocalYukiConfigurationReader(
    YukiOptions options,
    LocalPolicyStore policy,
    ApprovedMcpClientManager mcp,
    GlobalBehaviorRulesStore behaviorRules)
{
    private static readonly string[] ConfigurationKeywords =
    [
        "настрой", "конфиг", "configuration", "config", "параметр", "model", "модель", "политик", "mcp"
    ];

    /// <summary>Identifies requests that need a safe local configuration snapshot as factual context.</summary>
    public bool IsConfigurationQuestion(string task) =>
        !string.IsNullOrWhiteSpace(task)
        && ConfigurationKeywords.Any(keyword => task.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns only the allowlisted, non-secret configuration projection.</summary>
    public async Task<YukiConfigurationSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var configuration = await mcp.GetConfigurationAsync(cancellationToken);
        var servers = (configuration.Servers ?? Array.Empty<ApprovedMcpServer>())
            .Select(server => new SafeMcpServerConfiguration(server.Id, server.SafeAllowedTools.ToArray(), server.RuntimeProfile))
            .ToArray();

        var rules = await behaviorRules.GetAsync(cancellationToken);
        return new YukiConfigurationSnapshot(
            options.ProjectId,
            options.Model,
            options.LlamaBaseUrl,
            options.RequestTimeoutSeconds,
            options.QueueLimit,
            options.WorkspaceRoot,
            await policy.GetAsync(cancellationToken),
            servers,
            rules.Rules);
    }

    /// <summary>Serializes the safe snapshot for a prompt while making its data-only boundary explicit.</summary>
    public async Task<string> ReadForModelAsync(CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await ReadAsync(cancellationToken), new JsonSerializerOptions(JsonSerializerDefaults.Web));
}

namespace SmallYuki.Mcp;

/// <summary>Non-secret settings that can safely be displayed or supplied to the local model as data.</summary>
public sealed record YukiConfigurationSnapshot(
    string ProjectId,
    string Model,
    string LlamaBaseUrl,
    int RequestTimeoutSeconds,
    int QueueLimit,
    string WorkspaceRoot,
    LocalPolicy Policy,
    IReadOnlyList<SafeMcpServerConfiguration> McpServers,
    IReadOnlyList<string> GlobalBehaviorRules);

/// <summary>Safe projection of one MCP configuration entry; commands, directories, and environment values stay private.</summary>
public sealed record SafeMcpServerConfiguration(string Id, IReadOnlyList<string> AllowedTools, string? RuntimeProfile);

using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace SmallYuki.Mcp;

/// <summary>Maps a declarative extension capability to a fixed host implementation. Dynamic TypeScript is never run.</summary>
public sealed class ExtensionToolRegistry(ExtensionCatalog catalog)
{
    public const string TaskScenarioRunKind = "task-scenario.run";

    public Task<IReadOnlyList<YukiExtensionToolInfo>> ListAsync(CancellationToken cancellationToken) =>
        catalog.ListEnabledToolsAsync(cancellationToken);

    /// <summary>Creates only host delegates. The extension source is never evaluated or loaded as a .NET assembly.</summary>
    public IReadOnlyList<McpServerTool> CreateMcpTools()
    {
        var declarations = catalog.ListEnabledToolsAsync(CancellationToken.None).GetAwaiter().GetResult();
        return declarations.Select(CreateMcpTool).ToArray();
    }

    public static bool IsSupportedKind(string? kind) => string.Equals(kind, TaskScenarioRunKind, StringComparison.Ordinal);

    public static string CreateName(string extensionId, string toolId) =>
        $"ext__{extensionId}__{toolId}";

    private static McpServerTool CreateMcpTool(YukiExtensionToolInfo declaration)
    {
        if (!string.Equals(declaration.Kind, TaskScenarioRunKind, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(declaration.ScenarioId))
            throw new InvalidOperationException($"Unsupported extension tool '{declaration.Name}'.");
        var scenarioId = declaration.ScenarioId;
        return McpServerTool.Create(
            async (RequestContext<CallToolRequestParams> context, string task, string? input, DelegationSnippet[]? snippets, CancellationToken cancellationToken) =>
                await (context.Services ?? throw new InvalidOperationException("MCP request services are unavailable.")).GetRequiredService<TaskScenarioRunner>().RunAsync(
                    new TaskScenarioRunRequest(scenarioId, task, input, snippets), cancellationToken),
            new McpServerToolCreateOptions
            {
                Name = declaration.Name,
                Title = declaration.Title,
                Description = declaration.Description,
                ReadOnly = true
            });
    }
}

namespace SmallYuki.Mcp;

/// <summary>Production adapter composing the existing policy, pinned read transport, final-answer assembly and protected site preview.</summary>
public sealed class McpWorkflowService(ApprovedMcpClientManager manager, MiniAssistantReadGrantStore grants,
    ILocalModelCompleter model, TaskOrchestrationService orchestration, SimpleAppBuilder sites, LocalPolicyStore policy, YukiOptions options)
{
    /// <summary>Runs an explicit MCP task; this does not install servers or create read grants.</summary>
    /// <param name="request">Caller-owned workflow and target scope.</param>
    /// <param name="token">Caller cancellation for the whole workflow.</param>
    /// <returns>A visible artifact with host receipts and sources.</returns>
    public async Task<McpWorkflowResult> RunAsync(McpWorkflowRequest request, CancellationToken token,
        Func<SimpleAppProposalRequest, IReadOnlyList<GeneratedStaticAppFile>, SimpleAppProposal>? projectPreview = null)
    {
        await policy.EnsureEnabledAsync(YukiCapability.McpClient, token);
        await policy.EnsureEnabledAsync(YukiCapability.Summarize, token);
        if (request.ServerId.Length == 0 && request.Kind is "atlas" or "api" or "atlas-project" or "atlas-callers")
        {
            var configuration = await manager.GetConfigurationAsync(token);
            var requiredTools = request.Kind switch
            {
                "atlas-project" => new[] { "list_projects", "search_nodes" },
                "atlas-callers" => new[] { "list_projects", "search_nodes", "describe_node" },
                _ when request.ProjectId is null => new[] { "list_projects", "search_nodes", "describe_node" },
                _ => new[] { "search_nodes", "describe_node" }
            };
            var matches = (configuration.Servers ?? []).Where(server => requiredTools.All(server.SafeAllowedTools.Contains)).Take(2).ToArray();
            if (matches.Length != 1)
                return new("needs_context", "Для поиска кода укажите одно подходящее подключение в настройках MCP.", [], [],
                    matches.Length == 0 ? "mcp_code_search_not_configured" : "mcp_code_search_ambiguous");
            request = request with { ServerId = matches[0].Id };
        }
        var limit = Math.Clamp((options.ContextWindowTokens - options.FinalResponseTokens - 1_024) / 2, 1_000, 6_000);
        var runner = new McpWorkflowRunner(model, orchestration.AnswerSuppliedEvidenceAsync, projectPreview ?? sites.ProposeGenerated, limit);
        await using var session = new McpWorkflowReadSession(manager, grants, request.ServerId);
        return await runner.RunAsync(request, session, token);
    }
}

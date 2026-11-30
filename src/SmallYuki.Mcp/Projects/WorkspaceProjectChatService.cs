namespace SmallYuki.Mcp;

/// <summary>Runs an existing UI chat in its immutable registered project scope, using shared model admission and bounded same-chat history.</summary>
public sealed class WorkspaceProjectChatService(WorkspaceProjectCatalog projects, WorkspaceProjectContextBuilder contextBuilder,
    WorkspaceProjectAppPlans appPlans, YukiOptions options, LocalPolicyStore policy, ChatSessionStore chats,
    InteractionHistoryStore history, GlobalBehaviorRulesStore rules, LlamaServerClient llama,
    ApprovedMcpClientManager mcp, McpWorkflowService workflows, McpWorkflowRouting routing, TaskScenarioChatService scenarios)
{
    /// <summary>Derives scope from saved chat ownership; callers cannot retarget a chat through message text or a model argument.</summary>
    public async Task<WorkspaceProjectTurn> RunAsync(string chatId, string message, CancellationToken token,
        bool persistHistory = true, Action<OrchestrationProgress>? progress = null)
    {
        await policy.EnsureEnabledAsync(YukiCapability.Summarize, token);
        var chat = await chats.FindAsync(chatId, token) ?? throw new KeyNotFoundException("Чат не найден.");
        if (chat.ProjectId is null) throw new InvalidOperationException("Чат не принадлежит рабочему проекту.");
        var project = await projects.OpenAsync(chat.ProjectId, token);
        var projectRouting = routing with { AtlasProject = project.AtlasProjectId, TasksSpace = project.TasksSpaceId };
        var builder = new ChatConversationContextBuilder(history, options, rules);
        var estimator = new ChatContextBudgetEstimator(options, history, rules, builder);
        if (McpWorkflowSelector.Select(message, projectRouting, chat.McpScope) is { } request)
        {
            var workflow = request.Kind == "tasks" && request.SpaceId is null
                ? new McpWorkflowResult("needs_context", "Укажите пространство ag-tasks в настройках проекта или команде /tasks.", [], [], "tasks_space_required")
                : await workflows.RunAsync(request, token, (input, files) => appPlans.Propose(project, input, files));
            var output = new OrchestrationResult(Guid.NewGuid().ToString("N"), false, [], [], workflow.Answer,
                workflow.Status == "partial", workflow.Error,
                CompletionStatus: workflow.Status == "partial" ? CompletionStatus.Partial : CompletionStatus.Complete);
            var budget = await estimator.EstimateAsync(chatId, message, token, historyWillBeSent: false);
            if (persistHistory && (await policy.GetAsync(token)).HistoryEnabled)
                await history.AppendAsync("chat", message, workflow.Answer, token, workflow.Status == "partial", chatId);
            await chats.TouchAsync(chatId, message, token, workflow.Scope, workflow.Scope is not null || request.Kind is "atlas-project" or "atlas-callers");
            return new(output, new(project.Id, project.Name, project.RootPath, [], 0, false), budget, workflow);
        }

        var context = await contextBuilder.BuildAsync(project.Id, message, token);
        var conversation = await builder.BuildAsync(chatId, message, token, context.Data);
        var scoped = options with { WorkspaceRoot = project.RootPath, ProjectId = project.Id };
        var reader = new LocalFileReader(scoped, policy);
        var orchestration = new TaskOrchestrationService(llama, new WorkspaceScout(scoped, reader, policy), policy, history,
            new LocalYukiConfigurationReader(scoped, policy, mcp, rules), runtimeOptions: scoped,
            projectContext: new(context, conversation));
        var selection = TaskScenarioSelector.Select(message);
        if (!persistHistory && selection.UsesScenario) throw new InvalidOperationException("Сценарий нельзя направить в обычный фоновый исполнитель.");
        var result = selection.UsesScenario
            ? await scenarios.RunAsync(selection, token, "chat", chatId,
                snippets: [new("working-project-context", null, null, context.Data)], conversationContext: conversation)
            : await orchestration.RunAsync(message, token, persistHistory ? "chat" : "internal-chat", chatId, progress: progress);
        var estimate = await estimator.EstimateAsync(chatId, message, token, selectedConversation: conversation, additionalContext: context.Data);
        await chats.TouchAsync(chatId, message, token);
        return new(result, new(project.Id, project.Name, project.RootPath, context.Files, context.Data.Length, context.IsTruncated), estimate);
    }
}

/// <summary>Project execution artifact retains the normal completion result, context receipt and optional MCP/site proposal.</summary>
public sealed record WorkspaceProjectTurn(OrchestrationResult Result, WorkspaceProjectContextSummary Project,
    ChatContextBudget Budget, McpWorkflowResult? McpWorkflow = null);

using SmallYuki.Control.Features.WorkspaceProjects;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

/// <summary>Maps normal-chat message submission and delegates the route workflow to a focused handler.</summary>
internal static class ChatMessageEndpointMapping
{
    internal static void MapChatMessageEndpoint(this WebApplication app) =>
        app.MapPost("/api/chat", ChatMessageHandler.HandleAsync);
}

/// <summary>Coordinates normal and project-owned chat requests while preserving saved scope, same-chat ordering and asynchronous runs.</summary>
internal static class ChatMessageHandler
{
    /// <summary>Resolves saved chat ownership before routing; project messages require a matching local browser origin and cannot retarget a chat.</summary>
    internal static async Task<IResult> HandleAsync(
        ChatRequest request,
        HttpContext httpContext,
        WorkspaceProjectCatalog workspaceProjects,
        WorkspaceProjectChatService projectChats,
        LocalPolicyStore policyStore,
        ChatSessionStore chats,
        ChatContextBudgetEstimator estimator,
        ChatConversationContextBuilder conversationContextBuilder,
        ChatRequestSequencer requestSequencer,
        TaskOrchestrationService orchestration,
        TaskRunRegistry taskRuns,
        StructuredCoverageTaskRunExecutor structuredRuns,
        NormalOrchestrationTaskRunExecutor normalRuns,
        TaskScenarioChatService scenarios,
        WellbeingConversationService wellbeing,
        SelfLearningSkillService selfLearningSkills,
        InteractionHistoryStore history,
        McpWorkflowService mcpWorkflows,
        McpWorkflowRouting mcpRouting,
        CancellationToken cancellationToken)
    {
        var policy = await policyStore.GetAsync(cancellationToken);
        if (!policy.SummarizeEnabled)
        {
            return Results.Problem("Диалог с моделью выключен политикой доступа.", statusCode: StatusCodes.Status403Forbidden);
        }

        try
        {
            var message = TextLimits.Require(request.Message, nameof(request.Message), 4_000);
            if (request.IconVariantCount is not null &&
                IconIntentGate.TrySelect(message, out var explicitIconIntent) &&
                request.IconVariantCount != explicitIconIntent.VariantCount)
            {
                throw new ArgumentException("IconVariantCount must match explicit /icon or /icon2 command.", nameof(request));
            }

            var existingChat = string.IsNullOrWhiteSpace(request.ChatId) ? null : await chats.FindAsync(request.ChatId, cancellationToken);
            if (!string.IsNullOrWhiteSpace(request.ChatId) && existingChat is null) return Results.NotFound();
            if (request.ProjectId is not null && existingChat is not null && existingChat.ProjectId != request.ProjectId)
                return Results.Problem("Чат принадлежит другому проекту. Откройте или создайте чат выбранного проекта.", statusCode: 409);
            if (request.ProjectId is not null || existingChat?.ProjectId is not null)
            {
                if (!LocalProjectOrigin.Allows(httpContext)) return Results.StatusCode(403);
                var projectId = existingChat?.ProjectId ?? request.ProjectId!;
                await workspaceProjects.OpenAsync(projectId, cancellationToken);
                var projectChat = existingChat ?? await chats.CreateAsync(null, cancellationToken, projectId);
                if (!TaskScenarioSelector.Select(message).UsesScenario && McpWorkflowSelector.Select(message, mcpRouting) is null &&
                    orchestration.RequiresStagedProgress(message))
                    return await StartNormalRunAsync(projectChat.Id, message, requestSequencer, taskRuns, normalRuns, cancellationToken);
                await using var lease = await requestSequencer.EnterAsync(projectChat.Id, cancellationToken);
                var turn = await projectChats.RunAsync(projectChat.Id, message, cancellationToken);
                var projectResult = turn.Result;
                return Results.Ok(new ChatResponse(projectResult.FinalAnswer, projectResult.Subchats, projectResult.IsTruncated, projectResult.FinishReason,
                    ChatId: projectChat.Id, Context: turn.Budget, Completion: CompletionMetadata.From(projectResult),
                    McpWorkflow: turn.McpWorkflow, WorkspaceProject: turn.Project));
            }

            var chat = string.IsNullOrWhiteSpace(request.ChatId)
                ? await chats.CreateAsync(null, cancellationToken)
                : await chats.FindAsync(request.ChatId, cancellationToken);
            if (chat is null)
            {
                return Results.NotFound();
            }

            IAsyncDisposable? chatLease = await requestSequencer.EnterAsync(chat.Id, cancellationToken);
            try
            {
                // A queued deletion may have won admission after the initial route lookup.
                chat = await chats.FindAsync(chat.Id, cancellationToken);
                if (chat is null) return Results.NotFound();
                if (McpWorkflowSelector.Select(message, mcpRouting, chat.McpScope) is { } mcpRequest)
                {
                    var response = await mcpWorkflows.RunAsync(mcpRequest, cancellationToken);
                    if (policy.IsEnabled(YukiCapability.HistoryWrite))
                        await history.AppendAsync("chat", message, response.Answer, cancellationToken,
                            response.Status == "partial", chat.Id);
                    var replaceScope = response.Scope is not null || mcpRequest.Kind is "atlas-project" or "atlas-callers";
                    await chats.TouchAsync(chat.Id, message, cancellationToken, response.Scope, replaceScope);
                    return Results.Ok(new ChatResponse(response.Answer, [], response.Status == "partial", response.Error,
                        ChatId: chat.Id, McpWorkflow: response));
                }
                // Select context only after earlier same-chat replies have been durably appended.
                var conversationContext = await conversationContextBuilder.BuildAsync(chat.Id, message, cancellationToken);
                if (await selfLearningSkills.TryHandleAsync(message, request.IconProfileId, request.IconStrictSilhouette,
                    cancellationToken, conversationContext) is { } skillResult)
                {
                    return await CreateSkillChatResponseAsync(chat, message, skillResult, policy, chats, history,
                        estimator, conversationContext, cancellationToken);
                }
                var selection = TaskScenarioSelector.Select(message);
                if (selection.Source is TaskScenarioSelectionSource.Orchestration or TaskScenarioSelectionSource.Automatic &&
                    StructuredCoverageAdapter.TryCreate(message) is { } structuredPlan)
                {
                    var admission = await StartStructuredRunAsync(
                        chat.Id, message, structuredPlan, requestSequencer, taskRuns, structuredRuns, cancellationToken, chatLease);
                    chatLease = null; // The worker now owns this lane through history persistence.
                    return admission;
                }

                var wellbeingMode = !selection.UsesScenario && WellbeingConversationSelector.TrySelect(message, out var selectedMode)
                    ? selectedMode
                    : (WellbeingMode?)null;
                if (!selection.UsesScenario && wellbeingMode is null && orchestration.RequiresStagedProgress(message))
                {
                    var admission = await StartNormalRunAsync(chat.Id, message, requestSequencer, taskRuns, normalRuns, cancellationToken, chatLease);
                    chatLease = null;
                    return admission;
                }

                var result = selection.UsesScenario
                    ? await scenarios.RunAsync(selection, cancellationToken, "chat", chat.Id, conversationContext: conversationContext)
                    : wellbeingMode is { } mode
                        ? await RunWellbeingChatAsync(wellbeing, history, policy, mode, message, chat.Id, conversationContext, cancellationToken)
                        : await orchestration.RunAsync(message, cancellationToken, historyOperation: "chat", historyChatId: chat.Id, conversationContext: conversationContext);

                return await CreateChatResponseAsync(
                    result, selection, chat, message, chats, estimator, conversationContext, cancellationToken);
            }
            finally
            {
                if (chatLease is not null) await chatLease.DisposeAsync();
            }

        }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (ArgumentException exception)
        {
            return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("McpClient", StringComparison.Ordinal))
        {
            return Results.Problem("Исходящий MCP-клиент выключен локальной политикой.", statusCode: StatusCodes.Status403Forbidden);
        }
        catch (InvalidOperationException exception)
        {
            return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Transfers an admitted or newly acquired chat lane to the worker; failed admissions release it.</summary>
    private static async Task<IResult> StartStructuredRunAsync(
        string chatId,
        string message,
        StructuredCoveragePlan structuredPlan,
        ChatRequestSequencer requestSequencer,
        TaskRunRegistry taskRuns,
        StructuredCoverageTaskRunExecutor structuredRuns,
        CancellationToken cancellationToken,
        IAsyncDisposable? admittedLease = null)
    {
        // The lease deliberately outlives this HTTP request and transfers to the worker. A newer same-chat request
        // queues behind the admitted run and therefore sees its persisted exchange.
        var structuredLease = admittedLease ?? await requestSequencer.EnterAsync(chatId, cancellationToken);
        if (!structuredRuns.TryReserve())
        {
            await structuredLease.DisposeAsync();
            return QueueBusy();
        }

        var pendingPlan = ToPlan(structuredPlan, "pending");
        var coverage = new TaskRunCoverage(structuredPlan.Units.Count, 0, structuredPlan.Units.Count, true);
        if (!taskRuns.TryStart(pendingPlan, coverage, out var started))
        {
            structuredRuns.ReleaseReservation();
            await structuredLease.DisposeAsync();
            return QueueBusy();
        }

        var admission = started with { ChatId = chatId };
        if (structuredRuns.TryEnqueue(admission.Run.Id, chatId, message, structuredPlan, structuredLease))
        {
            return Results.Accepted($"/api/task-runs/{admission.Run.Id}", admission);
        }

        taskRuns.Fail(admission.Run.Id, ToPlan(structuredPlan, "omitted"), coverage);
        await structuredLease.DisposeAsync();
        return QueueBusy();
    }

    /// <summary>Enqueues normal work under the existing chat lane when supplied; ownership lasts through history persistence.</summary>
    private static async Task<IResult> StartNormalRunAsync(
        string chatId,
        string message,
        ChatRequestSequencer requestSequencer,
        TaskRunRegistry taskRuns,
        NormalOrchestrationTaskRunExecutor normalRuns,
        CancellationToken cancellationToken,
        IAsyncDisposable? admittedLease = null)
    {
        var lease = admittedLease ?? await requestSequencer.EnterAsync(chatId, cancellationToken);
        if (!normalRuns.TryReserve())
        {
            await lease.DisposeAsync();
            return QueueBusy();
        }

        var plan = NormalOrchestrationTaskRunExecutor.PendingPlan();
        var coverage = new TaskRunCoverage(plan.Count, 0, plan.Count, true);
        if (!taskRuns.TryStart(plan, coverage, out var started))
        {
            normalRuns.ReleaseReservation();
            await lease.DisposeAsync();
            return QueueBusy();
        }

        var admission = started with { ChatId = chatId };
        if (normalRuns.TryEnqueue(admission.Run.Id, chatId, message, lease))
        {
            return Results.Accepted($"/api/task-runs/{admission.Run.Id}", admission);
        }

        taskRuns.Fail(admission.Run.Id, NormalOrchestrationTaskRunExecutor.PendingPlan(), coverage);
        await lease.DisposeAsync();
        return QueueBusy();
    }

    private static IReadOnlyList<WorkPlanUnit> ToPlan(StructuredCoveragePlan plan, string status) =>
        plan.Units.Select(unit => new WorkPlanUnit(unit.Id, unit.Label, status)).ToArray();

    /// <summary>
    /// A clear wellbeing keyword is an express request for this local chat response only. No artifact is created;
    /// normal history remains governed by the existing HistoryWrite policy.
    /// </summary>
    private static async Task<OrchestrationResult> RunWellbeingChatAsync(
        WellbeingConversationService wellbeing,
        InteractionHistoryStore history,
        LocalPolicy policy,
        WellbeingMode mode,
        string message,
        string chatId,
        ChatConversationContext conversationContext,
        CancellationToken cancellationToken)
    {
        var result = await wellbeing.DiscussAsync(
            new WellbeingConversationRequest(mode, message, Consent: true),
            cancellationToken,
            conversationContext);
        if (policy.IsEnabled(YukiCapability.HistoryWrite))
        {
            await history.AppendAsync("chat", message, result.Response, cancellationToken, chatId: chatId);
        }

        return new OrchestrationResult(
            Guid.NewGuid().ToString("N"),
            false,
            [],
            [],
            result.Response);
    }

    private static IResult QueueBusy() => Results.Problem(
        "Локальная очередь обработки занята. Повторите запрос позже.",
        statusCode: StatusCodes.Status429TooManyRequests);

    /// <summary>Persists a skill turn under the caller's held chat lane and reports its pre-execution context selection.</summary>
    private static async Task<IResult> CreateSkillChatResponseAsync(
        LocalChatSession chat,
        string message,
        SelfLearningSkillExecution skillResult,
        LocalPolicy policy,
        ChatSessionStore chats,
        InteractionHistoryStore history,
        ChatContextBudgetEstimator estimator,
        ChatConversationContext conversationContext,
        CancellationToken cancellationToken)
    {
        var completion = skillResult.Completion;
        var incomplete = completion is not null && completion.Status != CompletionStatus.Complete;
        var truncation = incomplete ? ResponseTruncation.ForGenerationLimit(completion!.FinishReason,
            completion.ContinuationLimitReached, completion.NoProgressDetected) : null;
        // A disconnected client can still recover already-generated text from the durable chat journal.
        using var persistenceDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var persistenceToken = persistenceDeadline.Token;
        if (policy.IsEnabled(YukiCapability.HistoryWrite))
        {
            await history.AppendAsync("chat", message, skillResult.Message, persistenceToken, incomplete, chatId: chat.Id, outputTruncation: truncation,
                process: CreateIconHistoryProcess(skillResult.Icons), icons: skillResult.Icons);
        }

        var updatedChat = await chats.TouchAsync(chat.Id, message, persistenceToken) ?? chat;
        var context = await estimator.EstimateAsync(updatedChat.Id, message, cancellationToken, selectedConversation: conversationContext);
        return Results.Ok(new ChatResponse(
            skillResult.Message,
            [],
            incomplete,
            completion?.FinishReason,
            Icons: skillResult.Icons,
            Mermaid: skillResult.Mermaid,
            ChatId: updatedChat.Id,
            Context: context,
            Truncation: truncation,
            Completion: completion is null ? null : CompletionMetadata.From(completion),
            SelfLearningSkillId: skillResult.SkillId,
            WasNewlyLearnedSkill: skillResult.WasNewlyLearned));
    }

    private static async Task<IResult> CreateChatResponseAsync(
        OrchestrationResult result,
        TaskScenarioSelection selection,
        LocalChatSession chat,
        string message,
        ChatSessionStore chats,
        ChatContextBudgetEstimator estimator,
        ChatConversationContext conversationContext,
        CancellationToken cancellationToken)
    {
        var updatedChat = await chats.TouchAsync(chat.Id, message, cancellationToken) ?? chat;
        var context = await estimator.EstimateAsync(
            updatedChat.Id,
            message,
            cancellationToken,
            historyWillBeSent: selection.Source == TaskScenarioSelectionSource.Orchestration || selection.UsesScenario,
            selectedConversation: conversationContext);
        return Results.Ok(new ChatResponse(
            result.FinalAnswer,
            result.Subchats,
            result.IsTruncated,
            result.FinishReason,
            result.Decomposition,
            updatedChat.Id,
            context,
            result.IsTruncated ? ResponseTruncation.ForGenerationLimit(result.FinishReason, result.ContinuationLimitReached, result.NoProgressDetected) : null,
            result.Attachments,
            selection,
            CompletionMetadata.From(result)));
    }

    /// <summary>Stores icon work as host-owned lifecycle facts only; composition-plan/model text is never replayed.</summary>
    private static InteractionProcessHistory? CreateIconHistoryProcess(IconGeneration? icons)
    {
        if (icons?.Variants is not { Count: >= 2 and <= 3 }) return null;
        var completedAt = DateTimeOffset.UtcNow;
        var stages = new[]
        {
            new InteractionProcessStage("decomposition", "Планирование", "complete"),
            new InteractionProcessStage("response", "SVG-варианты", "complete")
        };
        var subtasks = icons.Variants.Select((variant, index) =>
            new InteractionProcessSubtask($"icon-{index + 1}", $"SVG-вариант {index + 1}", "complete", "response")).ToArray();
        var artifacts = icons.Variants.Select((variant, index) =>
            new InteractionProcessArtifact($"icon-{index + 1}", "svg-variant", $"SVG-вариант {index + 1}", "available", "response"))
            .Prepend(new InteractionProcessArtifact("decomposition", "decomposition", "Декомпозиция", "available", "decomposition"))
            .ToArray();
        return new InteractionProcessHistory("interaction-process/v1", "complete", stages,
            new InteractionProcessCoverage(stages.Length, stages.Length, 0), artifacts, CompletedAt: completedAt, Subtasks: subtasks);
    }
}

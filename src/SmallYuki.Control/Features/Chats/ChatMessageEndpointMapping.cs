using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

/// <summary>Maps normal-chat message submission and delegates the route workflow to a focused handler.</summary>
internal static class ChatMessageEndpointMapping
{
    internal static void MapChatMessageEndpoint(this WebApplication app) =>
        app.MapPost("/api/chat", ChatMessageHandler.HandleAsync);
}

/// <summary>Coordinates one normal-chat request while preserving same-chat ordering and asynchronous coverage runs.</summary>
internal static class ChatMessageHandler
{
    internal static async Task<IResult> HandleAsync(
        ChatRequest request,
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
            var chat = string.IsNullOrWhiteSpace(request.ChatId)
                ? await chats.CreateAsync(null, cancellationToken)
                : await chats.FindAsync(request.ChatId, cancellationToken);
            if (chat is null)
            {
                return Results.NotFound();
            }

            var selection = TaskScenarioSelector.Select(message);
            if (selection.Source is TaskScenarioSelectionSource.Orchestration or TaskScenarioSelectionSource.Automatic &&
                StructuredCoverageAdapter.TryCreate(message) is { } structuredPlan)
            {
                return await StartStructuredRunAsync(
                    chat.Id, message, structuredPlan, requestSequencer, taskRuns, structuredRuns, cancellationToken);
            }

            if (!selection.UsesScenario && orchestration.RequiresStagedProgress(message))
            {
                return await StartNormalRunAsync(chat.Id, message, requestSequencer, taskRuns, normalRuns, cancellationToken);
            }

            await using var chatLease = await requestSequencer.EnterAsync(chat.Id, cancellationToken);
            var conversationContext = await conversationContextBuilder.BuildAsync(chat.Id, message, cancellationToken);
            var result = selection.UsesScenario
                ? await scenarios.RunAsync(selection, cancellationToken, "chat", chat.Id, conversationContext: conversationContext)
                : await orchestration.RunAsync(message, cancellationToken, historyOperation: "chat", historyChatId: chat.Id, conversationContext: conversationContext);

            return await CreateChatResponseAsync(
                result, selection, chat, message, chats, estimator, conversationContext, cancellationToken);
        }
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

    private static async Task<IResult> StartStructuredRunAsync(
        string chatId,
        string message,
        StructuredCoveragePlan structuredPlan,
        ChatRequestSequencer requestSequencer,
        TaskRunRegistry taskRuns,
        StructuredCoverageTaskRunExecutor structuredRuns,
        CancellationToken cancellationToken)
    {
        // The lease deliberately outlives this HTTP request and transfers to the worker. A newer same-chat request
        // queues behind the admitted run and therefore sees its persisted exchange.
        var structuredLease = await requestSequencer.EnterAsync(chatId, cancellationToken);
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

    private static async Task<IResult> StartNormalRunAsync(
        string chatId,
        string message,
        ChatRequestSequencer requestSequencer,
        TaskRunRegistry taskRuns,
        NormalOrchestrationTaskRunExecutor normalRuns,
        CancellationToken cancellationToken)
    {
        var lease = await requestSequencer.EnterAsync(chatId, cancellationToken);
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

    private static IResult QueueBusy() => Results.Problem(
        "Локальная очередь обработки занята. Повторите запрос позже.",
        statusCode: StatusCodes.Status429TooManyRequests);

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
}

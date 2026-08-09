using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

/// <summary>Maps persisted local chat sessions, model requests, and policy-aware attachment reads.</summary>
public static class ChatEndpointMapping
{
    /// <summary>Adds chat routes while keeping project chats, MCP calls, and memory storage outside the normal chat index.</summary>
    public static WebApplication MapChatEndpoints(this WebApplication app)
    {
        app.MapGet("/api/history", async (InteractionHistoryStore store, CancellationToken cancellationToken) =>
            await store.ReadRecentAsync(100, cancellationToken));

        // Normal UI chats have a small local metadata index. Project chats, MCP/ACP operations, and LanceDB never pass
        // through these routes, so deleting one chat cannot delete unrelated user data.
        app.MapGet("/api/chats", async (ChatSessionStore chats, InteractionHistoryStore history, CancellationToken cancellationToken) =>
        {
            var sessions = (await chats.ListAsync(cancellationToken)).ToList();
            if ((await history.ReadChatAsync(ChatSessionStore.LegacyChatId, 1, cancellationToken)).Count > 0)
            {
                sessions.Add((await chats.FindAsync(ChatSessionStore.LegacyChatId, cancellationToken))!);
            }

            return Results.Ok(sessions.OrderByDescending(session => session.UpdatedAt));
        });

        app.MapPost("/api/chats", async (CreateChatRequest request, ChatSessionStore chats, CancellationToken cancellationToken) =>
        {
            var chat = await chats.CreateAsync(request.Title, cancellationToken);
            return Results.Created($"/api/chats/{chat.Id}", chat);
        });

        app.MapGet("/api/chats/{chatId}", async (string chatId, ChatSessionStore chats, InteractionHistoryStore history, CancellationToken cancellationToken) =>
        {
            try
            {
                var chat = await chats.FindAsync(chatId, cancellationToken);
                return chat is null
                    ? Results.NotFound()
                    : Results.Ok(new ChatSessionDetails(chat, await history.ReadChatAsync(chat.Id, 100, cancellationToken)));
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
        });

        app.MapGet("/api/chats/{chatId}/context", async (string chatId, string? message, ChatSessionStore chats, ChatContextBudgetEstimator estimator, CancellationToken cancellationToken) =>
        {
            try
            {
                if (message?.Length > 4_000)
                {
                    return Results.Problem("Message must be at most 4000 characters.", statusCode: StatusCodes.Status400BadRequest);
                }

                var chat = await chats.FindAsync(chatId, cancellationToken);
                return chat is null
                    ? Results.NotFound()
                    : Results.Ok(await estimator.EstimateAsync(chat.Id, message, cancellationToken));
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
        });

        app.MapDelete("/api/chats/{chatId}", async (string chatId, ChatSessionStore chats, InteractionHistoryStore history, WorkspaceAttachmentService attachments, CancellationToken cancellationToken) =>
        {
            try
            {
                if (await chats.FindAsync(chatId, cancellationToken) is null)
                {
                    return Results.NotFound();
                }

                await history.DeleteChatAsync(chatId, cancellationToken);
                await attachments.RevokeChatAsync(chatId, cancellationToken);
                await chats.DeleteAsync(chatId, cancellationToken);
                return Results.NoContent();
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
        });

        // Attachment URLs contain opaque signed tokens only. Every request reuses the FileRead policy-aware reader.
        app.MapGet("/api/chat-attachments/{token}/preview", async (string token, WorkspaceAttachmentService attachments, CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await attachments.ReadPreviewAsync(token, cancellationToken));
            }
            catch (FileNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InvalidOperationException exception) when (exception.Message.Contains("FileRead", StringComparison.Ordinal))
            {
                return Results.Problem("Чтение файлов выключено локальной политикой.", statusCode: StatusCodes.Status403Forbidden);
            }
            catch (InvalidOperationException)
            {
                return Results.NotFound();
            }
            catch (ArgumentException)
            {
                return Results.NotFound();
            }
        });

        app.MapGet("/api/chat-attachments/{token}/download", async (string token, HttpContext context, WorkspaceAttachmentService attachments, CancellationToken cancellationToken) =>
        {
            try
            {
                var (attachment, content) = await attachments.ReadDownloadAsync(token, cancellationToken);
                context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
                return Results.File(System.Text.Encoding.UTF8.GetBytes(content.Content), ChatAttachmentContentTypes.For(attachment.Kind), attachment.Name);
            }
            catch (FileNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InvalidOperationException exception) when (exception.Message.Contains("FileRead", StringComparison.Ordinal))
            {
                return Results.Problem("Чтение файлов выключено локальной политикой.", statusCode: StatusCodes.Status403Forbidden);
            }
            catch (InvalidOperationException)
            {
                return Results.NotFound();
            }
            catch (ArgumentException)
            {
                return Results.NotFound();
            }
        });

        app.MapPost("/api/chat", async (ChatRequest request, LocalPolicyStore policyStore, ChatSessionStore chats, ChatContextBudgetEstimator estimator, TaskOrchestrationService orchestration, BcsSearchService bcs, CancellationToken cancellationToken) =>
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

                OrchestrationResult result;
                if (BcsChatQueryParser.IsExplicitInvocation(message))
                {
                    var query = BcsChatQueryParser.ExtractSearchQuery(message);
                    if (string.IsNullOrWhiteSpace(query))
                    {
                        return Results.Problem("После явного запроса BCS укажите, что нужно найти.", statusCode: StatusCodes.Status400BadRequest);
                    }

                    var bcsResult = await bcs.SearchAsync(new BcsSearchRequest(query, Approved: true), cancellationToken);
                    if (bcsResult.IsError)
                    {
                        return Results.Problem("BCS вернул ошибку поиска. Подробности доступны на странице «Подключение».", statusCode: StatusCodes.Status502BadGateway);
                    }

                    result = await orchestration.RunWithBcsEvidenceAsync(
                        message,
                        BcsSearchService.ToGroundedEvidence(bcsResult, query),
                        cancellationToken,
                        historyOperation: "chat",
                        historyChatId: chat.Id);
                }
                else
                {
                    result = await orchestration.RunAsync(message, cancellationToken, historyOperation: "chat", historyChatId: chat.Id);
                }

                var updatedChat = await chats.TouchAsync(chat.Id, message, cancellationToken) ?? chat;
                var context = await estimator.EstimateAsync(updatedChat.Id, message, cancellationToken);
                return Results.Ok(new ChatResponse(
                    result.FinalAnswer,
                    result.Subchats,
                    result.IsTruncated,
                    result.FinishReason,
                    result.Decomposition,
                    updatedChat.Id,
                    context,
                    result.IsTruncated ? ResponseTruncation.ForGenerationLimit(result.FinishReason) : null,
                    result.Attachments));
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
        });

        return app;
    }
}

internal sealed record ChatRequest(string? Message, string? ChatId = null);
internal sealed record CreateChatRequest(string? Title);
internal sealed record ChatSessionDetails(LocalChatSession Chat, IReadOnlyList<InteractionHistoryEntry> Entries);

/// <summary>UI chat payload. Truncation metadata is explicit so incomplete local generations are never presented as complete.</summary>
internal sealed record ChatResponse(
    string Message,
    IReadOnlyList<OrchestrationPhase> Subchats,
    bool IsTruncated,
    string? FinishReason,
    TaskDecomposition? Decomposition = null,
    string? ChatId = null,
    ChatContextBudget? Context = null,
    ResponseTruncation? Truncation = null,
    IReadOnlyList<ChatAttachment>? Attachments = null);

internal static class ChatAttachmentContentTypes
{
    /// <summary>Returns a conservative text content type; downloads are always sent with attachment disposition.</summary>
    public static string For(string kind) => kind.ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".md" or ".markdown" => "text/markdown; charset=utf-8",
        ".js" or ".mjs" or ".cjs" => "text/javascript; charset=utf-8",
        _ => "text/plain; charset=utf-8"
    };
}

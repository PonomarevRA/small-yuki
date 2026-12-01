using SmallYuki.Control.Features.WorkspaceProjects;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

/// <summary>Maps normal-chat session metadata and context estimates.</summary>
internal static class ChatSessionEndpointMapping
{
    internal static void MapChatSessionEndpoints(this WebApplication app)
    {
        app.MapPut("/api/chats/{chatId}/context-mode", async (string chatId, ChatContextModeRequest request,
            ChatSessionStore chats, CancellationToken token) =>
        {
            try
            {
                var chat = await chats.SetContextModeAsync(chatId, request.Mode, token);
                return chat is null ? Results.NotFound() : Results.Ok(chat);
            }
            catch (ArgumentException error) { return Results.Problem(error.Message, statusCode: 400); }
        });
        app.MapGet("/api/history", async (InteractionHistoryStore store, CancellationToken cancellationToken) =>
            await store.ReadRecentAsync(100, cancellationToken));

        // Working-project chats use the same per-chat transcript boundary. Legacy static-app discussions,
        // MCP/ACP operation records and source folders are not deleted by these routes.
        app.MapGet("/api/chats", async (string? projectId, ChatSessionStore chats, InteractionHistoryStore history, CancellationToken cancellationToken) =>
        {
            if (projectId is not null && !Guid.TryParseExact(projectId, "N", out _)) return Results.BadRequest(new { error = "invalid_project_id" });
            var sessions = (await chats.ListAsync(cancellationToken)).Where(chat => chat.ProjectId == projectId).ToList();
            if (projectId is null && !sessions.Any(s => s.Id == ChatSessionStore.LegacyChatId) &&
                (await history.ReadChatAsync(ChatSessionStore.LegacyChatId, 1, cancellationToken)).Count > 0)
            {
                sessions.Add((await chats.FindAsync(ChatSessionStore.LegacyChatId, cancellationToken))!);
            }

            return Results.Ok(sessions.OrderByDescending(session => session.UpdatedAt));
        });

        app.MapPost("/api/chats", async (HttpContext context, CreateChatRequest request, ChatSessionStore chats, WorkspaceProjectCatalog projects, CancellationToken cancellationToken) =>
        {
            try
            {
                if (request.ProjectId is not null)
                {
                    if (!LocalProjectOrigin.Allows(context)) return Results.StatusCode(403);
                    await projects.OpenAsync(request.ProjectId, cancellationToken);
                }
                var chat = await chats.CreateAsync(request.Title, cancellationToken, request.ProjectId);
                return Results.Created($"/api/chats/{chat.Id}", chat);
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            { return Results.Problem(error.Message, statusCode: 400); }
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

        app.MapGet("/api/chats/{chatId}/context", async (string chatId, string? message, ChatSessionStore chats, ChatContextBudgetEstimator estimator, WorkspaceProjectCatalog projects, WorkspaceProjectContextBuilder projectContext, CancellationToken cancellationToken) =>
        {
            try
            {
                if (message?.Length > 4_000)
                {
                    return Results.Problem("Message must be at most 4000 characters.", statusCode: StatusCodes.Status400BadRequest);
                }

                var chat = await chats.FindAsync(chatId, cancellationToken);
                if (chat is null) return Results.NotFound();
                // A typing preview validates metadata but never opens source files. Reserve the whole possible envelope.
                if (chat.ProjectId is not null) await projects.OpenAsync(chat.ProjectId, cancellationToken);
                var reserve = chat.ProjectId is null ? 0 : projectContext.MaximumContextCharacters(message ?? "");
                return Results.Ok(await estimator.EstimateAsync(chat.Id, message, cancellationToken, additionalContextCharacterReserve: reserve));
            }
            catch (InvalidOperationException exception)
            { return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
        });

        app.MapDelete("/api/chats/{chatId}", async (string chatId, ChatSessionStore chats, InteractionHistoryStore history, WorkspaceAttachmentService attachments, ChatRequestSequencer sequencer, LaboratoryConversationGraph graph, CancellationToken cancellationToken) =>
        {
            try
            {
                // Join the same-chat lane so a late response cannot recreate a transcript after deletion.
                await using var lease = await sequencer.EnterAsync(chatId, cancellationToken);
                if (await chats.FindAsync(chatId, cancellationToken) is null)
                {
                    return Results.NotFound();
                }

                await history.DeleteChatAsync(chatId, cancellationToken);
                await graph.ForgetAsync(chatId, cancellationToken);
                await attachments.RevokeChatAsync(chatId, cancellationToken);
                await chats.DeleteAsync(chatId, cancellationToken);
                return Results.NoContent();
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
        });
    }
}

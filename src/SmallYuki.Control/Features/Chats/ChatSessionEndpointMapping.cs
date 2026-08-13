using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

/// <summary>Maps normal-chat session metadata and context estimates.</summary>
internal static class ChatSessionEndpointMapping
{
    internal static void MapChatSessionEndpoints(this WebApplication app)
    {
        app.MapGet("/api/history", async (InteractionHistoryStore store, CancellationToken cancellationToken) =>
            await store.ReadRecentAsync(100, cancellationToken));

        // Normal UI chats have a small local metadata index. Project chats, MCP/ACP operations, and LanceDB never
        // pass through these routes, so deleting one chat cannot delete unrelated user data.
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
    }
}

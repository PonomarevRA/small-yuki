using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Chats;

/// <summary>Maps token-protected chat attachment reads.</summary>
internal static class ChatAttachmentEndpointMapping
{
    internal static void MapChatAttachmentEndpoints(this WebApplication app)
    {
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
    }
}

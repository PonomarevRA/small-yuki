namespace SmallYuki.Control.Features.Chats;

/// <summary>Maps the chat feature. Route details live next to the feature they serve.</summary>
public static class ChatEndpointMapping
{
    /// <summary>Adds normal-chat routes without including project chat, extension, or memory routes.</summary>
    public static WebApplication MapChatEndpoints(this WebApplication app)
    {
        app.MapTaskRunEndpoints();
        app.MapChatSessionEndpoints();
        app.MapChatAttachmentEndpoints();
        app.MapChatMessageEndpoint();

        return app;
    }
}

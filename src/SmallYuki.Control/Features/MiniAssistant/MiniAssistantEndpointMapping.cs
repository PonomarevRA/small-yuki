using System.Net;
using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.MiniAssistant;

/// <summary>Stateless fast-chat endpoint; it does not touch normal-chat sessions, history, scenarios or task runs.</summary>
public static class MiniAssistantEndpointMapping
{
    private const int MaximumBodyBytes = 65_536;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 20,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>Adds one explicit browser endpoint. No existing orchestration path is replaced.</summary>
    /// <returns>The same application builder for endpoint composition.</returns>
    public static WebApplication MapMiniAssistantEndpoints(this WebApplication app)
    {
        app.MapPost("/api/mini-assistant", HandleAsync);
        return app;
    }

    /// <summary>Requires loopback and exact browser Origin, bounds the body before deserialization, and propagates disconnect cancellation.</summary>
    /// <param name="context">Current HTTP request; its bounded JSON body contains one stateless MiniAssistantRequest.</param>
    /// <param name="service">Policy/grant-checked one-shot execution boundary.</param>
    /// <param name="cancellationToken">Caller disconnect or cancellation, propagated through the request.</param>
    /// <returns>200 with a host operation receipt, or 403/415/413/400 for origin/content-type/body-size/JSON rejection.</returns>
    public static async Task<IResult> HandleAsync(HttpContext context, MiniAssistantService service, CancellationToken cancellationToken)
    {
        if (!Allowed(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!context.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (context.Request.ContentLength > MaximumBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var bytes = new byte[MaximumBodyBytes + 1];
        var count = 0;
        while (count < bytes.Length)
        {
            var read = await context.Request.Body.ReadAsync(bytes.AsMemory(count), cancellationToken);
            if (read == 0) break;
            count += read;
        }
        if (count > MaximumBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        try
        {
            var request = JsonSerializer.Deserialize<MiniAssistantRequest>(bytes.AsSpan(0, count), JsonOptions);
            if (request is null) return Results.BadRequest(new { error = "invalid_request" });
            return Results.Ok(await service.ExecuteAsync(request, cancellationToken));
        }
        catch (JsonException) { return Results.BadRequest(new { error = "invalid_request" }); }
    }

    /// <summary>Checks whether the current peer, loopback authority and browser Origin identify this same local endpoint.</summary>
    /// <returns>True only for a loopback peer and an origin containing the exact endpoint authority without credentials or URL payload.</returns>
    private static bool Allowed(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is null || !IPAddress.IsLoopback(context.Connection.RemoteIpAddress)) return false;
        var host = context.Request.Host.Host;
        var loopbackHost = host == "localhost" || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
        if (!loopbackHost) return false;
        var origin = context.Request.Headers.Origin.ToString();
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        var sameEndpoint = uri.Scheme == context.Request.Scheme &&
            string.Equals(uri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
        // An Origin is only an authority: a path, credentials, query or fragment must never widen this check.
        var authorityOnly = uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) &&
            string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(uri.UserInfo);
        return sameEndpoint && authorityOnly;
    }
}

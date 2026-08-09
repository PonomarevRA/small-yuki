using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Connections;

/// <summary>Maps explicitly approved local MCP configuration and BCS discovery operations.</summary>
public static class ConnectionEndpointMapping
{
    /// <summary>Adds connection endpoints; only explicit diagnostics and searches may start the configured BCS client.</summary>
    public static WebApplication MapConnectionEndpoints(this WebApplication app)
    {
        // This endpoint reads configuration only. It never starts an MCP child process or lists remote tools.
        app.MapGet("/api/mcp-client/status", async (ApprovedMcpClientManager manager, CancellationToken cancellationToken) =>
            Results.Ok(await manager.GetStatusAsync(cancellationToken)));

        // Configuration is local-only and validation never starts an MCP child process.
        app.MapGet("/api/mcp-client/configuration", async (ApprovedMcpClientManager manager, CancellationToken cancellationToken) =>
            Results.Ok(await manager.GetConfigurationAsync(cancellationToken)));

        app.MapPut("/api/mcp-client/configuration", async (McpClientConfiguration configuration, ApprovedMcpClientManager manager, CancellationToken cancellationToken) =>
        {
            try
            {
                await manager.SaveConfigurationAsync(configuration, cancellationToken);
                return Results.NoContent();
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (InvalidOperationException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
        });

        // Explicit only: this can start the configured BCS child process to list its allowed tools.
        app.MapGet("/api/mcp-client/bcs/diagnostics", async (BcsSearchService bcs, CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await bcs.DiagnoseAsync(cancellationToken));
            }
            catch (Exception)
            {
                return Results.Problem("BCS diagnostics could not complete. Check the configured gateway and local policy.", statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // This fixed read-only route is deliberately separate from chat; only a visible user action can reach it.
        app.MapPost("/api/mcp-client/bcs/search", async (BcsSearchRequest request, BcsSearchService bcs, CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await bcs.SearchAsync(request, cancellationToken));
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (InvalidOperationException exception) when (exception.Message.Contains("approved", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (InvalidOperationException exception) when (exception.Message.Contains("McpClient", StringComparison.Ordinal))
            {
                return Results.Problem("BCS calls are disabled by the local MCP policy.", statusCode: StatusCodes.Status403Forbidden);
            }
            catch (Exception)
            {
                return Results.Problem("BCS search could not complete. Check the configured gateway and allowlist.", statusCode: StatusCodes.Status502BadGateway);
            }
        });

        return app;
    }
}

using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Connections;

/// <summary>Maps explicitly approved local MCP configuration.</summary>
public static class ConnectionEndpointMapping
{
    /// <summary>Adds connection endpoints; configuration endpoints never start a configured child process.</summary>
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

        return app;
    }
}

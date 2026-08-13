using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Extensions;

/// <summary>
/// Exposes the local extension marketplace state. These endpoints never download,
/// install, execute, or reveal package contents; they only change enablement of
/// packages the host has already validated from its local extension directories.
/// </summary>
public static class ExtensionEndpointMapping
{
    public static WebApplication MapExtensionEndpoints(this WebApplication app)
    {
        app.MapGet("/api/extensions", async (ExtensionCatalog catalog, CancellationToken cancellationToken) =>
            Results.Ok(await catalog.ListAsync(cancellationToken)));

        app.MapPut("/api/extensions/{extensionId}/enabled", async (
            string extensionId,
            ExtensionEnablementRequest request,
            ExtensionCatalog catalog,
            CancellationToken cancellationToken) =>
        {
            if (request.Enabled is null)
            {
                return Results.Problem("The 'enabled' property is required.", statusCode: StatusCodes.Status400BadRequest);
            }

            try
            {
                var extension = (await catalog.ListAsync(cancellationToken))
                    .SingleOrDefault(item => string.Equals(item.Id, extensionId, StringComparison.Ordinal));
                if (extension is null)
                {
                    return Results.Problem($"Extension '{extensionId}' was not found.", statusCode: StatusCodes.Status404NotFound);
                }
                if (!string.Equals(extension.Status, "enabled", StringComparison.Ordinal) &&
                    !string.Equals(extension.Status, "disabled", StringComparison.Ordinal) &&
                    !string.Equals(extension.Status, "restart-required", StringComparison.Ordinal))
                {
                    return Results.Problem("Only an already validated local extension can change enablement.", statusCode: StatusCodes.Status400BadRequest);
                }
                return Results.Ok(await catalog.SetEnabledAsync(extensionId, request.Enabled.Value, cancellationToken));
            }
            catch (KeyNotFoundException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status404NotFound);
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

/// <summary>Explicit local user intent to enable or disable an already installed extension.</summary>
public sealed record ExtensionEnablementRequest(bool? Enabled);

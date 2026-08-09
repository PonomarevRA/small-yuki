using SmallYuki.Control.Features.Projects;
using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Apps;

/// <summary>Maps the reviewed proposal-and-apply workflow for small local static applications.</summary>
public static class SimpleAppEndpointMapping
{
    /// <summary>Adds endpoints that prepare an app before a policy-aware local write is approved.</summary>
    public static WebApplication MapSimpleAppEndpoints(this WebApplication app)
    {
        app.MapPost("/api/simple-app/propose", (SimpleAppHttpProposalRequest request, SimpleAppBuilder builder) =>
        {
            try
            {
                return Results.Ok(builder.Propose(new SimpleAppProposalRequest(request.Task, request.ProjectName, request.AppType ?? request.Template)));
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (InvalidOperationException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
            }
        });

        app.MapPost("/api/simple-app/apply", async (SimpleAppApplyRequest request, SimpleAppBuilder builder, ProjectWorkspaceService projects, YukiOptions runtimeOptions, CancellationToken cancellationToken) =>
        {
            try
            {
                var applied = await builder.ApplyAsync(request, cancellationToken);
                var project = await projects.RegisterAppliedAppAsync(applied, cancellationToken);
                return Results.Ok(new
                {
                    applied.ProposalId,
                    applied.ProjectName,
                    applied.AppType,
                    applied.Manifest,
                    project = new
                    {
                        project.Id,
                        project.Name,
                        project.RelativeRoot,
                        previewUrl = ProjectEndpointMapping.ToPreviewUrl(project, runtimeOptions)
                    }
                });
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (InvalidOperationException exception) when (exception.Message.Contains("approved", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (InvalidOperationException exception) when (exception.Message.Contains("FileWrite", StringComparison.Ordinal))
            {
                return Results.Problem("File creation is disabled by the local policy.", statusCode: StatusCodes.Status403Forbidden);
            }
            catch (InvalidOperationException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
            }
        });

        return app;
    }
}

internal sealed record SimpleAppHttpProposalRequest(string? Task, string? ProjectName, string? AppType, string? Template);

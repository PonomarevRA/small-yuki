using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.WorkspaceProjects;

/// <summary>Maps explicit working-folder metadata actions without changing the existing static-application project API.</summary>
public static class WorkspaceProjectEndpointMapping
{
    /// <summary>Adds catalog, preferences and protected project-owned apply endpoints; no directory is created by attachment.</summary>
    public static WebApplication MapWorkspaceProjectEndpoints(this WebApplication app)
    {
        app.MapGet("/api/workspace-projects", async (WorkspaceProjectCatalog projects, CancellationToken token) =>
            Results.Ok(await projects.ListAsync(token)));
        app.MapPost("/api/workspace-projects", async (HttpContext context, AttachWorkspaceProject request, WorkspaceProjectCatalog projects, CancellationToken token) =>
        {
            if (!LocalProjectOrigin.Allows(context)) return Results.StatusCode(403);
            try
            {
                var project = await projects.AttachAsync(request, token);
                return Results.Created($"/api/workspace-projects/{project.Id}", project);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException)
            { return Results.Problem(error.Message, statusCode: 400); }
        });
        app.MapPut("/api/workspace-projects/{id}", async (HttpContext context, string id, UpdateWorkspaceProject request, WorkspaceProjectCatalog projects, CancellationToken token) =>
        {
            if (!LocalProjectOrigin.Allows(context)) return Results.StatusCode(403);
            try { return Results.Ok(await projects.UpdateAsync(id, request, token)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException error) { return Results.Problem(error.Message, statusCode: 409); }
            catch (ArgumentException error) { return Results.Problem(error.Message, statusCode: 400); }
        });
        app.MapPost("/api/workspace-projects/{id}/app-plans/apply", async (HttpContext context, string id, SimpleAppApplyRequest request, WorkspaceProjectAppPlans plans, CancellationToken token) =>
        {
            if (!LocalProjectOrigin.Allows(context)) return Results.StatusCode(403);
            try { return Results.Ok(await plans.ApplyAsync(id, request, token)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException)
            { return Results.Problem(error.Message, statusCode: 409); }
        });
        return app;
    }
}

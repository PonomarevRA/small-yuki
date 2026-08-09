using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Projects;

/// <summary>Maps local project metadata, model-assisted planning, and project-scoped chat endpoints.</summary>
public static class ProjectEndpointMapping
{
    /// <summary>Adds explicit project endpoints without exposing arbitrary workspace files or automatic writes.</summary>
    public static WebApplication MapProjectEndpoints(this WebApplication app)
    {
        app.MapPost("/api/simple-app/design", async (ModelAppDesignRequest request, ModelAssistedAppDesigner designer, LocalPolicyStore policy, CancellationToken cancellationToken) =>
        {
            try
            {
                await policy.EnsureEnabledAsync(YukiCapability.Summarize, cancellationToken);
                return Results.Ok(await designer.DesignAsync(request, cancellationToken));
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

        app.MapGet("/api/projects", async (ProjectWorkspaceService projects, YukiOptions options, CancellationToken cancellationToken) =>
        {
            var cards = (await projects.ListAsync(cancellationToken)).Select(project => ToView(project, options));
            return Results.Ok(cards);
        });

        app.MapGet("/api/projects/{projectId}", async (string projectId, ProjectWorkspaceService projects, YukiOptions options, CancellationToken cancellationToken) =>
        {
            var project = await projects.FindAsync(projectId, cancellationToken);
            return project is null ? Results.NotFound() : Results.Ok(ToView(project, options));
        });

        app.MapPost("/api/projects/{projectId}/chat", async (
            string projectId,
            ProjectChatRequest request,
            ProjectWorkspaceService projects,
            LocalPolicyStore policyStore,
            TaskOrchestrationService orchestration,
            CancellationToken cancellationToken) =>
        {
            var project = await projects.FindAsync(projectId, cancellationToken);
            if (project is null)
            {
                return Results.NotFound();
            }

            var policy = await policyStore.GetAsync(cancellationToken);
            if (!policy.SummarizeEnabled)
            {
                return Results.Problem("Диалог с моделью выключен политикой доступа.", statusCode: StatusCodes.Status403Forbidden);
            }

            try
            {
                var message = TextLimits.Require(request.Message, nameof(request.Message), 4_000);
                await projects.AppendMessageAsync(projectId, "user", message, false, cancellationToken);
                // The model receives the user's request only. It can advise on a revision but cannot write files.
                var result = await orchestration.RunAsync(message, cancellationToken, historyOperation: "project-chat");
                await projects.AppendMessageAsync(projectId, "assistant", result.FinalAnswer, result.IsTruncated, cancellationToken);
                return Results.Ok(new ProjectChatResponse(projectId, result.FinalAnswer, result.IsTruncated, result.Subchats));
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        });

        return app;
    }

    /// <summary>Creates a user-clicked file URL for the registered static index page only.</summary>
    public static string ToPreviewUrl(LocalProject project, YukiOptions options)
    {
        var index = Path.GetFullPath(Path.Combine(options.WorkspaceRoot, project.RelativeRoot, "index.html"));
        return new Uri(index).AbsoluteUri;
    }

    private static ProjectView ToView(LocalProject project, YukiOptions options) => new(
        project.Id,
        project.Name,
        project.AppType,
        project.Summary,
        project.RelativeRoot,
        project.CreatedAt,
        project.UpdatedAt,
        project.Messages,
        ToPreviewUrl(project, options));

    private sealed record ProjectView(
        string Id,
        string Name,
        string AppType,
        string Summary,
        string RelativeRoot,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        IReadOnlyList<ProjectChatMessage> Messages,
        string PreviewUrl);
}

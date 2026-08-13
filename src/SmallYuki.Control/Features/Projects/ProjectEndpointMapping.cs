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
            TaskScenarioChatService scenarios,
            ModelAssistedAppDesigner designer,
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
                var selection = TaskScenarioSelector.Select(message, request.PrepareFileUpdate);
                if (selection.Source == TaskScenarioSelectionSource.ProjectFileUpdate)
                {
                    var source = await projects.ReadRevisionSourceAsync(project, cancellationToken);
                    var revision = await designer.DesignRevisionAsync(project, message, source, cancellationToken);
                    const string response = "Yuki подготовила предпросмотр обновления трёх файлов. Проверьте список изменений и подтвердите запись отдельно.";
                    await projects.AppendExchangeAsync(projectId, message, response, false, cancellationToken);
                    return Results.Ok(new ProjectChatResponse(projectId, response, false, [], revision.Proposal, revision.Phases, selection));
                }

                // A selected scenario receives an explicit snapshot of the three static-app files, read through
                // the registered revision boundary only after route selection. The scenario service cannot discover
                // project files itself and has no write path. Ordinary project chat still receives task text only.
                var result = selection.UsesScenario
                    ? await scenarios.RunAsync(
                        selection,
                        cancellationToken,
                        "project-chat",
                        snippets: ToScenarioSnippets(await projects.ReadRevisionSourceAsync(project, cancellationToken)))
                    : await orchestration.RunAsync(message, cancellationToken, historyOperation: "project-chat");
                var completion = CompletionMetadata.From(result);
                var truncation = ToTruncation(result);
                await projects.AppendExchangeAsync(projectId, message, result.FinalAnswer, result.IsTruncated, cancellationToken, result.FinishReason, completion, truncation);
                return Results.Ok(new ProjectChatResponse(projectId, result.FinalAnswer, result.IsTruncated, result.Subchats, Scenario: selection, Completion: completion, Truncation: truncation));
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

    private static IReadOnlyList<DelegationSnippet> ToScenarioSnippets(IReadOnlyList<GeneratedStaticAppFile> files) =>
        files.Select(file => new DelegationSnippet(
            file.Path,
            1,
            file.Content.Count(character => character == '\n') + 1,
            file.Content)).ToArray();

    private static ResponseTruncation? ToTruncation(OrchestrationResult result) =>
        result.IsTruncated
            ? ResponseTruncation.ForGenerationLimit(result.FinishReason, result.ContinuationLimitReached, result.NoProgressDetected)
            : null;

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

using SmallYuki.Mcp;

namespace SmallYuki.Control.Features.Settings;

/// <summary>Maps local capability policy, global behavior rules, and the safe configuration projection.</summary>
public static class SettingsEndpointMapping
{
    /// <summary>Adds settings endpoints that never expose secrets or change model capabilities implicitly.</summary>
    public static WebApplication MapSettingsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/policy", async (LocalPolicyStore store, CancellationToken cancellationToken) =>
            await store.GetAsync(cancellationToken));

        app.MapPut("/api/policy", async (LocalPolicy policy, LocalPolicyStore store, CancellationToken cancellationToken) =>
        {
            await store.SaveAsync(policy, cancellationToken);
            return Results.NoContent();
        });

        // Behaviour preferences are separate from capability policy: they can change wording, never permissions.
        app.MapGet("/api/behavior-rules", async (GlobalBehaviorRulesStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.GetAsync(cancellationToken)));

        app.MapPut("/api/behavior-rules", async (GlobalBehaviorRulesUpdateRequest request, GlobalBehaviorRulesStore store, CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await store.SaveAsync(request.ExpectedRevision, request.Rules, cancellationToken));
            }
            catch (BehaviorRulesRevisionConflictException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
        });

        app.MapGet("/api/self-learning-skills", async (SelfLearningSkillService service, CancellationToken cancellationToken) =>
        {
            var snapshot = await service.GetCatalogAsync(cancellationToken);
            var skills = snapshot.Skills.Select(skill => new SelfLearningSkillListItem(
                skill.Id,
                skill.Title,
                skill.Description,
                skill.Kind.ToString().ToLowerInvariant(),
                skill.TriggerPhrases,
                skill.IsSelfLearned,
                skill.CreatedAtUtc,
                skill.UseCount,
                skill.LastUsedAtUtc,
                skill.FirstUsedAtUtc)).ToArray();
            return Results.Ok(new SelfLearningSkillsResponse(
                snapshot.Revision,
                snapshot.BuiltinSkillsDirectory,
                snapshot.SelfLearningSkillsDirectory,
                snapshot.UsageRevision,
                skills));
        });

        app.MapDelete("/api/self-learning-skills/{skillId}", async (
            string skillId,
            string? expectedRevision,
            SelfLearningSkillService service,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var snapshot = await service.DeleteLearnedSkillAsync(skillId, expectedRevision, cancellationToken);
                var skills = snapshot.Skills.Select(skill => new SelfLearningSkillListItem(
                    skill.Id,
                    skill.Title,
                    skill.Description,
                    skill.Kind.ToString().ToLowerInvariant(),
                    skill.TriggerPhrases,
                    skill.IsSelfLearned,
                    skill.CreatedAtUtc,
                    skill.UseCount,
                    skill.LastUsedAtUtc,
                    skill.FirstUsedAtUtc)).ToArray();
                return Results.Ok(new SelfLearningSkillsResponse(
                    snapshot.Revision,
                    snapshot.BuiltinSkillsDirectory,
                    snapshot.SelfLearningSkillsDirectory,
                    snapshot.UsageRevision,
                    skills));
            }
            catch (SelfLearningSkillRevisionConflictException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
            }
            catch (ArgumentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
            }
        });

        app.MapGet("/api/icon-style-profiles", async (IconStyleProfileStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.GetAsync(cancellationToken)));
        app.MapPut("/api/icon-style-profiles", async (IconStyleProfilesUpdateRequest request, IconStyleProfileStore store, CancellationToken cancellationToken) =>
        {
            try { return Results.Ok(await store.SaveAsync(request.ExpectedRevision, request.Profiles, cancellationToken)); }
            catch (IconProfilesRevisionConflictException exception) { return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict); }
            catch (ArgumentException exception) { return Results.Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest); }
        });

        // Safe local-only projection for the UI and the model. It never starts an MCP process or exposes command paths or environment values.
        app.MapGet("/api/configuration/safe", async (LocalYukiConfigurationReader reader, CancellationToken cancellationToken) =>
            Results.Ok(await reader.ReadAsync(cancellationToken)));

        return app;
    }
}

internal sealed record SelfLearningSkillListItem(
    string Id,
    string Title,
    string Description,
    string Kind,
    IReadOnlyList<string> TriggerPhrases,
    bool IsSelfLearned,
    string? CreatedAtUtc,
    int UseCount,
    string? LastUsedAtUtc,
    string? FirstUsedAtUtc);

internal sealed record SelfLearningSkillsResponse(
    string Revision,
    string BuiltinSkillsDirectory,
    string SelfLearningSkillsDirectory,
    string UsageRevision,
    IReadOnlyList<SelfLearningSkillListItem> Skills);


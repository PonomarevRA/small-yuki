namespace SmallYuki.Mcp;

/// <summary>Coordinates skill planning, provisioning, and execution for chat requests.</summary>
public sealed class SelfLearningSkillService(
    SelfLearningSkillPlanner planner,
    SelfLearningSkillExecutor executor,
    SelfLearningSkillStore store,
    SkillUsageStore usageStore)
{
    /// <summary>Runs matching skills with caller-selected same-chat data; elliptical follow-ups stay in normal conversation.</summary>
    /// <param name="message">Current user request.</param>
    /// <param name="iconProfileId">Optional icon presentation profile.</param>
    /// <param name="iconStrictSilhouette">Optional icon validation control.</param>
    /// <param name="cancellationToken">Cancels planning, execution and usage recording.</param>
    /// <param name="conversationContext">Bounded transcript supplied only by the UI chat owner; absent for stateless callers.</param>
    /// <returns>A skill artifact, or null when the normal conversation route should answer.</returns>
    public async Task<SelfLearningSkillExecution?> TryHandleAsync(
        string message,
        string? iconProfileId,
        bool? iconStrictSilhouette,
        CancellationToken cancellationToken,
        ChatConversationContext? conversationContext = null)
    {
        // A vague continuation must inherit its topic, not select an unrelated skill from one shared word.
        var hasConversation = conversationContext is not null && (conversationContext.Turns.Count > 0 || conversationContext.Summary is not null);
        if (hasConversation && ConversationFollowUpIntent.Matches(message)) return null;
        var plan = await planner.PlanAsync(message, cancellationToken);
        if (plan is null)
        {
            return null;
        }

        if (plan.Skill.Kind is SelfLearningSkillKind.Icon or SelfLearningSkillKind.Slide && !IconIntentGate.TrySelect(message, out _))
        {
            return null;
        }

        if (plan.Skill.Kind is SelfLearningSkillKind.Mermaid && !MermaidIntentGate.TrySelect(message, out _))
        {
            return null;
        }

        try
        {
            var result = await executor.ExecuteAsync(plan, message, iconProfileId, iconStrictSilhouette, cancellationToken, conversationContext);
            await usageStore.RecordUseAsync(plan.Skill.Id, cancellationToken);
            return result;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public async Task<SelfLearningSkillCatalogResponse> GetCatalogAsync(CancellationToken cancellationToken)
    {
        var snapshot = await store.GetAsync(cancellationToken);
        var usage = await usageStore.GetAsync(cancellationToken);
        var skills = snapshot.Skills.Select(skill =>
        {
            usage.BySkillId.TryGetValue(skill.Id, out var stats);
            return new SelfLearningSkillCatalogItem(
                skill.Id,
                skill.Title,
                skill.Description,
                skill.Kind,
                skill.TriggerPhrases,
                skill.IsSelfLearned,
                skill.CreatedAtUtc,
                stats?.UseCount ?? 0,
                stats?.LastUsedAtUtc,
                stats?.FirstUsedAtUtc);
        }).ToArray();
        return new(snapshot.Revision, snapshot.BuiltinSkillsDirectory, snapshot.SelfLearningSkillsDirectory, usage.Revision, skills);
    }

    public async Task<SelfLearningSkillCatalogResponse> DeleteLearnedSkillAsync(
        string skillId,
        string? expectedRevision,
        CancellationToken cancellationToken)
    {
        await store.DeleteLearnedAsync(skillId, expectedRevision, cancellationToken);
        await usageStore.RemoveAsync(skillId, cancellationToken);
        return await GetCatalogAsync(cancellationToken);
    }
}

public sealed record SelfLearningSkillCatalogItem(
    string Id,
    string Title,
    string Description,
    SelfLearningSkillKind Kind,
    IReadOnlyList<string> TriggerPhrases,
    bool IsSelfLearned,
    string? CreatedAtUtc,
    int UseCount,
    string? LastUsedAtUtc,
    string? FirstUsedAtUtc);

public sealed record SelfLearningSkillCatalogResponse(
    string Revision,
    string BuiltinSkillsDirectory,
    string SelfLearningSkillsDirectory,
    string UsageRevision,
    IReadOnlyList<SelfLearningSkillCatalogItem> Skills);

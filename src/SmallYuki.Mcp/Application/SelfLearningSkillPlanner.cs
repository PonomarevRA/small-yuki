namespace SmallYuki.Mcp;

/// <summary>Plans which skill to run and provisions new self-learning skills when needed.</summary>
public sealed class SelfLearningSkillPlanner(
    SelfLearningSkillStore store,
    SkillUsageStore usageStore,
    SelfLearningSkillSelector selector)
{
    /// <summary>
    /// Reuses matching skills, but persists a new prompt skill only for an explicit learning command.
    /// An ordinary no-match returns null so normal chat retains its conversation context.
    /// </summary>
    /// <param name="message">Current user text; only a leading learning command permits creation.</param>
    /// <param name="cancellationToken">Cancels catalog reads, model calls and the revision-checked save.</param>
    /// <returns>An existing or explicitly created skill, or null for normal conversation.</returns>
    public async Task<SelfLearningSkillPlan?> PlanAsync(string message, CancellationToken cancellationToken)
    {
        var learningRequested = TryGetLearningTask(message, out var learningTask);
        if (learningRequested && learningTask.Length == 0) return null;
        var task = learningRequested ? learningTask : message;
        var snapshot = await store.GetAsync(cancellationToken);
        var usage = await usageStore.GetAsync(cancellationToken);
        var matches = SelfLearningSkillMatcher.FindCandidates(task, snapshot.Skills);
        if (matches.Count == 1)
        {
            return new(matches[0], false, "Deterministic trigger match.");
        }

        if (matches.Count > 1 && SelfLearningSkillRanker.ResolveAmbiguousMatch(task, matches, usage.BySkillId) is { } resolved)
        {
            return new(resolved, false, "Ranked trigger match.");
        }

        var learnedCandidates = SelfLearningSkillStore.SelectLearnedCandidates(task, snapshot.Skills, usage.BySkillId)
            .Where(skill => SelfLearningSkillRanker.Score(task, skill, usage.BySkillId).Relevance > 0)
            .ToArray();
        if (learnedCandidates.Length == 0 && !learningRequested) return null;
        var selection = learnedCandidates.Length == 0
            ? new SelfLearningSkillSelectionResult(null, true, "No learned skills are available yet.")
            : await selector.SelectAsync(task, learnedCandidates, cancellationToken);
        if (selection.Skill is not null)
        {
            return new(selection.Skill, false, selection.Reason);
        }

        // A selector recommendation is not permission to turn a one-off question into a stored skill.
        if (!learningRequested || !selection.NeedsNewSkill)
        {
            return null;
        }

        var proposal = await selector.ProposeNewSkillAsync(task, cancellationToken);
        if (proposal is null || !SelfLearningSkillProvisioner.TryParseProposal(proposal, out var skill))
        {
            return null;
        }

        var saved = await store.SaveAsync(snapshot.Revision, skill, cancellationToken);
        var persisted = saved.Skills.Single(item => item.Id == skill.Id);
        return new(persisted, true, "Created a new self-learning skill.");
    }

    /// <summary>Extracts the task after a leading command; embedded mentions do not authorize persistence.</summary>
    /// <param name="message">Raw current user request.</param>
    /// <param name="task">Trimmed command body, or empty when no body is supplied.</param>
    /// <returns>True only when a complete command token is at the start of the request.</returns>
    private static bool TryGetLearningTask(string message, out string task)
    {
        var text = message.Trim();
        foreach (var command in new[] { "/learn", "научись", "создай навык", "добавь навык" })
        {
            if (!text.StartsWith(command, StringComparison.OrdinalIgnoreCase)) continue;
            if (text.Length > command.Length)
            {
                var separator = text[command.Length];
                if (!char.IsWhiteSpace(separator) && separator != ':') continue;
            }
            task = text[command.Length..].TrimStart(':').Trim();
            return true;
        }

        task = string.Empty;
        return false;
    }
}

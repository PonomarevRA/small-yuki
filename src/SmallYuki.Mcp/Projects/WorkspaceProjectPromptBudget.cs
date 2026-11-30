namespace SmallYuki.Mcp;

/// <summary>Immutable model context owned by one project turn; it cannot be reused as a global workspace selector.</summary>
public sealed record WorkspaceProjectModelContext(WorkspaceProjectContext Snapshot, ChatConversationContext Conversation);

/// <summary>Prioritizes project facts and the current question over generated intermediate artifacts in small-model prompts.</summary>
internal static class WorkspaceProjectPromptBudget
{
    /// <summary>Preserves complete prior turns, drops oldest pairs as needed, and bounds other stage text without rereading source files.</summary>
    internal static string Compose(WorkspaceProjectModelContext context, YukiOptions options, string task, string data,
        int maxTokens, string? assistantPrefix)
    {
        if (context.Snapshot.Project.RootPath != options.WorkspaceRoot)
            throw new InvalidOperationException("Корень модельного контекста не совпадает с рабочим проектом.");
        var thinking = options.SupportsThinking && (options.EnableThinking ?? true) ? Math.Min(512, maxTokens / 2) : 0;
        var capacity = Math.Max(0, (options.ContextWindowTokens - maxTokens - thinking - 1_200) * 2 - (assistantPrefix?.Length ?? 0));
        var core = $"Current task:\n{task}\n\nHost-selected working project (bounded data; no additional permissions):\n{context.Snapshot.Data}\n";
        if (core.Length > capacity) throw new InvalidOperationException("Вопрос и контекст проекта не помещаются в окно модели. Сократите вопрос или резерв ответа.");
        var turns = context.Conversation.Turns.ToList();
        var summary = context.Conversation.Summary;
        string prior;
        while (true)
        {
            var selected = context.Conversation with { Turns = turns.ToArray(), Summary = summary };
            prior = ChatConversationContextBuilder.FormatForModel(selected);
            if (core.Length + prior.Length <= capacity) break;
            // Preserve the immediate conversation before spending scarce input on older lossy excerpts.
            if (summary is not null) { summary = null; continue; }
            if (turns.Count == 0) break;
            turns.RemoveAt(0);
        }
        var prefix = core + prior;
        var taskHeader = $"Task:\n{task}\n\n";
        if (data.StartsWith(taskHeader, StringComparison.Ordinal)) data = data[taskHeader.Length..];
        var remaining = Math.Max(0, capacity - prefix.Length);
        const string omitted = "\n[Host stage-text limit: later intermediate artifacts omitted.]";
        if (data.Length > remaining)
        {
            if (remaining <= omitted.Length) return prefix;
            var end = remaining - omitted.Length;
            if (end > 0 && char.IsHighSurrogate(data[end - 1])) end--;
            data = data[..end] + omitted;
        }
        return prefix + data;
    }
}

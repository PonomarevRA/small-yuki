namespace SmallYuki.Mcp;

/// <summary>
/// Estimates one next model input conservatively without claiming tokenizer telemetry. This is intentionally
/// separate from stored history: only host-selected same-chat turns and labelled older excerpts are replayed.
/// </summary>
public sealed class ChatContextBudgetEstimator(
    YukiOptions options,
    InteractionHistoryStore history,
    GlobalBehaviorRulesStore behaviorRules,
    ChatConversationContextBuilder conversationContextBuilder,
    ModelRuntimeService? runtime = null)
{
    private const int FixedInstructionCharacters = 2_400;
    private const int LatinCharactersPerEstimatedToken = 3;
    private const int NonAsciiCharactersPerEstimatedToken = 2;

    /// <summary>
    /// Compatibility constructor for direct callers. The host should use the DI constructor above so one builder is
    /// reused for the process lifetime.
    /// </summary>
    public ChatContextBudgetEstimator(YukiOptions options, InteractionHistoryStore history, GlobalBehaviorRulesStore behaviorRules)
        : this(options, history, behaviorRules, new ChatConversationContextBuilder(history, options, behaviorRules))
    {
    }

    /// <summary>
    /// Returns a high-side character-based estimate for the current draft and selected stored session.
    /// </summary>
    /// <param name="chatId">Current chat identity; no other history is included.</param>
    /// <param name="draft">Unsubmitted text, or null.</param>
    /// <param name="cancellationToken">Cancels rules and journal reads.</param>
    /// <param name="historyWillBeSent">Whether the host will replay this chat's selected prior turns.</param>
    /// <param name="selectedConversation">Already-built exact selection, reused without another journal read when it includes its aggregate.</param>
    /// <param name="additionalContext">Exact bounded source text for an actual turn.</param>
    /// <param name="additionalContextCharacterReserve">Worst-case preview envelope without opening source; zero for submitted turns.</param>
    /// <returns>A conservative character estimate, not measured tokenizer usage.</returns>
    public async Task<ChatContextBudget> EstimateAsync(
        string chatId,
        string? draft,
        CancellationToken cancellationToken,
        bool historyWillBeSent = true,
        ChatConversationContext? selectedConversation = null,
        string? additionalContext = null,
        int additionalContextCharacterReserve = 0)
    {
        var currentRequest = draft?.Trim() ?? string.Empty;
        var observed = runtime is null ? null : await runtime.GetAsync(cancellationToken);
        var contextWindow = observed?.ContextWindowTokens ?? options.ContextWindowTokens;
        var reservedCompletionTokens = options.FinalResponseTokens;
        // Scenario callers explicitly set false: durable history remains visible to the user but is
        // not selected or represented as model input. Normal Control can pass its already-built exact selection.
        var conversation = historyWillBeSent
            ? selectedConversation ?? await conversationContextBuilder.BuildAsync(chatId, currentRequest, cancellationToken, additionalContext, additionalContextCharacterReserve)
            : new ChatConversationContext([], null, 0, reservedCompletionTokens);
        var rules = await behaviorRules.GetModelContextAsync(cancellationToken);
        // A selected transcript already contains the aggregate from its exact read; do not reopen the journal for the receipt.
        var storedCharacters = conversation.StoredCharacters ??
            (await history.ReadChatAsync(chatId, 100, cancellationToken)).Sum(entry => entry.InputCharacters + entry.OutputCharacters);
        var currentRequestTokens = EstimateTokens(currentRequest);
        var instructionTokens = (int)Math.Ceiling(FixedInstructionCharacters / (double)NonAsciiCharactersPerEstimatedToken);
        var behaviorTokens = EstimateTokens(rules);
        var availableInput = Math.Max(1, contextWindow - reservedCompletionTokens);
        var conversationTokens = (int)Math.Ceiling(conversation.IncludedCharacters / (double)NonAsciiCharactersPerEstimatedToken);
        var estimatedInput = currentRequestTokens + instructionTokens + behaviorTokens + conversationTokens + EstimateTokens(additionalContext ?? string.Empty) +
            (int)Math.Ceiling(Math.Max(0, additionalContextCharacterReserve) / 2d);
        var remaining = Math.Max(0, availableInput - estimatedInput);
        var usagePercent = Math.Min(100, (int)Math.Ceiling(estimatedInput * 100d / availableInput));
        var requiresCompression = estimatedInput > availableInput || usagePercent >= 85 || remaining < reservedCompletionTokens;

        var notice = "В запрос добавляются до восьми полных обменов текущего чата; старые реплики могут передаваться короткими помеченными выдержками. Истории других чатов не добавляются.";
        if (additionalContextCharacterReserve > 0)
            notice = "Предварительная оценка резервирует контекст проекта. Файлы будут прочитаны при отправке сообщения.";
        else if (conversation.Turns.Count == 0 && conversation.Summary is null)
            notice = "История не добавляется: для этого чата нет полного прошлого обмена, который поместился бы в безопасный лимит.";
        if (conversation.Summary is not null)
            notice += $" Сжато в выдержки: {conversation.Summary.TurnsCovered} обменов, {conversation.Summary.Content.Length} символов.";
        if (conversation.Graph is { } graph)
            notice = graph.FallbackReason is not null
                ? "Граф временно недоступен: использована обычная история."
                : $"Лабораторный граф: выбрано {graph.SelectedTurns} обменов из {graph.IndexedTurns} в индексе; вне индекса: {graph.UnindexedTurns}. Источники не являются проверенными фактами. Дополнительных вызовов модели нет.";

        return new ChatContextBudget(
            contextWindow,
            reservedCompletionTokens,
            availableInput,
            estimatedInput,
            remaining,
            usagePercent,
            requiresCompression,
            currentRequest.Length,
            currentRequestTokens,
            instructionTokens,
            behaviorTokens,
            storedCharacters,
            (int)Math.Ceiling(storedCharacters / (double)NonAsciiCharactersPerEstimatedToken),
            HistoryIsAutomaticallySentToModel: conversation.Turns.Count > 0 || conversation.Summary is not null,
            "Conservative estimate: ceil(characters / 3), with non-ASCII /2, fixed instruction reserve, cached rules, supplied project context, up to eight same-chat pairs and bounded older excerpts. The current runtime defines the window when available; otherwise SMALL_YUKI_CONTEXT_SIZE is a configured fallback, not a live measurement.",
            notice,
            conversation.IncludedCharacters,
            conversation.Turns.Count,
            conversation.Omission,
            conversation.Summary?.Content.Length ?? 0,
            conversation.Summary?.TurnsCovered ?? 0,
            conversation.Graph);
    }

    private static int EstimateTokens(string value)
    {
        var latin = 0;
        var nonAscii = 0;
        foreach (var character in value)
        {
            if (character > 0x7f) nonAscii++; else latin++;
        }

        return (int)Math.Ceiling(latin / (double)LatinCharactersPerEstimatedToken) +
               (int)Math.Ceiling(nonAscii / (double)NonAsciiCharactersPerEstimatedToken);
    }
}

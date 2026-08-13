namespace SmallYuki.Mcp;

/// <summary>
/// Estimates one next model input conservatively without claiming tokenizer telemetry. This is intentionally
/// separate from stored history: only host-selected complete turns may be replayed into normal Control chat.
/// </summary>
public sealed class ChatContextBudgetEstimator(
    YukiOptions options,
    InteractionHistoryStore history,
    GlobalBehaviorRulesStore behaviorRules,
    ChatConversationContextBuilder conversationContextBuilder)
{
    private const int ReservedCompletionTokens = YukiOptions.DefaultFinalResponseTokens;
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

    /// <summary>Returns a high-side character-based estimate for the current draft and selected stored session.</summary>
    public async Task<ChatContextBudget> EstimateAsync(
        string chatId,
        string? draft,
        CancellationToken cancellationToken,
        bool historyWillBeSent = true,
        ChatConversationContext? selectedConversation = null)
    {
        var currentRequest = draft?.Trim() ?? string.Empty;
        var sessionEntries = await history.ReadChatAsync(chatId, 100, cancellationToken);
        // Scenario callers explicitly set false: durable history remains visible to the user but is
        // not selected or represented as model input. Normal Control can pass its already-built exact selection.
        var conversation = historyWillBeSent
            ? selectedConversation ?? await conversationContextBuilder.BuildAsync(chatId, currentRequest, cancellationToken)
            : new ChatConversationContext([], null, 0, ReservedCompletionTokens);
        var rules = await behaviorRules.GetModelContextAsync(cancellationToken);
        var storedCharacters = sessionEntries.Sum(entry => entry.InputCharacters + entry.OutputCharacters);
        var currentRequestTokens = EstimateTokens(currentRequest);
        var instructionTokens = (int)Math.Ceiling(FixedInstructionCharacters / (double)NonAsciiCharactersPerEstimatedToken);
        var behaviorTokens = EstimateTokens(rules);
        var availableInput = Math.Max(1, options.ContextWindowTokens - ReservedCompletionTokens);
        var conversationTokens = (int)Math.Ceiling(conversation.IncludedCharacters / (double)NonAsciiCharactersPerEstimatedToken);
        var estimatedInput = currentRequestTokens + instructionTokens + behaviorTokens + conversationTokens;
        var remaining = Math.Max(0, availableInput - estimatedInput);
        var usagePercent = Math.Min(100, (int)Math.Ceiling(estimatedInput * 100d / availableInput));
        var requiresCompression = estimatedInput > availableInput || usagePercent >= 85 || remaining < ReservedCompletionTokens;

        return new ChatContextBudget(
            options.ContextWindowTokens,
            ReservedCompletionTokens,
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
            HistoryIsAutomaticallySentToModel: conversation.Turns.Count > 0,
            "Conservative estimate: ceil(characters / 3), plus 2400 fixed instruction characters, cached global rules, and up to four complete same-chat turns selected by the host. The configured context window is SMALL_YUKI_CONTEXT_SIZE (default 8192).",
            conversation.Turns.Count == 0
                ? "История не добавляется: для этого чата нет полного прошлого обмена, который поместился бы в безопасный лимит."
                : "В следующий обычный запрос добавляются только до четырёх полных обменов этого чата. Project chat, MCP и ACP историю не получают.",
            conversation.IncludedCharacters,
            conversation.Turns.Count,
            conversation.Omission);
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

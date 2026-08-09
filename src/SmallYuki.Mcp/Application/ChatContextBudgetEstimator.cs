namespace SmallYuki.Mcp;

/// <summary>
/// Estimates one next model input conservatively without claiming tokenizer telemetry. This is intentionally
/// separate from stored history: normal chat history is durable for the user but is not replayed into llama.cpp.
/// </summary>
public sealed class ChatContextBudgetEstimator(
    YukiOptions options,
    InteractionHistoryStore history,
    GlobalBehaviorRulesStore behaviorRules)
{
    private const int ReservedCompletionTokens = 512;
    private const int FixedInstructionCharacters = 2_400;
    private const int CharactersPerEstimatedToken = 3;

    /// <summary>Returns a high-side character-based estimate for the current draft and selected stored session.</summary>
    public async Task<ChatContextBudget> EstimateAsync(string chatId, string? draft, CancellationToken cancellationToken)
    {
        var currentRequest = draft?.Trim() ?? string.Empty;
        var sessionEntries = await history.ReadChatAsync(chatId, 100, cancellationToken);
        var rules = await behaviorRules.GetModelContextAsync(cancellationToken);
        var storedCharacters = sessionEntries.Sum(entry => entry.InputCharacters + entry.OutputCharacters);
        var currentRequestTokens = EstimateTokens(currentRequest.Length);
        var instructionTokens = EstimateTokens(FixedInstructionCharacters);
        var behaviorTokens = EstimateTokens(rules.Length);
        var availableInput = Math.Max(1, options.ContextWindowTokens - ReservedCompletionTokens);
        var estimatedInput = currentRequestTokens + instructionTokens + behaviorTokens;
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
            EstimateTokens(storedCharacters),
            HistoryIsAutomaticallySentToModel: false,
            "Conservative estimate: ceil(characters / 3), plus 2400 fixed instruction characters and the cached global-rules block. The configured context window is SMALL_YUKI_CONTEXT_SIZE (default 8192).",
            "Сохранённая история этого чата не добавляется автоматически в запрос к модели. Новый чат не уменьшит текущий model input; сжимайте или сокращайте именно черновик, если оценка близка к лимиту.");
    }

    private static int EstimateTokens(int characters) => (int)Math.Ceiling(Math.Max(0, characters) / (double)CharactersPerEstimatedToken);
}

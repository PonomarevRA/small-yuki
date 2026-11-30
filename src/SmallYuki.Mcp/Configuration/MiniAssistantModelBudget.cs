namespace SmallYuki.Mcp;

/// <summary>
/// Derives conservative mini-task character limits from the configured runtime model window.
/// This is a planning estimate, not tokenizer verification or automatic detection of a replaced server model.
/// </summary>
public static class MiniAssistantModelBudget
{
    /// <summary>
    /// Applies model context, response and request-timeout settings while retaining hard fast-profile ceilings.
    /// </summary>
    /// <param name="model">The current process's model configuration; restart the host after changing the model.</param>
    /// <returns>Validated per-call budgets. Larger contexts never widen tool permissions or the 2,000-character ceiling.</returns>
    /// <exception cref="ArgumentException">Configured model budgets are invalid.</exception>
    public static MiniAssistantOptions Create(YukiOptions model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.ContextWindowTokens < 1_024 || model.FinalResponseTokens < 16 || model.RequestTimeoutSeconds < 1)
            throw new ArgumentException("The model context, output and timeout budgets must be positive and supported.", nameof(model));
        var outputTokens = Math.Min(192, model.FinalResponseTokens);
        // Reserve instruction/global-rule overhead, then budget JSON escaping and candidate metadata conservatively.
        // Different tokenizers/templates still need their own live qualification; this estimate grants no extra context.
        var available = model.ContextWindowTokens - 1_024 - outputTokens;
        var inputCharacters = Math.Clamp(available / 8, 1, 2_000);
        var options = new MiniAssistantOptions
        {
            MaximumInputCharacters = inputCharacters,
            MaximumOutputTokens = outputTokens,
            TotalTimeout = TimeSpan.FromSeconds(Math.Min(8, model.RequestTimeoutSeconds))
        };
        options.Validate();
        return options;
    }
}

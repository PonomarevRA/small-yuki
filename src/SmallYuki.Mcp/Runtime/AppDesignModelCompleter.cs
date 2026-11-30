namespace SmallYuki.Mcp;

/// <summary>
/// Narrow model boundary for the bounded static-app design flow.
/// It deliberately exposes no workspace or write capabilities, allowing deterministic design fixtures.
/// </summary>
public interface IAppDesignModelCompleter
{
    /// <summary>Runs one bounded app-design completion through the configured local model.</summary>
    Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken);
    /// <summary>Runs source generation through the configured capability, falling back to the existing text contract when disabled.</summary>
    Task<LlamaResult> CompleteSourceAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken) =>
        CompleteAsync(systemInstruction, userData, maxTokens, cancellationToken);
}

/// <summary>Production adapter that retains the dedicated app-design admission and telemetry classification.</summary>
public sealed class AppDesignModelCompleter(LlamaServerClient llama) : IAppDesignModelCompleter
{
    /// <inheritdoc />
    public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken) =>
        llama.CompleteAsync(systemInstruction, userData, maxTokens, cancellationToken, ModelRequestKind.AppDesign);

    /// <inheritdoc />
    public Task<LlamaResult> CompleteSourceAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken) =>
        llama.CompleteAppSourceAsync(systemInstruction, userData, maxTokens, cancellationToken);
}

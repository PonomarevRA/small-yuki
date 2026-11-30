namespace SmallYuki.Mcp;

/// <summary>
/// Assembles one prompt-skill answer within configured model/output limits and retains completed text on interruption.
/// </summary>
internal static class PromptSkillAnswerAssembler
{
    /// <summary>
    /// Continues only a runtime length stop; other stops terminate the answer without a speculative retry.
    /// </summary>
    /// <param name="model">Local model with optional native assistant-prefill support.</param>
    /// <param name="instruction">Original skill instruction, reused for the same answer.</param>
    /// <param name="data">Caller-owned current question and bounded same-chat context.</param>
    /// <param name="options">Host model budgets, or default budgets for direct callers.</param>
    /// <param name="token">Caller cancellation. Completed segments survive cancellation during a continuation.</param>
    /// <returns>All completed segments with complete, partial or interrupted terminal metadata.</returns>
    /// <remarks>Input exhaustion stops visibly; it never silently clips the original task or archived answer.</remarks>
    internal static async Task<CompletionAssembly> CompleteAsync(ILocalModelCompleter model, string instruction,
        string data, YukiOptions? options, CancellationToken token)
    {
        var segmentTokens = options?.FinalResponseTokens ?? YukiOptions.DefaultFinalResponseTokens;
        var cap = options?.MaximumResponseContinuations ?? YukiOptions.DefaultMaximumResponseContinuations;
        var window = options?.ContextWindowTokens ?? YukiOptions.DefaultContextWindowTokens;
        var timeout = TimeSpan.FromSeconds(options?.RequestTimeoutSeconds ?? 240);
        var native = model as ILocalAnswerContinuation;
        var parts = new List<LlamaResult> { await CompletePartAsync(null) };
        var count = 0;
        while (CompletionAssembler.IsLengthLimited(parts[^1]) && count < cap)
        {
            var saved = CompletionAssembler.Assemble(parts, count, cap, appendVerbatim: native is not null);
            // Keep the original task/context. Only the generated tail shrinks to fit the current model window.
            var tailCapacity = (window - segmentTokens - 1_200) * 2 - instruction.Length - data.Length;
            if (tailCapacity < 64) return Interrupted(saved, "continuation-context-limit");
            var tailLength = Math.Min(saved.Content.Length, Math.Min(1_200, tailCapacity));
            var start = saved.Content.Length - tailLength;
            if (start > 0 && char.IsLowSurrogate(saved.Content[start])) start++;
            var prefix = saved.Content[start..];
            LlamaResult next;
            try { next = await CompletePartAsync(prefix); }
            catch (OperationCanceledException) { return Interrupted(saved, token.IsCancellationRequested ? "caller-cancelled" : "continuation-timeout"); }
            catch (HttpRequestException) { return Interrupted(saved, "continuation-failed"); }
            catch (InvalidOperationException) { return Interrupted(saved, "continuation-failed"); }
            count++;
            var noProgress = (next.IsTruncated && next.Content.Length == 0) ||
                (next.Content.Length > 0 && next.Content == parts[^1].Content);
            if (noProgress)
                return saved with { Status = CompletionStatus.Interrupted, IsTruncated = true,
                    FinishReason = "no-progress", ContinuationsUsed = count, NoProgressDetected = true };
            parts.Add(next);
        }
        return CompletionAssembler.Assemble(parts, count, cap, appendVerbatim: native is not null);

        // Every segment has its own deadline, while caller cancellation covers the whole assembly.
        async Task<LlamaResult> CompletePartAsync(string? prefix)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeout);
            Task<LlamaResult> call;
            if (prefix is null) call = model.CompleteAsync(instruction, data, segmentTokens, deadline.Token);
            else if (native is not null) call = native.ContinueAsync(instruction, data, prefix, segmentTokens, deadline.Token);
            else call = model.CompleteAsync(instruction + "\nContinue the same answer from its ending; emit only new text.",
                data + "\nPrior answer ending (data):\n" + prefix, segmentTokens, deadline.Token);
            return await call.WaitAsync(deadline.Token);
        }
    }

    /// <summary>
    /// Retains every completed character while replacing only terminal completeness metadata.
    /// </summary>
    private static CompletionAssembly Interrupted(CompletionAssembly saved, string reason) => saved with
    {
        Status = CompletionStatus.Interrupted, IsTruncated = true, FinishReason = reason,
        ContinuationLimitReached = false
    };
}

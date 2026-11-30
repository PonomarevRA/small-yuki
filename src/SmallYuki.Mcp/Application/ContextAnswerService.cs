namespace SmallYuki.Mcp;

/// <summary>One model-only answer from caller-supplied context; no history, files, tools, repair or implicit targets.</summary>
public sealed record ContextAnswerRequest(string Question, string Context, int OutputTokens = 768);

/// <summary>Caller-visible receipt with optional real token accounting; unknown usage is never zero.</summary>
public sealed record ContextAnswerResult(string Status, string? Content, ModelRuntimeInfo Runtime,
    Usage? Usage = null, bool Truncated = false, string? Error = null);

/// <summary>Full-context MCP profile; tokenizer admission is authoritative, character bounds only protect the host.</summary>
public sealed class ContextAnswerService(LlamaServerClient model, ModelRuntimeService runtime, LocalPolicyStore policy,
    YukiOptions options)
{
    public const int MaximumCharacters = 131_072;
    public const int MaximumOutputTokens = 4_096;

    /// <summary>Reports active model capacity and independent host ceilings without invoking a model or exposing paths.</summary>
    public async Task<object> GetCapabilitiesAsync(CancellationToken token) => new
    {
        schemaVersion = "small-yuki/model-context-v1",
        runtime = await runtime.GetAsync(token),
        maximumInputCharacters = MaximumCharacters,
        maximumOutputTokens = Math.Min(MaximumOutputTokens, options.FinalResponseTokens),
        totalTimeoutMilliseconds = options.RequestTimeoutSeconds * 1000L,
        inputAdmission = "exact rendered prompt tokens plus requested output reserve must fit the current runtime window",
        tools = new[] { "model_context", "answer_with_context" },
        profile = "single model-only generation; no history, external tools, retries or thinking"
    };

    /// <summary>Uses the current observed model window, rejecting overflow and changed runtimes without clipping evidence.</summary>
    public async Task<ContextAnswerResult> ExecuteAsync(ContextAnswerRequest request, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.RequestTimeoutSeconds));
        var current = new ModelRuntimeInfo("unavailable", null, null, null, options.ContextWindowTokens, "unknown", DateTimeOffset.UtcNow);
        try
        {
            current = await runtime.GetAsync(deadline.Token);
            if (request is null || string.IsNullOrWhiteSpace(request.Question) || request.Context is null ||
                (long)request.Question.Length + request.Context.Length > MaximumCharacters ||
                request.OutputTokens < 16 || request.OutputTokens > Math.Min(MaximumOutputTokens, options.FinalResponseTokens))
                return new("rejected", null, current, Error: "invalid_request");
            if (current.Status != "ready") return new("rejected", null, current, Error: "runtime_unavailable");
            if (!(await policy.GetAsync(deadline.Token)).SummarizeEnabled)
                return new("rejected", null, current, Error: "policy_disabled");
            var answer = await model.CompleteContextAsync(request.Question, request.Context, request.OutputTokens, current, deadline.Token);
            return new("completed", answer.Content, current, answer.Usage, answer.IsTruncated);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new("timed_out", null, current, Error: "deadline_exceeded");
        }
        catch (InvalidOperationException error)
        {
            var code = "generation_failed";
            if (error.Message == "runtime_changed") code = "runtime_changed";
            else if (error.Message.Contains("context window", StringComparison.Ordinal)) code = "context_exceeded";
            return new("rejected", null, current, Error: code);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new("failed", null, current, Error: "runtime_or_policy_failed");
        }
    }
}

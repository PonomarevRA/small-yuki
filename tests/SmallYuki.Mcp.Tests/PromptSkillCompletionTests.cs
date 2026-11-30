using System.Net;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Verifies full prompt-skill text and authoritative terminal state without depending on a live model.
/// </summary>
public sealed class PromptSkillCompletionTests
{
    [Fact]
    public async Task Native_parts_join_inside_a_word_and_keep_original_context_and_output_budget()
    {
        var first = new string('я', 2_100) + "`PifMwr";
        var model = new NativeModel([Part(first, true), Part("Formula.cs` — конец ответа.", false)]);
        var result = await PromptSkillAnswerAssembler.CompleteAsync(model, "skill", "question and ORIGINAL_CONTEXT", Options(), default);
        Assert.Equal(first + "Formula.cs` — конец ответа.", result.Content);
        Assert.Equal(CompletionStatus.Complete, result.Status);
        Assert.False(result.IsTruncated);
        Assert.Equal(1, result.ContinuationsUsed);
        Assert.Equal(512, model.Budgets[0]);
        Assert.All(model.Data, data => Assert.Contains("ORIGINAL_CONTEXT", data));
        Assert.EndsWith("PifMwr", Assert.Single(model.Prefixes));
        Assert.InRange(model.Prefixes[0].Length, 1, 1_200);
    }

    [Fact]
    public async Task Exhausted_cap_preserves_the_whole_generated_text_and_reports_partial()
    {
        var model = new NativeModel([Part("not complete", true)]);
        var result = await PromptSkillAnswerAssembler.CompleteAsync(model, "skill", "question", Options() with { MaximumResponseContinuations = 0 }, default);
        Assert.Equal("not complete", result.Content);
        Assert.Equal(CompletionStatus.Partial, result.Status);
        Assert.True(result.ContinuationLimitReached);
        Assert.Empty(model.Prefixes);
    }

    [Fact]
    public async Task A_failed_continuation_keeps_the_completed_prefix_instead_of_throwing_away_the_answer()
    {
        var model = new NativeModel([Part("COMPLETED_PREFIX", true)]) { Failure = new HttpRequestException("synthetic endpoint failure") };
        var result = await PromptSkillAnswerAssembler.CompleteAsync(model, "skill", "question", Options(), default);
        Assert.Equal("COMPLETED_PREFIX", result.Content);
        Assert.Equal(CompletionStatus.Interrupted, result.Status);
        Assert.Equal("continuation-failed", result.FinishReason);
        Assert.True(result.IsTruncated);
    }

    [Fact]
    public async Task Caller_cancellation_during_continuation_keeps_text_and_does_not_dispatch_again()
    {
        using var cancelled = new CancellationTokenSource();
        var model = new NativeModel([Part("SAVED", true)]) { BeforeContinuation = cancelled.Cancel };
        var result = await PromptSkillAnswerAssembler.CompleteAsync(model, "skill", "question", Options(), cancelled.Token);
        Assert.Equal("SAVED", result.Content);
        Assert.Equal("caller-cancelled", result.FinishReason);
        Assert.Equal(CompletionStatus.Interrupted, result.Status);
        Assert.Single(model.Prefixes);
    }

    [Fact]
    public async Task Repeated_segment_is_not_appended_and_non_length_stops_are_not_retried()
    {
        var repeated = new NativeModel([Part("SAME", true), Part("SAME", true)]);
        var result = await PromptSkillAnswerAssembler.CompleteAsync(repeated, "skill", "question", Options(), default);
        Assert.Equal("SAME", result.Content);
        Assert.True(result.NoProgressDetected);
        Assert.Single(repeated.Prefixes);
        var filtered = new NativeModel([new("visible", new(null, null, null), true, "content_filter")]);
        result = await PromptSkillAnswerAssembler.CompleteAsync(filtered, "skill", "question", Options(), default);
        Assert.Equal(CompletionStatus.Interrupted, result.Status);
        Assert.Empty(filtered.Prefixes);
    }

    [Fact]
    public async Task Context_exhaustion_is_visible_and_never_clips_original_input_or_output()
    {
        var model = new NativeModel([Part("SAVED", true)]);
        var result = await PromptSkillAnswerAssembler.CompleteAsync(model, "skill", new string('x', 2_000), Options() with { ContextWindowTokens = 2_048 }, default);
        Assert.Equal("SAVED", result.Content);
        Assert.Equal("continuation-context-limit", result.FinishReason);
        Assert.Empty(model.Prefixes);
    }

    private static LlamaResult Part(string text, bool length) => new(text, new(null, null, null), length, length ? "length" : "stop");
    private static YukiOptions Options() => new("http://127.0.0.1:8081/v1/", "test", Path.GetTempPath(), "test", 5, Path.GetTempPath(), 16,
        FinalResponseTokens: 512, MaximumResponseContinuations: 3);

    /// <summary>
    /// Records exact native-prefill requests and exposes controlled failures without network or process access.
    /// </summary>
    private sealed class NativeModel(IEnumerable<LlamaResult> parts) : ILocalModelCompleter, ILocalAnswerContinuation
    {
        private readonly Queue<LlamaResult> _parts = new(parts);
        internal List<string> Prefixes { get; } = [];
        internal List<string> Data { get; } = [];
        internal List<int> Budgets { get; } = [];
        internal Exception? Failure { get; init; }
        internal Action? BeforeContinuation { get; init; }
        public Task<LlamaResult> CompleteAsync(string instruction, string data, int maxTokens, CancellationToken token)
        { Data.Add(data); Budgets.Add(maxTokens); return Task.FromResult(_parts.Dequeue()); }
        public Task<LlamaResult> ContinueAsync(string instruction, string data, string prefix, int maxTokens, CancellationToken token)
        {
            Prefixes.Add(prefix); Data.Add(data); Budgets.Add(maxTokens); BeforeContinuation?.Invoke(); token.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            return Task.FromResult(_parts.Dequeue());
        }
    }
}

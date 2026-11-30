using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Locks host-owned chunk assembly semantics without invoking a live model.</summary>
public sealed class CompletionAssemblerTests
{
    [Fact]
    public void Exact_suffix_prefix_overlap_is_joined_once_and_a_stopped_answer_is_complete()
    {
        var result = CompletionAssembler.Assemble(
            [Length("План: шаг 1. Шаг 2"), Stop("Шаг 2. Шаг 3")],
            continuationsUsed: 1,
            continuationCap: 2);

        Assert.Equal("План: шаг 1. Шаг 2. Шаг 3", result.Content);
        Assert.Equal(CompletionStatus.Complete, result.Status);
        Assert.False(result.IsTruncated);
        Assert.False(result.ContinuationLimitReached);
        Assert.False(result.NoProgressDetected);
    }

    [Fact]
    public void Length_limited_answer_at_the_cap_is_truthfully_partial()
    {
        var result = CompletionAssembler.Assemble(
            [Length("первая часть"), Length("вторая часть")],
            continuationsUsed: 1,
            continuationCap: 1);

        Assert.Equal("первая часть\n\nвторая часть", result.Content);
        Assert.Equal(CompletionStatus.Partial, result.Status);
        Assert.True(result.IsTruncated);
        Assert.True(result.ContinuationLimitReached);
        Assert.False(result.NoProgressDetected);
    }

    [Fact]
    public void Non_length_incomplete_answer_is_interrupted_even_when_a_cap_is_available()
    {
        var result = CompletionAssembler.Assemble(
            [new LlamaResult("отфильтрованный фрагмент", new Usage(null, null, null), true, "content-filter")],
            continuationsUsed: 0,
            continuationCap: 3);

        Assert.Equal(CompletionStatus.Interrupted, result.Status);
        Assert.True(result.IsTruncated);
        Assert.False(result.ContinuationLimitReached);
        Assert.False(result.NoProgressDetected);
    }

    [Fact]
    public void Repeated_continuation_is_not_duplicated_and_is_reported_as_no_progress()
    {
        var result = CompletionAssembler.Assemble(
            [Length("один и тот же фрагмент"), Length("один и тот же фрагмент")],
            continuationsUsed: 1,
            continuationCap: 3);

        Assert.Equal("один и тот же фрагмент", result.Content);
        Assert.Equal(CompletionStatus.Interrupted, result.Status);
        Assert.True(result.NoProgressDetected);
        Assert.False(result.ContinuationLimitReached);
    }

    /// <summary>Native continuation preserves a split word and the following whitespace exactly.</summary>
    [Fact]
    public void Native_prefill_parts_join_without_invented_separators()
    {
        var result = CompletionAssembler.Assemble([Length("непредвид"), Stop("енная ситуация.\nКонец.")],
            1, 32, appendVerbatim: true);
        Assert.Equal("непредвиденная ситуация.\nКонец.", result.Content);
        Assert.Equal(CompletionStatus.Complete, result.Status);
    }

    private static LlamaResult Length(string content) => new(content, new Usage(null, null, null), true, "length");
    private static LlamaResult Stop(string content) => new(content, new Usage(null, null, null), false, "stop");
}

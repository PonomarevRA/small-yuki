namespace SmallYuki.Mcp.Tests;

/// <summary>Coverage and stop semantics for host decomposition; fixtures never call a model or read files.</summary>
public sealed class BoundedExtractionTests
{
    [Fact]
    public async Task Long_input_is_split_into_independent_bounded_tasks()
    {
        var inputs = new List<string>();
        var service = new BoundedExtractionService((request, _) =>
        {
            Assert.Equal("extract", request.Kind);
            inputs.Add(request.Input);
            return Task.FromResult(Completed());
        });
        var source = string.Join('\n', Enumerable.Repeat("A concrete source fact.", 200));
        var result = await service.ExecuteAsync(source, CancellationToken.None);
        Assert.Equal("completed", result.Status);
        Assert.True(inputs.Count > 1);
        Assert.Equal(result.TotalBlocks, inputs.Count);
        Assert.Equal(0, result.UnprocessedBlocks);
        Assert.All(inputs, input => Assert.InRange(input.Length, 1, 2_000));
        // Chunking may discard boundary whitespace, but must retain every source fact exactly once.
        var recovered = string.Join('\n', inputs);
        Assert.Equal(200, recovered.Split("A concrete source fact.").Length - 1);
        Assert.Equal(result.Blocks.Count, result.Blocks.Select(block => block.ChunkId).Distinct().Count());
    }

    [Fact]
    public async Task Failed_block_stops_later_work_and_keeps_prior_receipts()
    {
        var calls = 0;
        var service = new BoundedExtractionService((_, _) => Task.FromResult(++calls == 1 ? Completed() :
            new MiniAssistantResult("failed", null, [], 1, new(false, false, 0, null, null, "model_failed", false))));
        var result = await service.ExecuteAsync(new string('x', 5_000), CancellationToken.None);
        Assert.Equal("partial", result.Status);
        Assert.Equal(2, calls);
        Assert.Equal("completed", result.Blocks[0].Result.Status);
        Assert.Equal("failed", result.Blocks[1].Result.Status);
        Assert.Equal(result.TotalBlocks - 2, result.UnprocessedBlocks);
        Assert.Equal("model_failed", result.Error);
    }

    [Fact]
    public async Task Oversize_and_pre_cancelled_work_never_call_the_executor()
    {
        var calls = 0;
        var service = new BoundedExtractionService((_, _) => { calls++; return Task.FromResult(Completed()); });
        Assert.Equal("rejected", (await service.ExecuteAsync(new string('x', 16_001), CancellationToken.None)).Status);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var result = await service.ExecuteAsync("source fact", cancelled.Token);
        Assert.Equal("caller_cancelled", result.Error);
        Assert.Equal(1, result.UnprocessedBlocks);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Cancellation_during_a_block_does_not_start_the_next_block()
    {
        using var cancelled = new CancellationTokenSource();
        var calls = 0;
        var service = new BoundedExtractionService((_, token) =>
        {
            calls++;
            cancelled.Cancel();
            return Task.FromCanceled<MiniAssistantResult>(token);
        });
        var result = await service.ExecuteAsync(new string('x', 5_000), cancelled.Token);
        Assert.Equal("caller_cancelled", result.Error);
        Assert.Empty(result.Blocks);
        Assert.Equal(result.TotalBlocks, result.UnprocessedBlocks);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Smaller_model_blocks_and_omissions_are_explicit()
    {
        var calls = 0;
        var service = new BoundedExtractionService((_, _) => { calls++; return Task.FromResult(Completed()); }, 256, 2);
        var result = await service.ExecuteAsync(new string('x', 1_000), CancellationToken.None);
        Assert.Equal("rejected", result.Status);
        Assert.NotNull(result.Omission);
        Assert.Equal(488, result.Omission.OmittedCharacters);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Shared_chunker_preserves_supplementary_characters_at_a_hard_boundary()
    {
        var source = new string('x', 255) + "😀" + new string('y', 10);
        var result = BoundedContextChunker.ChunkNaturalText(source, 256, 2);
        Assert.True(result.IsComplete);
        Assert.Equal(source, string.Concat(result.Chunks.Select(chunk => chunk.Content)));
        Assert.Equal(255, result.Chunks[0].Content.Length);
    }

    /// <summary>Creates a deterministic accepted receipt; it makes no semantic quality claim.</summary>
    private static MiniAssistantResult Completed() => new("completed", "[]", [], 1,
        new(false, false, 0, null, null, null, false));
}

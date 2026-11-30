namespace SmallYuki.Mcp;

/// <summary>
/// Extends the working material through sequential, bounded extraction tasks using the shared host chunker.
/// Each block has an independent receipt; no model receives a growing transcript or a generated summary as evidence.
/// </summary>
/// <param name="execute">Host execution wrapper that retains policy checks and cancellation per block.</param>
/// <param name="blockCharacters">Per-model source character budget; values below 256 reject document work.</param>
/// <param name="maximumBlocks">Host chunk-count cap accepted by the shared chunker, from 1 to 12.</param>
public sealed class BoundedExtractionService(Func<MiniAssistantRequest, CancellationToken, Task<MiniAssistantResult>> execute, int blockCharacters = 2_000, int maximumBlocks = 8)
{
    /// <summary>
    /// Extracts up to eight natural-text blocks, stopping at the first failure without replaying completed work.
    /// </summary>
    /// <param name="input">Caller-supplied natural text, at most 16,000 UTF-16 characters. Code should use atomic snippets instead.</param>
    /// <param name="cancellationToken">Caller cancellation; a separate 60-second deadline bounds the whole job.</param>
    /// <returns>Per-block receipts and explicit unprocessed coverage, including partial results on failure.</returns>
    public async Task<BoundedExtractionResult> ExecuteAsync(string input, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 16_000)
            return new("rejected", 0, [], 0, "input_limit");
        if (blockCharacters < 256) return new("rejected", 0, [], 0, "model_context_too_small");
        var prepared = BoundedContextChunker.ChunkNaturalText(input, blockCharacters, maximumBlocks);
        if (!prepared.IsComplete)
            return new("rejected", prepared.Chunks.Count, [], prepared.Chunks.Count, "chunk_limit", prepared.Omission);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var results = new List<ExtractionBlock>();
        foreach (var chunk in prepared.Chunks)
        {
            if (deadline.IsCancellationRequested)
                return Incomplete(cancellationToken.IsCancellationRequested ? "caller_cancelled" : "deadline_exceeded");
            MiniAssistantResult result;
            try
            {
                // WaitAsync bounds even a noncooperative dependency; it does not prove that dependency stopped.
                var pending = execute(new("extract", chunk.Content), deadline.Token);
                _ = pending.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                result = await pending.WaitAsync(deadline.Token);
            }
            catch (OperationCanceledException)
            {
                return Incomplete(cancellationToken.IsCancellationRequested ? "caller_cancelled" : "deadline_exceeded");
            }
            catch (Exception)
            {
                return Incomplete("block_failed");
            }
            if (deadline.IsCancellationRequested)
                return Incomplete(cancellationToken.IsCancellationRequested ? "caller_cancelled" : "deadline_exceeded");
            results.Add(new(chunk.Id, result));
            if (result.Status != "completed") return Incomplete(result.Provenance.Error ?? "block_failed");
        }
        return new("completed", prepared.Chunks.Count, results.AsReadOnly(), 0, null);

        // A failed attempted block remains visible; all later blocks are explicitly unprocessed.
        BoundedExtractionResult Incomplete(string error) =>
            new("partial", prepared.Chunks.Count, results.AsReadOnly(), prepared.Chunks.Count - results.Count, error);
    }
}

/// <summary>A host-created source chunk ID and the independent one-shot result for that chunk.</summary>
public sealed record ExtractionBlock(string ChunkId, MiniAssistantResult Result);

/// <summary>
/// Completed means every block returned an accepted receipt, not that semantic completeness is proven.
/// Partial preserves attempted-block receipts and counts later unprocessed blocks. Rejected performs no model work.
/// </summary>
public sealed record BoundedExtractionResult(string Status, int TotalBlocks,
    IReadOnlyList<ExtractionBlock> Blocks, int UnprocessedBlocks, string? Error, ContextOmission? Omission = null);

namespace SmallYuki.Mcp;

/// <summary>Bounds waits without treating cancellation as proof that a child or model stopped.</summary>
internal static class McpWorkflowAwait
{
    /// <summary>Observes late faults and ignores late results after the caller's deadline.</summary>
    /// <param name="pending">An already started dependency operation.</param>
    /// <param name="token">Whole-workflow cancellation.</param>
    /// <returns>The dependency result only while the workflow is still active.</returns>
    internal static async Task<T> ResultAsync<T>(Task<T> pending, CancellationToken token)
    {
        _ = pending.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        var result = await pending.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        return result;
    }
}

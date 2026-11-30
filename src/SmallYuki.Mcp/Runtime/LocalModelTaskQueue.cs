using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;

namespace SmallYuki.Mcp;

public sealed class LocalModelTaskQueue(YukiOptions options) : BackgroundService
{
    private readonly Channel<QueuedSummary> _queue = Channel.CreateBounded<QueuedSummary>(new BoundedChannelOptions(options.QueueLimit)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false
    });
    private readonly ConcurrentDictionary<string, QueuedTaskResult> _results = new(StringComparer.Ordinal);
    private int _waiting;
    private int _active;

    public TaskQueueStatus Status => new(Volatile.Read(ref _waiting), Volatile.Read(ref _active), options.QueueLimit);

    public QueuedTaskResult EnqueueSummary(Func<CancellationToken, Task<SummaryResult>> execute)
    {
        var result = new QueuedTaskResult(Guid.NewGuid().ToString("N"), "queued", null, null);
        _results[result.Id] = result;
        Interlocked.Increment(ref _waiting);
        if (!_queue.Writer.TryWrite(new QueuedSummary(result.Id, execute)))
        {
            Interlocked.Decrement(ref _waiting);
            _results.TryRemove(result.Id, out _);
            throw new InvalidOperationException($"The background task queue is full (limit: {options.QueueLimit}).");
        }

        return result;
    }

    public QueuedTaskResult Get(string id)
    {
        if (_results.TryGetValue(id, out var result))
        {
            return result;
        }

        throw new KeyNotFoundException("Queued task was not found.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var task in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            Interlocked.Decrement(ref _waiting);
            Interlocked.Increment(ref _active);
            _results[task.Id] = new QueuedTaskResult(task.Id, "running", null, null);
            try
            {
                await CompleteAsync(task, stoppingToken);
            }
            catch (Exception)
            {
                MarkFailed(task.Id);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    private async Task CompleteAsync(QueuedSummary task, CancellationToken cancellationToken)
    {
        var summary = await task.Execute(cancellationToken);
        _results[task.Id] = new QueuedTaskResult(task.Id, "completed", summary.Summary, null);
    }

    private void MarkFailed(string id) =>
        _results[id] = new QueuedTaskResult(id, "failed", null, "The queued task did not complete.");

    private sealed record QueuedSummary(string Id, Func<CancellationToken, Task<SummaryResult>> Execute);
}

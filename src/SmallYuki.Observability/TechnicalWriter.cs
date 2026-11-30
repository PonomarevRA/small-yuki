using System.Threading.Channels;

namespace SmallYuki.Observability;

/// <summary>Nonblocking producer queue. Serialization, cross-process coordination and fsync run only on its worker.</summary>
internal sealed class TechnicalWriter : IAsyncDisposable
{
    private const int EventBudget = 16384;
    private readonly Channel<TechnicalLogEvent> _queue;
    private readonly TechnicalLogJournal _store;
    private readonly TechnicalLogOptions _options;
    private readonly Task _worker;
    private long _queuedBytes;
    private int _queuedItems;
    private long _dropped;
    private string? _error;
    private long _reportedDropped;
    public Task Completion => _worker;
    internal object CommitGate { get; } = new();
    internal long UnreportedDropped => Math.Max(0, Interlocked.Read(ref _dropped) - Interlocked.Read(ref _reportedDropped));
    public TechnicalLogHealth Health => new(_error is null ? "ok" : "degraded", Interlocked.Read(ref _dropped),
        Volatile.Read(ref _queuedItems), Interlocked.Read(ref _queuedBytes), _error);

    public TechnicalWriter(TechnicalLogJournal store, TechnicalLogOptions options)
    {
        _store = store;
        _options = options;
        _queue = Channel.CreateBounded<TechnicalLogEvent>(new BoundedChannelOptions(options.QueueCapacity) { SingleReader = true, AllowSynchronousContinuations = false, FullMode = BoundedChannelFullMode.Wait });
        _worker = Task.Run(WriteAsync);
    }

    /// <summary>Reserves a conservative event byte budget and drops immediately rather than delaying a memory operation.</summary>
    public bool TryAppend(TechnicalLogEvent value)
    {
        if (!Valid(value)) { Interlocked.Increment(ref _dropped); return false; }
        if (Interlocked.Add(ref _queuedBytes, EventBudget) > _options.QueueMaxBytes)
        { Interlocked.Add(ref _queuedBytes, -EventBudget); Interlocked.Increment(ref _dropped); return false; }
        Interlocked.Increment(ref _queuedItems);
        if (_queue.Writer.TryWrite(value)) return true;
        Interlocked.Decrement(ref _queuedItems);
        Interlocked.Add(ref _queuedBytes, -EventBudget);
        Interlocked.Increment(ref _dropped);
        return false;
    }

    /// <summary>Only the metadata producer shape is accepted, making the fixed byte reservation a conservative bound.</summary>
    private static bool Valid(TechnicalLogEvent e) => e.Application == "small-yuki" && e.EventId.Length <= 32 &&
        e.SessionId is { Length: <= 32 } && e.OperationId is { Length: <= 32 } && e.Message.Length <= 128 &&
        e.Category == "SmallYuki.Operations" && e.Exception is null && e.Properties.Count == 0 &&
        e.Level is "INFO" or "WARN" or "ERROR";

    /// <summary>Starts the batch deadline with the first item; there are no idle flushes or file reads.</summary>
    private async Task WriteAsync()
    {
        var maximum = Math.Max(1, Math.Min(_options.BatchBytes, (int)Math.Min(int.MaxValue, (_options.MaxSizeBytes - 16384) / 4)) / EventBudget);
        while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            var batch = new List<TechnicalLogEvent>(maximum);
            using var deadline = new CancellationTokenSource(_options.BatchDelayMs);
            while (batch.Count < maximum)
            {
                if (_queue.Reader.TryRead(out var value))
                {
                    Interlocked.Decrement(ref _queuedItems);
                    Interlocked.Add(ref _queuedBytes, -EventBudget);
                    batch.Add(value);
                    continue;
                }
                try { if (!await _queue.Reader.WaitToReadAsync(deadline.Token).ConfigureAwait(false)) break; }
                catch (OperationCanceledException) { break; }
            }
            lock (CommitGate)
            {
                try { var dropped = Interlocked.Read(ref _dropped); _store.Append(batch, dropped - _reportedDropped); _reportedDropped = dropped; _error = null; }
                catch (Exception error)
                {
                    // Publish write failure and unreported loss atomically with the durable head.
                    _error = error is InvalidOperationException ? "configuration_mismatch" : "write_failed";
                    Interlocked.Add(ref _dropped, batch.Count);
                }
            }
        }
    }

    /// <summary>Completes a bounded graceful drain. A blocked filesystem does not hold application shutdown indefinitely.</summary>
    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        try { await _worker.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { _error = "shutdown_timeout"; }
    }
}

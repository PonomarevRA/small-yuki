namespace SmallYuki.Control.Features.Chats;

/// <summary>
/// Serializes end-to-end requests for one normal chat. The model admission gate is process-wide, but that alone
/// cannot make a second request wait for the first request to append its history before selecting a transcript.
/// </summary>
public sealed class ChatRequestSequencer
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _gates = new(StringComparer.Ordinal);

    /// <summary>
    /// Enters the stable chat-specific lane; unrelated chats remain independent and cancelled admission releases its reference.
    /// </summary>
    /// <param name="chatId">Nonempty immutable transcript identity.</param>
    /// <param name="cancellationToken">Cancels waiting without releasing another request's lease.</param>
    /// <returns>An idempotent async lease owned by the admitted request.</returns>
    public async Task<IAsyncDisposable> EnterAsync(string chatId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chatId);
        Entry entry;
        // Reference acquisition and final removal share a lock. A detached gate must never be handed to a new caller.
        lock (_sync)
        {
            if (!_gates.TryGetValue(chatId, out entry!)) _gates.Add(chatId, entry = new Entry());
            entry.References++;
        }

        try
        {
            await entry.Gate.WaitAsync(cancellationToken);
            return new Lease(this, chatId, entry);
        }
        catch
        {
            ReleaseReference(chatId, entry);
            throw;
        }
    }

    /// <summary>
    /// Removes an unused lane atomically with reference acquisition; no live caller can retain a detached gate.
    /// </summary>
    /// <param name="chatId">The same identity used when the entry was acquired.</param>
    /// <param name="entry">One counted reference to release after completion or cancelled admission.</param>
    private void ReleaseReference(string chatId, Entry entry)
    {
        lock (_sync)
        {
            if (--entry.References == 0) _gates.Remove(chatId);
        }
    }

    private sealed class Lease(ChatRequestSequencer owner, string chatId, Entry entry) : IAsyncDisposable
    {
        private int _disposed;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
            entry.Gate.Release();
            owner.ReleaseReference(chatId, entry);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int References;
    }
}

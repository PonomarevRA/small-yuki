using System.Collections.Concurrent;

namespace SmallYuki.Control.Features.Chats;

/// <summary>
/// Serializes end-to-end requests for one normal chat. The model admission gate is process-wide, but that alone
/// cannot make a second request wait for the first request to append its history before selecting a transcript.
/// </summary>
public sealed class ChatRequestSequencer
{
    private readonly ConcurrentDictionary<string, Entry> _gates = new(StringComparer.Ordinal);

    /// <summary>Enters the stable chat-specific lane; unrelated chats remain independent.</summary>
    public async Task<IAsyncDisposable> EnterAsync(string chatId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chatId);
        Entry entry;
        while (true)
        {
            entry = _gates.GetOrAdd(chatId, static _ => new Entry());
            Interlocked.Increment(ref entry.References);
            if (_gates.TryGetValue(chatId, out var current) && ReferenceEquals(entry, current)) break;
            ReleaseReference(chatId, entry);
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

    private void ReleaseReference(string chatId, Entry entry)
    {
        if (Interlocked.Decrement(ref entry.References) == 0)
        {
            _gates.TryRemove(new KeyValuePair<string, Entry>(chatId, entry));
        }
    }

    private sealed class Lease(ChatRequestSequencer owner, string chatId, Entry entry) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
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

using System.Text.Json;

namespace SmallYuki.Mcp;

public sealed class InteractionHistoryStore(YukiOptions options)
{
    private const int InputLimit = 4_000;
    // Four 2k-token final segments are retained across app restarts without turning normal chat history into model context.
    private const int OutputLimit = 48_000;
    private readonly string _path = Path.Combine(options.DataPath, "history.jsonl");
    private readonly string _writeLockPath = Path.Combine(options.DataPath, "history.jsonl.lock");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private static readonly byte[] NewLine = [(byte)'\n'];

    /// <summary>Appends an interaction durably, coordinating concurrent Control, MCP, and ACP processes.</summary>
    public async Task AppendAsync(
        string operation,
        string input,
        string output,
        CancellationToken cancellationToken,
        bool outputMayBeTruncated = false,
        string? chatId = null,
        ResponseTruncation? outputTruncation = null,
        IReadOnlyList<ChatAttachment>? attachments = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var boundedInput = Bound(input, InputLimit);
        var boundedOutput = Bound(output, OutputLimit);
        var truncation = outputTruncation ?? (boundedOutput.WasTruncated
            ? ResponseTruncation.ForHistoryStorage(boundedOutput.OriginalLength)
            : outputMayBeTruncated ? ResponseTruncation.ForGenerationLimit(null) : null);
        var entry = new InteractionHistoryEntry(
            DateTimeOffset.UtcNow,
            operation,
            boundedInput.Value,
            boundedOutput.Value,
            boundedInput.WasTruncated,
            outputMayBeTruncated || boundedOutput.WasTruncated,
            boundedInput.OriginalLength,
            boundedOutput.OriginalLength,
            NormalizeChatId(chatId),
            truncation,
            attachments is { Count: > 0 } ? attachments.ToArray() : null);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var writeLease = await AcquireWriteLeaseAsync(cancellationToken);
            await using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, useAsync: true);
            await JsonSerializer.SerializeAsync(stream, entry, SerializerOptions, cancellationToken);
            await stream.WriteAsync(NewLine, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<InteractionHistoryEntry>> ReadRecentAsync(int limit, CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var entries = new List<InteractionHistoryEntry>();
            using var reader = File.OpenText(_path);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<InteractionHistoryEntry>(line, SerializerOptions);
                    if (entry is not null)
                    {
                        entries.Add(entry);
                    }
                }
                catch (JsonException)
                {
                    // Keep recoverable history readable if a previous process stopped during a write.
                }
            }

            return entries.TakeLast(Math.Clamp(limit, 1, 100)).Reverse().ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads only one normal UI chat. Legacy chat entries without an id remain available as <c>legacy</c>.</summary>
    public async Task<IReadOnlyList<InteractionHistoryEntry>> ReadChatAsync(string chatId, int limit, CancellationToken cancellationToken)
    {
        var normalizedChatId = NormalizeChatId(chatId) ?? throw new ArgumentException("Chat id is required.", nameof(chatId));
        var entries = await ReadAllAsync(cancellationToken);
        return entries
            .Where(entry => entry.Operation == "chat" && string.Equals(NormalizeChatId(entry.ChatId) ?? ChatSessionStore.LegacyChatId, normalizedChatId, StringComparison.Ordinal))
            .TakeLast(Math.Clamp(limit, 1, 100))
            .ToArray();
    }

    /// <summary>Removes only normal-chat entries for one selected id; other operations and stores remain untouched.</summary>
    public async Task<int> DeleteChatAsync(string chatId, CancellationToken cancellationToken)
    {
        var normalizedChatId = NormalizeChatId(chatId) ?? throw new ArgumentException("Chat id is required.", nameof(chatId));
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var writeLease = await AcquireWriteLeaseAsync(cancellationToken);
            var entries = await ReadAllNoLockAsync(cancellationToken);
            var retained = entries.Where(entry =>
                entry.Operation != "chat" ||
                !string.Equals(NormalizeChatId(entry.ChatId) ?? ChatSessionStore.LegacyChatId, normalizedChatId, StringComparison.Ordinal)).ToArray();
            var removed = entries.Count - retained.Length;
            if (removed == 0)
            {
                return 0;
            }

            var temporaryPath = _path + ".tmp";
            await using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                foreach (var entry in retained)
                {
                    await JsonSerializer.SerializeAsync(stream, entry, SerializerOptions, cancellationToken);
                    await stream.WriteAsync(NewLine, cancellationToken);
                }

                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, _path, overwrite: true);
            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<FileStream> AcquireWriteLeaseAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return new FileStream(_writeLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.Asynchronous);
            }
            catch (IOException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken);
            }
        }
    }

    private async Task<IReadOnlyList<InteractionHistoryEntry>> ReadAllAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadAllNoLockAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<InteractionHistoryEntry>> ReadAllNoLockAsync(CancellationToken cancellationToken)
    {
        var entries = new List<InteractionHistoryEntry>();
        if (!File.Exists(_path))
        {
            return entries;
        }

        using var reader = File.OpenText(_path);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            try
            {
                var entry = JsonSerializer.Deserialize<InteractionHistoryEntry>(line, SerializerOptions);
                if (entry is not null)
                {
                    entries.Add(entry);
                }
            }
            catch (JsonException)
            {
                // Keep recoverable history readable if a previous process stopped during a write.
            }
        }

        return entries;
    }

    private static BoundedText Bound(string value, int limit) =>
        value.Length <= limit
            ? new BoundedText(value, false, value.Length)
            : new BoundedText(value[..limit] + "…", true, value.Length);

    private static string? NormalizeChatId(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record BoundedText(string Value, bool WasTruncated, int OriginalLength);
}

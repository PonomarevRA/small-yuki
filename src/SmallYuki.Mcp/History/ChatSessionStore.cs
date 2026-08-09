using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Stores the small metadata index for normal UI chats outside the app bundle. Conversation bodies stay in the
/// existing bounded history log so deleting a chat can target only its <c>chat</c> records.
/// </summary>
public sealed class ChatSessionStore(YukiOptions options)
{
    public const string LegacyChatId = "legacy";
    private const int TitleLimit = 80;
    private readonly string _path = Path.Combine(options.DataPath, "normal-chats.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Lists active normal chats, newest activity first. A legacy entry is synthesized only when requested.</summary>
    public async Task<IReadOnlyList<LocalChatSession>> ListAsync(CancellationToken cancellationToken)
    {
        var sessions = await ReadAsync(cancellationToken);
        return sessions.OrderByDescending(session => session.UpdatedAt).ToArray();
    }

    /// <summary>Creates a new empty normal chat without touching projects, LanceDB, or model history.</summary>
    public async Task<LocalChatSession> CreateAsync(string? title, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var sessions = await ReadNoLockAsync(cancellationToken);
            var now = DateTimeOffset.UtcNow;
            var session = new LocalChatSession(Guid.NewGuid().ToString("N"), NormalizeTitle(title), now, now);
            sessions.Add(session);
            await SaveNoLockAsync(sessions, cancellationToken);
            return session;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Gets a session by id. The stable legacy id represents pre-session normal chat records.</summary>
    public async Task<LocalChatSession?> FindAsync(string chatId, CancellationToken cancellationToken)
    {
        var normalized = RequireId(chatId);
        var sessions = await ReadAsync(cancellationToken);
        var found = sessions.SingleOrDefault(session => string.Equals(session.Id, normalized, StringComparison.Ordinal));
        return found ?? (normalized == LegacyChatId ? CreateLegacySession() : null);
    }

    /// <summary>Updates title and activity after a successful normal-chat request.</summary>
    public async Task<LocalChatSession?> TouchAsync(string chatId, string? firstMessage, CancellationToken cancellationToken)
    {
        var normalized = RequireId(chatId);
        if (normalized == LegacyChatId)
        {
            return CreateLegacySession();
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var sessions = await ReadNoLockAsync(cancellationToken);
            var index = sessions.FindIndex(session => string.Equals(session.Id, normalized, StringComparison.Ordinal));
            if (index < 0)
            {
                return null;
            }

            var current = sessions[index];
            var title = current.Title == "Новый чат" && !string.IsNullOrWhiteSpace(firstMessage)
                ? NormalizeTitle(firstMessage)
                : current.Title;
            var updated = current with { Title = title, UpdatedAt = DateTimeOffset.UtcNow };
            sessions[index] = updated;
            await SaveNoLockAsync(sessions, cancellationToken);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes only the selected normal-chat metadata; its transcript is removed by the caller explicitly.</summary>
    public async Task<bool> DeleteAsync(string chatId, CancellationToken cancellationToken)
    {
        var normalized = RequireId(chatId);
        if (normalized == LegacyChatId)
        {
            return true;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var sessions = await ReadNoLockAsync(cancellationToken);
            var removed = sessions.RemoveAll(session => string.Equals(session.Id, normalized, StringComparison.Ordinal));
            if (removed > 0)
            {
                await SaveNoLockAsync(sessions, cancellationToken);
            }

            return removed > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<LocalChatSession>> ReadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadNoLockAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<LocalChatSession>> ReadNoLockAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        await using var stream = File.OpenRead(_path);
        var persisted = await JsonSerializer.DeserializeAsync<PersistedSessions>(stream, SerializerOptions, cancellationToken);
        return (persisted?.Sessions ?? []).Where(IsValid).ToList();
    }

    private async Task SaveNoLockAsync(IReadOnlyList<LocalChatSession> sessions, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporaryPath = _path + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(new PersistedSessions(sessions), SerializerOptions), cancellationToken);
        File.Move(temporaryPath, _path, overwrite: true);
    }

    private static bool IsValid(LocalChatSession item) =>
        !string.IsNullOrWhiteSpace(item.Id) && !string.IsNullOrWhiteSpace(item.Title);

    private static string RequireId(string? chatId)
    {
        if (string.IsNullOrWhiteSpace(chatId) || chatId.Length > 80 || chatId.Any(character => !char.IsLetterOrDigit(character) && character != '-'))
        {
            throw new ArgumentException("Chat id is invalid.", nameof(chatId));
        }

        return chatId;
    }

    private static string NormalizeTitle(string? title)
    {
        var compact = string.Join(' ', (title ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (compact.Length == 0)
        {
            return "Новый чат";
        }

        return compact.Length <= TitleLimit ? compact : compact[..TitleLimit] + "…";
    }

    private static LocalChatSession CreateLegacySession()
    {
        var epoch = DateTimeOffset.UnixEpoch;
        return new LocalChatSession(LegacyChatId, "Предыдущая история", epoch, epoch);
    }

    private sealed record PersistedSessions(IReadOnlyList<LocalChatSession>? Sessions);
}

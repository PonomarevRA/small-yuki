using System.Text.Json;
using System.Text;

namespace SmallYuki.Mcp;

public sealed class InteractionHistoryStore(YukiOptions options)
{
    private const int InputLimit = 4_000;
    // Keep long assembled answers across restarts; only the separate context builder decides what is replayed.
    private const int OutputLimit = 262_144;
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
        IReadOnlyList<ChatAttachment>? attachments = null,
        InteractionProcessHistory? process = null,
        IconGeneration? icons = null)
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
            attachments is { Count: > 0 } ? attachments.ToArray() : null,
            NormalizeProcess(process),
            NormalizeIcons(icons));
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

    /// <summary>
    /// Reads up to 100 latest valid records newest first without materializing the archive.
    /// </summary>
    /// <param name="limit">Requested records, clamped to 1–100.</param>
    /// <param name="cancellationToken">Cancels disk reading and gate admission.</param>
    /// <returns>Recent recoverable entries in reverse journal order.</returns>
    public Task<IReadOnlyList<InteractionHistoryEntry>> ReadRecentAsync(int limit, CancellationToken cancellationToken) =>
        ReadTailAsync(null, limit, cancellationToken);

    /// <summary>
    /// Reads one UI chat chronologically; legacy records without an ID remain in the legacy chat.
    /// </summary>
    /// <param name="chatId">Nonempty stable chat identity; other operations and chats are excluded.</param>
    /// <param name="limit">Requested latest chat records, clamped to 1–100.</param>
    /// <param name="cancellationToken">Cancels scanning, including sparse chats.</param>
    /// <returns>Selected records oldest first, preserving the existing transcript contract.</returns>
    public async Task<IReadOnlyList<InteractionHistoryEntry>> ReadChatAsync(string chatId, int limit, CancellationToken cancellationToken)
    {
        var id = NormalizeChatId(chatId) ?? throw new ArgumentException("Chat id is required.", nameof(chatId));
        var entries = (await ReadTailAsync(id, limit, cancellationToken)).ToArray();
        Array.Reverse(entries);
        return entries;
    }

    /// <summary>
    /// Stops at the requested number of matching valid rows; no cache can hide another host's append or replacement.
    /// </summary>
    /// <param name="chatId">Selected normal-chat identity, or null for all operation kinds.</param>
    /// <param name="limit">Requested rows, clamped to 1–100.</param>
    /// <param name="token">Cancels both admission and scanning.</param>
    /// <returns>Newest matching rows first; malformed rows are skipped without losing earlier valid entries.</returns>
    private async Task<IReadOnlyList<InteractionHistoryEntry>> ReadTailAsync(string? chatId, int limit, CancellationToken token)
    {
        var entries = new List<InteractionHistoryEntry>(Math.Clamp(limit, 1, 100));
        await _gate.WaitAsync(token);
        try
        {
            if (!File.Exists(_path)) return entries;
            await foreach (var line in JournalTailReader.ReadNewestAsync(_path, token))
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<InteractionHistoryEntry>(line.Span, SerializerOptions);
                    if (entry is null) continue;
                    if (chatId is not null && (entry.Operation != "chat" ||
                        !string.Equals(NormalizeChatId(entry.ChatId) ?? ChatSessionStore.LegacyChatId, chatId, StringComparison.Ordinal))) continue;
                    entries.Add(entry);
                    if (entries.Count == Math.Clamp(limit, 1, 100)) break;
                }
                catch (JsonException) { /* A stopped writer or malformed row cannot hide earlier valid records. */ }
            }
            return entries;
        }
        finally { _gate.Release(); }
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

    private static InteractionProcessHistory? NormalizeProcess(InteractionProcessHistory? process)
    {
        if (process is null || !string.Equals(process.FormatId, "interaction-process/v1", StringComparison.Ordinal)) return null;
        var stages = process.Stages
            .Where(stage => !string.IsNullOrWhiteSpace(stage.Id))
            .Select(stage => new InteractionProcessStage(stage.Id.Trim(), SafeLabel(stage.Id), SafeStatus(stage.Status)))
            .Take(24).ToArray();
        var artifacts = process.Artifacts
            .Where(artifact => !string.IsNullOrWhiteSpace(artifact.Id) && !string.IsNullOrWhiteSpace(artifact.StageId) && stages.Any(stage => stage.Id == artifact.StageId))
            .Select(artifact => new InteractionProcessArtifact(artifact.Id.Trim(), SafeKind(artifact.Kind), SafeArtifactLabel(artifact.Kind), SafeArtifactStatus(artifact.Status), artifact.StageId!.Trim()))
            .Take(48).ToArray();
        var subtasks = (process.Subtasks ?? [])
            .Where(subtask => !string.IsNullOrWhiteSpace(subtask.Id) && stages.Any(stage => stage.Id == subtask.StageId))
            .Select(subtask => new InteractionProcessSubtask(subtask.Id.Trim(), SafeSubtaskLabel(subtask.Id, subtask.StageId), SafeStatus(subtask.Status), subtask.StageId.Trim()))
            .Take(48).ToArray();
        return new InteractionProcessHistory("interaction-process/v1", SafeProcessStatus(process.Status), stages,
            new InteractionProcessCoverage(Math.Max(0, process.Coverage.Planned), Math.Max(0, process.Coverage.Completed), Math.Max(0, process.Coverage.Omitted)), artifacts,
            process.StartedAt, process.CompletedAt, subtasks.Length > 0 ? subtasks : null);
    }

    private static InteractionHistoryIconGeneration? NormalizeIcons(IconGeneration? icons)
    {
        if (icons?.Variants is not { Count: >= 2 and <= 3 }) return null;
        var variants = new List<InteractionHistoryIconVariant>(icons.Variants.Count);
        foreach (var variant in icons.Variants)
        {
            if (!TryNormalizeIconSvg(variant.PreviewDataUri, out var svg)) return null;
            variants.Add(new InteractionHistoryIconVariant(variant.Id, variant.Title, svg, variant.QualityScore, variant.QualityNote, NormalizeIconProvenance(variant.Provenance)));
        }
        return new InteractionHistoryIconGeneration(variants, icons.ProfileId);
    }

    private static bool TryNormalizeIconSvg(string? dataUri, out string svg)
    {
        svg = string.Empty;
        const string prefix = "data:image/svg+xml;base64,";
        if (string.IsNullOrWhiteSpace(dataUri) || !dataUri.StartsWith(prefix, StringComparison.Ordinal) || dataUri.Length > 80_000) return false;
        try { svg = IconGenerationService.NormalizeSvg(Encoding.UTF8.GetString(Convert.FromBase64String(dataUri[prefix.Length..]))); return true; }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.Xml.XmlException) { svg = string.Empty; return false; }
    }

    private static string? NormalizeIconProvenance(string? provenance) => provenance switch { "host-template" or "model-basic" or "model-strict" => provenance, _ => null };

    private static string SafeLabel(string id) => id switch
    {
        "scope" => "Задача", "decomposition" => "Планирование", "scout" => "Исследование", "architect" => "Архитектура",
        "developer" => "Разработка", "ui-designer" => "Интерфейс", "qa" => "Проверка качества", "critic" => "Итоговая проверка", "response" => "Ответ",
        _ => "Часть"
    };
    private static string SafeStatus(string? value) => value?.Trim().ToLowerInvariant() is "pending" or "running" or "complete" or "partial" or "omitted" or "failed" ? value.Trim().ToLowerInvariant() : "failed";
    private static string SafeProcessStatus(string? value) => value?.Trim().ToLowerInvariant() is "complete" or "partial" or "failed" ? value.Trim().ToLowerInvariant() : "failed";
    private static string SafeKind(string? value) => value?.Trim().ToLowerInvariant() is "decomposition" or "stage-result" or "final-response" or "svg-variant" ? value.Trim().ToLowerInvariant() : "stage-result";
    private static string SafeArtifactLabel(string? kind) => kind?.Trim().ToLowerInvariant() switch { "decomposition" => "Декомпозиция", "final-response" => "Ответ", "svg-variant" => "SVG-вариант", _ => "Результат этапа" };
    private static string SafeArtifactStatus(string? value) => value?.Trim().ToLowerInvariant() is "available" ? "available" : "pending";
    private static string SafeSubtaskLabel(string? id, string? stageId) => id?.StartsWith("icon-", StringComparison.Ordinal) == true ? "SVG-вариант" : SafeLabel(stageId ?? string.Empty);

    private sealed record BoundedText(string Value, bool WasTruncated, int OriginalLength);
}

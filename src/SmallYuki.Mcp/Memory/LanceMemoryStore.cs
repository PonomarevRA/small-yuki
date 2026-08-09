using Apache.Arrow;
using lancedb;
using LanceTable = lancedb.Table;
using System.Globalization;
using System.Text.Json;

namespace SmallYuki.Mcp;

public sealed class LanceMemoryStore(YukiOptions options) : IAsyncDisposable
{
    private const string TableName = "memory_items";
    private const string SourceDateColumn = "source_date";
    private readonly Connection _connection = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LanceTable? _table;
    private Schema? _schema;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(options.DataPath);
        await _connection.Connect(options.DataPath);

        var tableNames = await _connection.TableNames();
        if (tableNames.Contains(TableName, StringComparer.Ordinal))
        {
            _table = await _connection.OpenTable(TableName);
            _schema = await _table.Schema();
            await EnsureSourceDateColumnAsync();
            return;
        }

        _schema = MemoryStorageSchema.Create();

        _table = await _connection.CreateEmptyTable(TableName, new CreateTableOptions { Schema = _schema });
        // LanceDB 2.5 does not support composite full-text indexes. Keep one supported content index and make
        // the query below target that exact column rather than implying a relevance model the store cannot supply.
        await _table.CreateIndex(new[] { "content" }, new FtsIndex());
    }

    public async Task<MemoryItem> RememberAsync(MemoryWrite input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(_table);
        ArgumentNullException.ThrowIfNull(_schema);
        cancellationToken.ThrowIfCancellationRequested();

        var content = TextLimits.Require(input.Content, nameof(input.Content), TextLimits.SummaryMaximum);
        var item = new MemoryItem(
            Guid.NewGuid().ToString("N"),
            options.ProjectId,
            input.Kind,
            TextLimits.Require(input.Title, nameof(input.Title), 300),
            content,
            input.Tags ?? [],
            input.Source,
            DateTimeOffset.UtcNow,
            Fingerprint: MemoryRecordBatchFactory.ContentFingerprint(content));

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await _table.Add(MemoryRecordBatchFactory.Create(_schema, item));
            return item;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Stores only caller-supplied knowledge and returns the prior item when this project already has the same
    /// normalized content fingerprint. It never reads a file, URL, or any other source named by the caller.
    /// </summary>
    public async Task<KnowledgeImportResult> ImportKnowledgeAsync(KnowledgeImport input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(_table);
        ArgumentNullException.ThrowIfNull(_schema);
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();

        var title = TextLimits.Require(input.Title, nameof(input.Title), 300);
        var content = NormalizeContent(input.Content);
        var source = TextLimits.Require(input.SourceLabel, nameof(input.SourceLabel), 300);
        if (input.SourceDate == DateOnly.MinValue)
        {
            throw new ArgumentException("sourceDate must be supplied as an ISO calendar date.", nameof(input));
        }

        var tags = NormalizeTags(input.Tags);
        var fingerprint = MemoryRecordBatchFactory.ContentFingerprint(content);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var existing = await _table.Query()
                .Where($"project_id = '{EscapeSql(options.ProjectId)}' AND content_hash = '{fingerprint}'")
                .Limit(1)
                .ToList();
            if (existing.Count > 0)
            {
                return new KnowledgeImportResult(ToMemoryItem(existing[0]), Inserted: false);
            }

            var item = new MemoryItem(
                Guid.NewGuid().ToString("N"),
                options.ProjectId,
                "knowledge",
                title,
                content,
                tags,
                source,
                DateTimeOffset.UtcNow,
                input.SourceDate,
                fingerprint);
            await _table.Add(MemoryRecordBatchFactory.Create(_schema, item));
            return new KnowledgeImportResult(item, Inserted: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<MemorySearchHit>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(_table);
        cancellationToken.ThrowIfCancellationRequested();
        query = TextLimits.Require(query, nameof(query), TextLimits.SearchMaximum);

        var results = await _table.Query()
            .NearestToText(query, new[] { "content" })
            .Where($"project_id = '{EscapeSql(options.ProjectId)}'")
            .Limit(Math.Clamp(limit, 1, 5))
            .ToList();

        return results.Select(row => new MemorySearchHit(
            Convert.ToString(row["id"]) ?? string.Empty,
            Convert.ToString(row["title"]) ?? string.Empty,
            TrimForResult(Convert.ToString(row["content"]) ?? string.Empty),
            Convert.ToString(row["source"]),
            null)).ToList();
    }

    public async Task<long> CountAsync(CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(_table);
        cancellationToken.ThrowIfCancellationRequested();
        return await _table.CountRows($"project_id = '{EscapeSql(options.ProjectId)}'");
    }

    private static string EscapeSql(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static string TrimForResult(string content) => content.Length <= 1200 ? content : content[..1200] + "…";

    private async Task EnsureSourceDateColumnAsync()
    {
        ArgumentNullException.ThrowIfNull(_table);
        ArgumentNullException.ThrowIfNull(_schema);
        if (_schema.FieldsList.Any(field => string.Equals(field.Name, SourceDateColumn, StringComparison.Ordinal)))
        {
            return;
        }

        // Existing note stores predate provenance. A nullable, deterministic SQL expression preserves them while
        // making the new field available before any import batch is written.
        await _table.AddColumns(new Dictionary<string, string> { [SourceDateColumn] = "CAST(NULL AS STRING)" });
        _schema = await _table.Schema();
    }

    private static string NormalizeContent(string content) =>
        TextLimits.Require(content, nameof(content), TextLimits.SummaryMaximum).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string[] NormalizeTags(string[]? tags)
    {
        var normalized = (tags ?? [])
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(tag => tag, StringComparer.Ordinal)
            .ToArray();
        if (normalized.Length > 20 || normalized.Any(tag => tag.Length > 80))
        {
            throw new ArgumentException("tags may contain at most 20 values of up to 80 characters.", nameof(tags));
        }

        return normalized;
    }

    private static MemoryItem ToMemoryItem(IReadOnlyDictionary<string, object?> row)
    {
        var content = Convert.ToString(row["content"]) ?? string.Empty;
        var fingerprint = Convert.ToString(row["content_hash"]) ?? MemoryRecordBatchFactory.ContentFingerprint(content);
        var sourceDateText = row.TryGetValue(SourceDateColumn, out var sourceDateValue) ? Convert.ToString(sourceDateValue) : null;
        DateOnly? sourceDate = DateOnly.TryParseExact(sourceDateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate)
            ? parsedDate
            : null;
        var createdAtText = Convert.ToString(row["created_at"]);
        var createdAt = DateTimeOffset.TryParse(createdAtText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedCreatedAt)
            ? parsedCreatedAt
            : DateTimeOffset.MinValue;
        var tags = ParseTags(Convert.ToString(row["tags_json"]));

        return new MemoryItem(
            Convert.ToString(row["id"]) ?? string.Empty,
            Convert.ToString(row["project_id"]) ?? string.Empty,
            Convert.ToString(row["kind"]) ?? string.Empty,
            Convert.ToString(row["title"]) ?? string.Empty,
            content,
            tags,
            Convert.ToString(row["source"]),
            createdAt,
            sourceDate,
            fingerprint);
    }

    private static string[] ParseTags(string? tagsJson)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(tagsJson ?? "[]") ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public ValueTask DisposeAsync()
    {
        _table?.Dispose();
        _connection.Dispose();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}

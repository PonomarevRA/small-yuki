using Apache.Arrow;
using Apache.Arrow.Arrays;
using Apache.Arrow.Types;
using lancedb;
using LanceTable = lancedb.Table;
using System.Globalization;

namespace SmallYuki.Mcp;

/// <summary>Separate small LanceDB table for explicitly saved wellbeing artifacts; it never stores chat/model output.</summary>
public sealed class LanceWellbeingArtifactStore(YukiOptions options) : IAsyncDisposable
{
    private const string TableName = "wellbeing_artifacts";
    private readonly Connection _connection = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LanceTable? _table;
    private Schema? _schema;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(options.DataPath);
        await _connection.Connect(options.DataPath);
        if ((await _connection.TableNames()).Contains(TableName, StringComparer.Ordinal))
        {
            _table = await _connection.OpenTable(TableName);
            _schema = await _table.Schema();
            return;
        }

        _schema = new Schema.Builder().Field(new Field("id", StringType.Default, false)).Field(new Field("project_id", StringType.Default, false)).Field(new Field("mode", StringType.Default, false)).Field(new Field("title", StringType.Default, false)).Field(new Field("note", StringType.Default, false)).Field(new Field("created_at", StringType.Default, false)).Build();
        _table = await _connection.CreateEmptyTable(TableName, new CreateTableOptions { Schema = _schema });
    }

    public async Task<WellbeingArtifact> SaveAsync(WellbeingArtifactWrite input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(_table);
        ArgumentNullException.ThrowIfNull(_schema);
        ArgumentNullException.ThrowIfNull(input);
        var title = TextLimits.Require(input.Title, nameof(input.Title), 120);
        var note = TextLimits.Require(input.Note, nameof(input.Note), 600);
        WellbeingConversationService.EnsureSafeToSave(note);
        var artifact = new WellbeingArtifact(Guid.NewGuid().ToString("N"), options.ProjectId, input.Mode, title, note, DateTimeOffset.UtcNow);
        await _gate.WaitAsync(cancellationToken);
        try { await _table.Add(CreateBatch(_schema, artifact)); return artifact; }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<WellbeingArtifact>> ListAsync(int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(_table);
        var rows = await _table.Query().Where($"project_id = '{EscapeSql(options.ProjectId)}'").Limit(Math.Clamp(limit, 1, 50)).ToList();
        return rows.Select(ToArtifact).OrderByDescending(item => item.CreatedAt).ToArray();
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(_table);
        var safeId = TextLimits.Require(id, nameof(id), 64);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var where = $"project_id = '{EscapeSql(options.ProjectId)}' AND id = '{EscapeSql(safeId)}'";
            if ((await _table.Query().Where(where).Limit(1).ToList()).Count == 0) return false;
            await _table.Delete(where);
            return true;
        }
        finally { _gate.Release(); }
    }

    private static RecordBatch CreateBatch(Schema schema, WellbeingArtifact item) => new(schema, [Value(item.Id), Value(item.ProjectId), Value(item.Mode.ToString()), Value(item.Title), Value(item.Note), Value(item.CreatedAt.ToString("O"))], 1);
    private static StringArray Value(string? value) => new StringArray.Builder().Append(value).Build();
    private static string EscapeSql(string value) => value.Replace("'", "''", StringComparison.Ordinal);
    private static WellbeingArtifact ToArtifact(IReadOnlyDictionary<string, object?> row) => new(Convert.ToString(row["id"]) ?? string.Empty, Convert.ToString(row["project_id"]) ?? string.Empty, Enum.Parse<WellbeingMode>(Convert.ToString(row["mode"]) ?? nameof(WellbeingMode.CheckIn), true), Convert.ToString(row["title"]) ?? string.Empty, Convert.ToString(row["note"]) ?? string.Empty, DateTimeOffset.TryParse(Convert.ToString(row["created_at"]), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var createdAt) ? createdAt : DateTimeOffset.MinValue);

    public ValueTask DisposeAsync() { _table?.Dispose(); _connection.Dispose(); _gate.Dispose(); return ValueTask.CompletedTask; }
}

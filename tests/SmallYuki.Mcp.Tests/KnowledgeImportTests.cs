using Apache.Arrow;
using Apache.Arrow.Arrays;
using Apache.Arrow.Types;
using lancedb;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class KnowledgeImportTests
{
    [Fact]
    public async Task Fresh_store_initializes_then_imports_and_searches_project_knowledge()
    {
        await using var fixture = await MemoryFixture.CreateAsync(memoryWriteEnabled: true, precreateMemoryTable: false);

        var imported = await fixture.Service.ImportKnowledgeAsync(
            new KnowledgeImport("Fresh knowledge", "The fresh store indexes this supplied knowledge content.", "review", new DateOnly(2026, 8, 9), ["fresh"]),
            CancellationToken.None);
        var hit = Assert.Single(await fixture.Store.SearchAsync("supplied knowledge", 5, CancellationToken.None));

        Assert.True(imported.Inserted);
        Assert.Equal("Fresh knowledge", hit.Title);
        Assert.Null(hit.Score);
    }

    [Fact]
    public async Task Import_tool_requires_explicit_approval_before_using_the_service()
    {
        await using var fixture = await MemoryFixture.CreateAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            YukiMcpTools.ImportKnowledge(
                null!,
                "Architecture",
                "Caller-supplied content",
                "design review",
                new DateOnly(2026, 8, 9),
                ["architecture"],
                approved: false,
                CancellationToken.None));

        Assert.Equal(0, await fixture.Store.CountAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Import_requires_the_normal_memory_write_policy_and_does_not_write_when_disabled()
    {
        await using var fixture = await MemoryFixture.CreateAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ImportKnowledgeAsync(
            new KnowledgeImport("Architecture", "Caller-supplied content", "design review", new DateOnly(2026, 8, 9), ["architecture"]),
            CancellationToken.None));

        Assert.Equal(0, await fixture.Store.CountAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Import_rejects_invalid_provenance_and_tags()
    {
        await using var fixture = await MemoryFixture.CreateAsync(memoryWriteEnabled: true);

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.ImportKnowledgeAsync(
            new KnowledgeImport("Architecture", "content", " ", new DateOnly(2026, 8, 9), null), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.ImportKnowledgeAsync(
            new KnowledgeImport("Architecture", "content", "review", DateOnly.MinValue, null), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.ImportKnowledgeAsync(
            new KnowledgeImport("Architecture", "content", "review", new DateOnly(2026, 8, 9), Enumerable.Range(0, 21).Select(index => $"tag-{index}").ToArray()), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.ImportKnowledgeAsync(
            new KnowledgeImport("Architecture", "content", "review", new DateOnly(2026, 8, 9), [new string('x', 81)]), CancellationToken.None));

        Assert.Equal(0, await fixture.Store.CountAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Import_normalizes_content_and_tags_and_returns_the_existing_project_item_for_a_duplicate()
    {
        await using var fixture = await MemoryFixture.CreateAsync(memoryWriteEnabled: true);
        var first = await fixture.Service.ImportKnowledgeAsync(
            new KnowledgeImport("Architecture", "A decision\r\nwith details", "design review", new DateOnly(2026, 8, 9), [" Plan ", "architecture", "PLAN", ""]),
            CancellationToken.None);
        var second = await fixture.Service.ImportKnowledgeAsync(
            new KnowledgeImport("Different title", "A decision\nwith details", "another review", new DateOnly(2026, 8, 10), ["other"]),
            CancellationToken.None);

        Assert.True(first.Inserted);
        Assert.False(second.Inserted);
        Assert.Equal(first.Item.Id, second.Item.Id);
        Assert.Equal(first.Item.Fingerprint, second.Item.Fingerprint);
        Assert.Equal(["architecture", "plan"], first.Item.Tags);
        Assert.Equal(1, await fixture.Store.CountAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Import_persists_provenance_and_allows_the_same_content_in_another_project()
    {
        var dataPath = MemoryFixture.CreateDataPath();
        try
        {
            await using (var first = await MemoryFixture.CreateAsync("project-a", dataPath, memoryWriteEnabled: true))
            {
                var inserted = await first.Service.ImportKnowledgeAsync(
                    new KnowledgeImport("Architecture", "Shared content", "Architecture decision 42", new DateOnly(2026, 8, 9), ["Decision", "Platform"]),
                    CancellationToken.None);

                Assert.True(inserted.Inserted);
                Assert.Equal("Architecture decision 42", inserted.Item.Source);
                Assert.Equal(new DateOnly(2026, 8, 9), inserted.Item.SourceDate);
                Assert.NotNull(inserted.Item.Fingerprint);
            }

            await using (var reopened = await MemoryFixture.CreateAsync("project-a", dataPath, memoryWriteEnabled: true))
            {
                var duplicate = await reopened.Service.ImportKnowledgeAsync(
                    new KnowledgeImport("Different", "Shared content", "different source", new DateOnly(2026, 8, 10), null),
                    CancellationToken.None);

                Assert.False(duplicate.Inserted);
                Assert.Equal("Architecture decision 42", duplicate.Item.Source);
                Assert.Equal(new DateOnly(2026, 8, 9), duplicate.Item.SourceDate);
                Assert.Equal(["decision", "platform"], duplicate.Item.Tags);
            }

            await using var secondProject = await MemoryFixture.CreateAsync("project-b", dataPath, memoryWriteEnabled: true);
            var otherProject = await secondProject.Service.ImportKnowledgeAsync(
                new KnowledgeImport("Architecture", "Shared content", "review", new DateOnly(2026, 8, 9), null),
                CancellationToken.None);

            Assert.True(otherProject.Inserted);
            Assert.Equal(1, await secondProject.Store.CountAsync(CancellationToken.None));
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Import_migrates_an_old_note_table_without_losing_the_note()
    {
        var dataPath = MemoryFixture.CreateDataPath();
        try
        {
            await CreateOldMemoryTableAsync(dataPath, "project-a");

            await using var fixture = await MemoryFixture.CreateAsync("project-a", dataPath, memoryWriteEnabled: true);
            var import = await fixture.Service.ImportKnowledgeAsync(
                new KnowledgeImport("Architecture", "New supplied knowledge", "review", new DateOnly(2026, 8, 9), ["architecture"]),
                CancellationToken.None);

            Assert.True(import.Inserted);
            Assert.Equal(2, await fixture.Store.CountAsync(CancellationToken.None));
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Search_stays_project_scoped_and_does_not_invent_a_relevance_score()
    {
        var dataPath = MemoryFixture.CreateDataPath();
        try
        {
            await using (var first = await MemoryFixture.CreateAsync("project-a", dataPath, memoryWriteEnabled: true))
            {
                await first.Service.ImportKnowledgeAsync(
                    new KnowledgeImport("Reliability", "The alpha service has a reliability budget.", "review", new DateOnly(2026, 8, 9), null),
                    CancellationToken.None);
            }

            await using var second = await MemoryFixture.CreateAsync("project-b", dataPath, memoryWriteEnabled: true);
            await second.Service.ImportKnowledgeAsync(
                new KnowledgeImport("Reliability", "The beta service has a reliability budget.", "review", new DateOnly(2026, 8, 9), null),
                CancellationToken.None);

            var results = await second.Store.SearchAsync("reliability", 5, CancellationToken.None);

            var hit = Assert.Single(results);
            Assert.Equal("Reliability", hit.Title);
            Assert.Null(hit.Score);
            Assert.DoesNotContain("alpha", hit.Content, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Remember_note_remains_available_after_the_schema_extension()
    {
        await using var fixture = await MemoryFixture.CreateAsync(memoryWriteEnabled: true);

        var note = await fixture.Service.RememberAsync("note", "Existing note", "Reusable detail", ["legacy"], "manual", CancellationToken.None);

        Assert.Equal("note", note.Kind);
        Assert.Equal("manual", note.Source);
        Assert.Equal("Reusable detail", note.Content);
        Assert.Equal(1, await fixture.Store.CountAsync(CancellationToken.None));
    }

    private static async Task CreateOldMemoryTableAsync(string dataPath, string projectId)
    {
        var schema = CreateMemorySchema(includeSourceDate: false);
        using var connection = new Connection();
        await connection.Connect(dataPath);
        using var table = await connection.CreateEmptyTable("memory_items", new CreateTableOptions { Schema = schema });
        var values = new IArrowArray[]
        {
            Value("old-note"), Value(projectId), Value("note"), Value("Old note"), Value("Preserved detail"), Value("[\"legacy\"]"), Value("manual"), Value("old-fingerprint"), Value(DateTimeOffset.UtcNow.ToString("O"))
        };
        await table.Add(new RecordBatch(schema, values, 1));
    }

    private static async Task EnsureCurrentMemoryTableAsync(string dataPath)
    {
        using var connection = new Connection();
        await connection.Connect(dataPath);
        if ((await connection.TableNames()).Contains("memory_items", StringComparer.Ordinal))
        {
            return;
        }

        using var table = await connection.CreateEmptyTable("memory_items", new CreateTableOptions { Schema = CreateMemorySchema(includeSourceDate: true) });
    }

    private static Schema CreateMemorySchema(bool includeSourceDate)
    {
        var builder = new Schema.Builder()
            .Field(new Field("id", StringType.Default, false))
            .Field(new Field("project_id", StringType.Default, false))
            .Field(new Field("kind", StringType.Default, false))
            .Field(new Field("title", StringType.Default, false))
            .Field(new Field("content", StringType.Default, false))
            .Field(new Field("tags_json", StringType.Default, false))
            .Field(new Field("source", StringType.Default, true))
            .Field(new Field("content_hash", StringType.Default, false));
        if (includeSourceDate)
        {
            builder.Field(new Field("source_date", StringType.Default, true));
        }

        return builder
            .Field(new Field("created_at", StringType.Default, false))
            .Build();
    }

    private static StringArray Value(string? value) => new StringArray.Builder().Append(value).Build();

    private sealed class MemoryFixture : IAsyncDisposable
    {
        private readonly bool _ownsDataPath;

        private MemoryFixture(string dataPath, YukiOptions options, LanceMemoryStore store, YukiToolService service, bool ownsDataPath)
        {
            DataPath = dataPath;
            Options = options;
            Store = store;
            Service = service;
            _ownsDataPath = ownsDataPath;
        }

        public string DataPath { get; }
        public YukiOptions Options { get; }
        public LanceMemoryStore Store { get; }
        public YukiToolService Service { get; }

        public static string CreateDataPath()
        {
            var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-memory-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dataPath);
            return dataPath;
        }

        public static async Task<MemoryFixture> CreateAsync(
            string projectId = "project-a",
            string? dataPath = null,
            bool memoryWriteEnabled = false,
            bool precreateMemoryTable = true)
        {
            var ownsDataPath = dataPath is null;
            dataPath ??= CreateDataPath();
            if (precreateMemoryTable)
            {
                await EnsureCurrentMemoryTableAsync(dataPath);
            }
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, projectId, 30, Directory.GetCurrentDirectory(), 16);
            var policy = new LocalPolicyStore(options);
            if (memoryWriteEnabled)
            {
                await policy.SaveAsync(new LocalPolicy(true, true, true, true, true), CancellationToken.None);
            }

            var store = new LanceMemoryStore(options);
            await store.InitializeAsync();
            return new MemoryFixture(
                dataPath,
                options,
                store,
                new YukiToolService(null!, store, policy, null!, null!, null!, null!, null!, null!, null!),
                ownsDataPath);
        }

        public async ValueTask DisposeAsync()
        {
            await Store.DisposeAsync();
            if (_ownsDataPath && Directory.Exists(DataPath))
            {
                Directory.Delete(DataPath, recursive: true);
            }
        }
    }
}

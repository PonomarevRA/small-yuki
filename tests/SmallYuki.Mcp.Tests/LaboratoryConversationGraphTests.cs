using SmallYuki.ContextGraph;
using System.Text.Json;

namespace SmallYuki.Mcp.Tests;

/// <summary>Exercises the actual bundled ESM runtime, per-chat opt-in and immutable provenance without a model.</summary>
[Collection("Laboratory graph runtime")]
public sealed class LaboratoryConversationGraphTests
{
    [Fact]
    public void Managed_runtime_matches_original_node_module_fixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures/context-graph/node-conformance.json");
        using var fixture = JsonDocument.Parse(File.ReadAllText(path));
        var root = fixture.RootElement;
        var actual = LaboratoryGraph.Select(root.GetProperty("graph").GetRawText(), "Vega port enabled label", "one", 1000, default);
        Assert.Equal(root.GetProperty("selected").GetProperty("text").GetString(), actual.GetProperty("text").GetString());
        var expectedRows = root.GetProperty("selected").GetProperty("selected");
        var actualRows = actual.GetProperty("selected");
        Assert.Equal(expectedRows.GetArrayLength(), actualRows.GetArrayLength());
        for (var i = 0; i < expectedRows.GetArrayLength(); i++)
            Assert.Equal(expectedRows[i].GetProperty("score").GetDouble(), actualRows[i].GetProperty("score").GetDouble(), 12);
    }

    [Fact]
    public void Capacity_evicts_whole_exchanges_and_retained_snapshot_remains_valid()
    {
        var messages = new List<GraphMessage>();
        for (var i = 0; i < 50; i++)
        {
            var text = string.Join(' ', Enumerable.Range(0, 12).Select(n => $"unique{i}term{n}"));
            messages.Add(new($"t{i}:u", "user", text, i, "one"));
            messages.Add(new($"t{i}:a", "assistant", "ack", i, "one"));
        }
        var snapshot = LaboratoryGraph.Build(messages, default);
        using var document = JsonDocument.Parse(snapshot);
        var nodes = document.RootElement.GetProperty("nodes");
        Assert.InRange(nodes.GetArrayLength(), 1, 500);
        Assert.DoesNotContain(nodes.EnumerateArray(), n => n.GetProperty("id").GetString() == "t0:u");
        Assert.Contains(nodes.EnumerateArray(), n => n.GetProperty("id").GetString() == "t49:u");
        var result = LaboratoryGraph.Select(snapshot, "unique49term0", "one", 1000, default);
        Assert.Contains("t49:u", result.GetProperty("text").GetString());
    }

    [Fact]
    public void Original_module_ranks_sources_and_does_not_evaluate_message_text()
    {
        GraphMessage[] messages = [new("one:u", "user", "Vega port=8401; enabled=true", 0, "one"),
            new("two:u", "user", "Vega port=0; enabled=false; label=\"null\"", 1, "one"),
            new("injection:u", "user", "'); throw new Error('EXECUTED'); //", 2, "one")];
        var snapshot = LaboratoryGraph.Build(messages, default);
        var selected = LaboratoryGraph.Select(snapshot, "Vega port enabled label", "one", 1000, default);
        Assert.Equal("two:u", selected.GetProperty("selected")[0].GetProperty("id").GetString());
        Assert.Contains("enabled=false", selected.GetProperty("text").GetString());
        Assert.Empty(LaboratoryGraph.Select(snapshot, "Vega", "other", 1000, default).GetProperty("selected").EnumerateArray());
        Assert.Equal(snapshot, LaboratoryGraph.Build(messages, default));
    }

    [Fact]
    public async Task Graph_mode_survives_restart_preserves_corrections_and_does_not_mutate_journal_or_weights_on_preview()
    {
        using var fixture = new Fixture();
        var chat = await fixture.Chats.CreateAsync(null, default);
        await fixture.Chats.SetContextModeAsync(chat.Id, "laboratory-graph", default);
        await fixture.History.AppendAsync("chat", "Vega: порт=8401, enabled=true, метка=\"null\".", "Принято", default, chatId: chat.Id);
        await fixture.History.AppendAsync("chat", "Для Vega исправление: порт=0, enabled=false. Метку не меняем.", "Принято исправление", default, chatId: chat.Id);
        await fixture.History.AppendAsync("chat", "Тема книги: лемуры.", "Лемуры", default, chatId: chat.Id);
        await fixture.History.AppendAsync("chat", "FOREIGN_SECRET", "foreign", default, chatId: "foreign");
        var journal = await File.ReadAllBytesAsync(Path.Combine(fixture.Options.DataPath, "history.jsonl"));
        var first = await fixture.Builder.BuildAsync(chat.Id, "Какие порт, enabled и метка у Vega?", default);
        var second = await fixture.Builder.BuildAsync(chat.Id, "Какие порт, enabled и метка у Vega?", default);
        Assert.Equal("laboratory-graph", first.ContextMode);
        Assert.Null(first.Graph!.FallbackReason);
        Assert.False(first.Graph.CacheHit);
        Assert.True(second.Graph!.CacheHit);
        Assert.Equal(2, first.Turns.Count);
        Assert.Contains("8401", first.Turns[0].User);
        Assert.Contains("порт=0", first.Turns[1].User);
        var payload = ChatConversationContextBuilder.FormatForModel(first);
        Assert.Contains("sourceId", payload);
        Assert.DoesNotContain("FOREIGN_SECRET", payload);
        Assert.Equal(payload.Length, first.IncludedCharacters);
        Assert.Equal(payload, ChatConversationContextBuilder.FormatForModel(second));
        Assert.Equal(journal, await File.ReadAllBytesAsync(Path.Combine(fixture.Options.DataPath, "history.jsonl")));
        var restarted = new ChatConversationContextBuilder(fixture.History, fixture.Options, new(fixture.Options));
        var third = await restarted.BuildAsync(chat.Id, "Какие порт, enabled и метка у Vega?", default);
        Assert.Equal(payload, ChatConversationContextBuilder.FormatForModel(third));
        var unrelated = await fixture.Builder.BuildAsync(chat.Id, "Что такое HTTP/2?", default);
        Assert.Empty(unrelated.Turns);
        Assert.Equal("unrelated_history", unrelated.Omission!.Reason);
    }

    [Fact]
    public async Task Modes_are_isolated_and_graph_respects_an_exhausted_input_budget()
    {
        using var fixture = new Fixture();
        var first = await fixture.Chats.CreateAsync(null, default);
        var other = await fixture.Chats.CreateAsync(null, default);
        await fixture.Chats.SetContextModeAsync(first.Id, "laboratory-graph", default);
        Assert.Equal("recent", (await fixture.Chats.FindAsync(other.Id, default))!.ContextMode);
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Chats.SetContextModeAsync(first.Id, "unknown", default));
        await fixture.History.AppendAsync("chat", "Vega=15", "Хорошо", default, chatId: first.Id);
        var selection = await fixture.Builder.BuildAsync(first.Id, "Vega?", default, additionalContextCharacterReserve: 100_000);
        Assert.Empty(selection.Turns);
        Assert.Equal("input_budget", selection.Omission!.Reason);
    }

    [Fact]
    public async Task A_correction_without_subject_is_packed_with_its_anchor_or_neither_fits()
    {
        using var fixture = new Fixture();
        var chat = await fixture.Chats.CreateAsync(null, default);
        await fixture.Chats.SetContextModeAsync(chat.Id, "laboratory-graph", default);
        await fixture.History.AppendAsync("chat", "Vega: порт=8401, enabled=true.", "Принято", default, chatId: chat.Id);
        await fixture.History.AppendAsync("chat", "Нет, порт должен быть 0; enabled=false.", "Поправка получена", default, chatId: chat.Id);
        var result = await fixture.Builder.BuildAsync(chat.Id, "Какие настройки у Vega?", default);
        Assert.Equal(2, result.Turns.Count);
        Assert.Contains("порт должен быть 0", result.Turns[1].User);
        var graph = new LaboratoryConversationGraph();
        var entries = await fixture.History.ReadChatAsync(chat.Id, 100, default);
        var small = await graph.SelectAsync(chat.Id, "Какие настройки у Vega?", entries, 320, 160, 256, 500, default);
        Assert.Empty(small.Turns);
    }

    [Fact]
    public async Task Legacy_mode_is_preserved_by_touch_and_deleted_with_metadata()
    {
        using var fixture = new Fixture();
        await fixture.Chats.SetContextModeAsync(ChatSessionStore.LegacyChatId, "laboratory-graph", default);
        Assert.Equal("laboratory-graph", (await fixture.Chats.TouchAsync(ChatSessionStore.LegacyChatId, "hello", default))!.ContextMode);
        Assert.Single(await fixture.Chats.ListAsync(default));
        Assert.True(await fixture.Chats.DeleteAsync(ChatSessionStore.LegacyChatId, default));
        Assert.Empty(await fixture.Chats.ListAsync(default));
    }

    private sealed class Fixture : IDisposable
    {
        public YukiOptions Options { get; } = new("http://127.0.0.1:8081/v1/", "test",
            Path.Combine(Path.GetTempPath(), "yuki-graph-" + Guid.NewGuid().ToString("N")), "test", 30, Directory.GetCurrentDirectory(), 16);
        public ChatSessionStore Chats { get; }
        public InteractionHistoryStore History { get; }
        public ChatConversationContextBuilder Builder { get; }
        public Fixture()
        {
            Chats = new(Options); History = new(Options); Builder = new(History, Options, new(Options));
        }
        public void Dispose() { if (Directory.Exists(Options.DataPath)) Directory.Delete(Options.DataPath, true); }
    }
}

/// <summary>Capacity tests exercise a five-second bounded interpreter without competing with unrelated suite workloads.</summary>
[CollectionDefinition("Laboratory graph runtime", DisableParallelization = true)]
public sealed class LaboratoryGraphRuntimeCollection;

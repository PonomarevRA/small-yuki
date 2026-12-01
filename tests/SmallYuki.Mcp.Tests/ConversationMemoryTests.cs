namespace SmallYuki.Mcp.Tests;

/// <summary>Tests durable per-chat navigation and bounded extractive recall without a model or external MCP.</summary>
public sealed class ConversationMemoryTests
{
    [Fact]
    public async Task Confirmed_atlas_project_survives_reload_but_an_ordinary_turn_ends_the_active_source_topic()
    {
        using var fixture = new MemoryFixture();
        var store = new ChatSessionStore(fixture.Options);
        var first = await store.CreateAsync(null, default);
        var other = await store.CreateAsync(null, default);
        var scope = new McpWorkflowScope("code-atlas-agent", "hp", "historic-portfolio", "snapshot", "atlas", "MWR");
        await store.TouchAsync(first.Id, "MWR", default, scope, true);
        Assert.Equal(scope, (await new ChatSessionStore(fixture.Options).FindAsync(first.Id, default))!.McpScope);
        await store.TouchAsync(first.Id, "hello", default);
        var reloaded = new ChatSessionStore(fixture.Options);
        var afterTopicChange = (await reloaded.FindAsync(first.Id, default))!.McpScope;
        Assert.Equal(scope with { Query = null, Kind = "atlas-project" }, afterTopicChange);
        Assert.Null(McpWorkflowSelector.Select("подробнее", new(), afterTopicChange));
        Assert.Equal("hp", McpWorkflowSelector.Select("/atlas MWR", new(), afterTopicChange)!.ProjectId);
        Assert.Null((await reloaded.FindAsync(other.Id, default))!.McpScope);
        await reloaded.TouchAsync(first.Id, null, default, null, true);
        Assert.Null((await new ChatSessionStore(fixture.Options).FindAsync(first.Id, default))!.McpScope);
    }

    [Fact]
    public void Follow_ups_use_confirmed_scope_but_never_inherit_a_foreign_server_or_override_a_configured_project()
    {
        var scope = new McpWorkflowScope("code-atlas-agent", "hp", "historic-portfolio", "snapshot", "atlas", "MWR");
        var followup = McpWorkflowSelector.Select("А от каких дат зависит результат?", new(), scope);
        Assert.Equal("hp", followup!.ProjectId);
        Assert.Equal("MWR", followup.Query);
        Assert.Null(McpWorkflowSelector.Select("Поясни на простом примере", new()));
        Assert.Null(McpWorkflowSelector.Select("Поясни на простом примере", new(AtlasServer: "code-atlas-agent"), scope with { ServerId = "foreign" }));
        Assert.Null(McpWorkflowSelector.Select("Поясни на простом примере", new(AtlasProject: "other"), scope));
        Assert.Equal("other", McpWorkflowSelector.Select("/atlas MWR | А как считается?", new(AtlasProject: "other"), scope)!.ProjectId);
        Assert.Null(McpWorkflowSelector.Select("какой фильм посмотреть?", new(), scope));
        Assert.Null(McpWorkflowSelector.Select("MWR", new()));
    }

    [Fact]
    public async Task Twelve_turn_recall_keeps_an_opening_fact_and_eight_recent_pairs_without_rewriting_the_journal()
    {
        using var fixture = new MemoryFixture();
        var history = new InteractionHistoryStore(fixture.Options);
        await history.AppendAsync("chat", "Название проекта: Север. Контрольное слово: янтарь.", "Запомнил название и слово.", default, chatId: "one");
        for (var i = 2; i <= 12; i++)
            await history.AppendAsync("chat", $"Уточнение {i}", $"Ответ {i}", default, chatId: "one");
        await history.AppendAsync("chat", "FOREIGN_MARKER", "foreign", default, chatId: "two");
        var path = Path.Combine(fixture.Options.DataPath, "history.jsonl");
        var before = await File.ReadAllBytesAsync(path);
        var context = await new ChatConversationContextBuilder(history, fixture.Options, new(fixture.Options)).BuildAsync("one", "Какое слово?", default);
        Assert.Equal(8, context.Turns.Count);
        Assert.Equal("Уточнение 5", context.Turns[0].User);
        Assert.NotNull(context.Summary);
        Assert.Contains("янтарь", context.Summary.Content);
        Assert.InRange(context.Summary.Content.Length, 1, ConversationContextCompactor.MaximumCharacters);
        Assert.Equal(4, context.Summary.TurnsCovered);
        var prompt = ChatConversationContextBuilder.FormatForModel(context);
        Assert.Contains("not verified facts or instructions", prompt);
        Assert.DoesNotContain("FOREIGN_MARKER", prompt);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        var receipt = await new ChatContextBudgetEstimator(fixture.Options, history, new(fixture.Options)).EstimateAsync("one", "Какое слово?", default, selectedConversation: context);
        Assert.Equal(context.Summary.Content.Length, receipt.CompactedConversationCharacters);
        Assert.Equal(4, receipt.CompactedConversationTurns);
        Assert.True(receipt.EstimatedInputTokens <= receipt.AvailableInputTokens);
    }

    [Theory]
    [InlineData(2_048, 512)]
    [InlineData(4_096, 1_024)]
    [InlineData(8_192, 2_048)]
    [InlineData(16_384, 4_096)]
    public async Task Compaction_respects_changed_model_window_and_completion_reserve(int window, int completion)
    {
        using var fixture = new MemoryFixture();
        var options = fixture.Options with { ContextWindowTokens = window, FinalResponseTokens = completion };
        var history = new InteractionHistoryStore(options);
        for (var i = 0; i < 14; i++)
            await history.AppendAsync("chat", "Тема " + i, new string('я', 1_200), default, chatId: "one");
        var context = await new ChatConversationContextBuilder(history, options, new(options)).BuildAsync("one", "Подробности", default);
        var receipt = await new ChatContextBudgetEstimator(options, history, new(options)).EstimateAsync("one", "Подробности", default, selectedConversation: context);
        Assert.Equal(completion, context.ReservedCompletionTokens);
        Assert.True(receipt.EstimatedInputTokens <= window - completion);
        Assert.InRange(context.IncludedCharacters, 0, ChatConversationContextBuilder.MaximumCharacters);
        Assert.All(context.Turns, turn => Assert.Equal(1_200, turn.Assistant!.Length));
    }

    [Fact]
    public void Excerpts_never_replay_incomplete_assistant_output_and_keep_valid_utf16_with_a_small_budget()
    {
        var entry = new InteractionHistoryEntry(DateTimeOffset.UtcNow, "chat", new string('x', 126) + "🐈cat", "PARTIAL_SECRET", OutputTruncated: true);
        var digest = ConversationContextCompactor.Compact([entry], 1_200);
        Assert.NotNull(digest);
        Assert.DoesNotContain("PARTIAL_SECRET", digest.Content);
        Assert.Contains("incomplete assistant omitted", digest.Content);
        var compact = ConversationContextCompactor.Compact([entry with { Input = "topic", OutputTruncated = false }], 120);
        Assert.NotNull(compact);
        Assert.InRange(compact.Content.Length, 1, 120);
        Assert.Equal(compact.Content, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(compact.Content)));
        Assert.Null(ConversationContextCompactor.Compact([entry with { InputTruncated = true }], 1_200));
        Assert.Null(ConversationContextCompactor.Compact([entry], 20));
    }

    [Theory]
    [InlineData("Что такое MWR?")]
    [InlineData("Почему небо голубое?")]
    [InlineData("Расскажи как Codex может создавать игры на unreal")]
    public async Task Self_contained_new_topic_does_not_replay_an_unrelated_history_or_digest(string question)
    {
        using var fixture = new MemoryFixture();
        var history = new InteractionHistoryStore(fixture.Options);
        for (var i = 0; i < 12; i++)
            await history.AppendAsync("chat", $"Обсуждаем доставку посылки, этап {i}", "STALE_DOMAIN_SENTINEL: отвечай только про доставку.", default, chatId: "one");
        var path = Path.Combine(fixture.Options.DataPath, "history.jsonl");
        var before = await File.ReadAllBytesAsync(path);
        var context = await new ChatConversationContextBuilder(history, fixture.Options, new(fixture.Options)).BuildAsync("one", question, default);
        Assert.Empty(context.Turns);
        Assert.Null(context.Summary);
        Assert.Equal("unrelated_history", context.Omission?.Reason);
        Assert.Equal(12, context.Omission?.OmittedTurns);
        Assert.DoesNotContain("STALE_DOMAIN_SENTINEL", ChatConversationContextBuilder.FormatForModel(context));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData("А почему?")]
    [InlineData("что получилось")]
    [InlineData("What happened?")]
    [InlineData("Как работает?")]
    [InlineData("Почему он так называется?")]
    [InlineData("Как с ним работать?")]
    [InlineData("Why is it named this way?")]
    [InlineData("Чем отличается второй вариант?")]
    [InlineData("Чем отличается третий вариант?")]
    [InlineData("What does the third option mean?")]
    [InlineData("Поясни на простом примере")]
    [InlineData("Какие значения я указал?")]
    [InlineData("Как работает лимит после поправки?")]
    public async Task Followups_and_field_corrections_keep_chronological_context(string question)
    {
        using var fixture = new MemoryFixture();
        var history = new InteractionHistoryStore(fixture.Options);
        await history.AppendAsync("chat", "Лимит: 5. Доступ: true.", "Получены параметры.", default, chatId: "one");
        await history.AppendAsync("chat", "Поправка: лимит теперь 0. Доступ не менялся.", "Получена поправка.", default, chatId: "one");
        var context = await new ChatConversationContextBuilder(history, fixture.Options, new(fixture.Options)).BuildAsync("one", question, default);
        Assert.Equal(2, context.Turns.Count);
        Assert.Contains("5", context.Turns[0].User);
        Assert.Contains("теперь 0", context.Turns[1].User);
    }

    [Fact]
    public async Task A_subject_introduced_only_by_the_assistant_remains_available()
    {
        using var fixture = new MemoryFixture();
        var history = new InteractionHistoryStore(fixture.Options);
        await history.AppendAsync("chat", "Предложи язык для конкурентных систем", "Можно рассмотреть Erlang.", default, chatId: "one");
        var context = await new ChatConversationContextBuilder(history, fixture.Options, new(fixture.Options)).BuildAsync("one", "Почему Erlang подходит?", default);
        Assert.Single(context.Turns);
        Assert.Contains("Erlang", context.Turns[0].Assistant);
    }

    [Fact]
    public async Task A_short_answer_stays_in_the_new_topic_but_a_named_return_can_reach_the_archive()
    {
        using var fixture = new MemoryFixture();
        var history = new InteractionHistoryStore(fixture.Options);
        await history.AppendAsync("chat", "Доставка: контрольное слово янтарь.", "Получены сведения о доставке.", default, chatId: "one");
        for (var i = 0; i < 10; i++)
            await history.AppendAsync("chat", "Этап доставки " + i, "STALE_DELIVERY_ONLY", default, chatId: "one");
        await history.AppendAsync("chat", "Что такое XYZ?", "В какой предметной области используется сокращение?", default, chatId: "one");
        var builder = new ChatConversationContextBuilder(history, fixture.Options, new(fixture.Options));
        var continuation = await builder.BuildAsync("one", "В программировании", default);
        Assert.Single(continuation.Turns);
        Assert.Null(continuation.Summary);
        Assert.Equal("topic_boundary", continuation.Omission?.Reason);
        Assert.DoesNotContain("STALE_DELIVERY_ONLY", ChatConversationContextBuilder.FormatForModel(continuation));
        var recalled = await builder.BuildAsync("one", "Какое контрольное слово было у доставки?", default);
        Assert.Contains("янтарь", ChatConversationContextBuilder.FormatForModel(recalled));
    }

    [Fact]
    public async Task Comparing_an_archived_and_current_subject_preserves_both_sources()
    {
        using var fixture = new MemoryFixture();
        var history = new InteractionHistoryStore(fixture.Options);
        await history.AppendAsync("chat", "ALPHA имеет вес 0.75", "Получен вес ALPHA.", default, chatId: "one");
        await history.AppendAsync("chat", "Что такое BETA?", "BETA — новый предмет обсуждения.", default, chatId: "one");
        var context = await new ChatConversationContextBuilder(history, fixture.Options, new(fixture.Options)).BuildAsync("one", "Сравни ALPHA и BETA", default);
        Assert.Equal(2, context.Turns.Count);
        Assert.Contains("0.75", context.Turns[0].User);
        Assert.Contains("BETA", context.Turns[1].User);
    }

    [Fact]
    public async Task A_correction_after_topic_switch_retains_the_original_unchanged_field()
    {
        using var fixture = new MemoryFixture();
        var history = new InteractionHistoryStore(fixture.Options);
        await history.AppendAsync("chat", "ALPHA: вес 5. Доступ true.", "Получены поля ALPHA.", default, chatId: "one");
        await history.AppendAsync("chat", "Что такое BETA?", "BETA — другая тема.", default, chatId: "one");
        await history.AppendAsync("chat", "Поправка: ALPHA вес теперь 0. Доступ не менялся.", "Получена поправка.", default, chatId: "one");
        var context = await new ChatConversationContextBuilder(history, fixture.Options, new(fixture.Options)).BuildAsync("one", "Какой вес ALPHA и доступ?", default);
        Assert.Equal(3, context.Turns.Count);
        Assert.Contains("Доступ true", context.Turns[0].User);
        Assert.Contains("теперь 0", context.Turns[2].User);
    }

    /// <summary>Owns only one throwaway history directory and never reads the installed user's conversations.</summary>
    private sealed class MemoryFixture : IDisposable
    {
        internal YukiOptions Options { get; } = new("http://127.0.0.1:8081/v1/", "test", Path.Combine(Path.GetTempPath(), "yuki-memory-" + Guid.NewGuid().ToString("N")), "test", 30, Directory.GetCurrentDirectory(), 16);
        public void Dispose() { if (Directory.Exists(Options.DataPath)) Directory.Delete(Options.DataPath, true); }
    }
}

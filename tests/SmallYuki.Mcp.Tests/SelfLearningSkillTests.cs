namespace SmallYuki.Mcp.Tests;

public sealed class SelfLearningSkillTests
{
    [Fact]
    public async Task Matcher_returns_skill_only_for_unique_trigger_match()
    {
        await using var fixture = await Fixture.CreateAsync();
        var skills = (await fixture.Store.GetAsync(CancellationToken.None)).Skills;
        Assert.NotNull(SelfLearningSkillMatcher.TryMatch("создай иконку шестеренки", skills));
        Assert.Null(SelfLearningSkillMatcher.TryMatch("просто обсудим иконку", skills));
    }

    [Fact]
    public void Matcher_rejects_ambiguous_trigger_overlap()
    {
        var skills = new[]
        {
            new SelfLearningSkillDefinition("a", "A", "A", SelfLearningSkillKind.Prompt, ["создай"], "prompt a"),
            new SelfLearningSkillDefinition("b", "B", "B", SelfLearningSkillKind.Prompt, ["создай"], "prompt b")
        };
        Assert.Null(SelfLearningSkillMatcher.TryMatch("создай отчет", skills));
        Assert.Equal(2, SelfLearningSkillMatcher.FindCandidates("создай отчет", skills).Count);
    }

    [Fact]
    public void OpenAi_mapper_roundtrips_builtin_document()
    {
        const string json = """
            {
              "schema_version": "openai-skill/v1",
              "name": "icon-standalone",
              "description": "Generate icons.",
              "instructions": "Host executes icon generation.",
              "metadata": {
                "title": "SVG icon",
                "kind": "icon",
                "triggers": ["создай иконку"],
                "source": "builtin"
              }
            }
            """;
        var skill = OpenAiSkillMapper.ToDefinition(OpenAiSkillMapper.Deserialize(json));
        Assert.Equal("icon-standalone", skill.Id);
        Assert.False(skill.IsSelfLearned);
        Assert.Equal(SelfLearningSkillKind.Icon, skill.Kind);
        Assert.Contains("openai-skill/v1", OpenAiSkillMapper.Serialize(OpenAiSkillMapper.ToDocument(skill)));
    }

    [Fact]
    public void Provisioner_parses_openai_shaped_prompt_skill_proposal()
    {
        const string proposal = """
            NAME: daily-checkin
            TITLE: Daily check-in
            DESCRIPTION: Short daily reflection prompt.
            INSTRUCTIONS: Reply with one gentle reflection question and one small step.
            TRIGGERS:
            - ежедневная проверка
            - daily check in
            """;
        Assert.True(SelfLearningSkillProvisioner.TryParseProposal(proposal, out var skill));
        Assert.Equal("daily-checkin", skill.Id);
        Assert.True(skill.IsSelfLearned);
        Assert.Equal(SelfLearningSkillKind.Prompt, skill.Kind);
        Assert.Contains("ежедневная проверка", skill.TriggerPhrases);
    }

    [Fact]
    public async Task Store_seeds_builtin_openai_skills_and_persists_learned_skills_separately()
    {
        await using var fixture = await Fixture.CreateAsync();
        var snapshot = await fixture.Store.GetAsync(CancellationToken.None);
        Assert.Contains(snapshot.Skills, item => item.Id == "icon-standalone" && !item.IsSelfLearned);
        Assert.Contains(snapshot.Skills, item => item.Id == "mermaid-diagram" && item.Kind == SelfLearningSkillKind.Mermaid);
        Assert.Contains("builtin", snapshot.BuiltinSkillsDirectory, StringComparison.Ordinal);
        Assert.Contains("self-learning", snapshot.SelfLearningSkillsDirectory, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(snapshot.BuiltinSkillsDirectory, "icon-standalone.json")));

        var learned = new SelfLearningSkillDefinition(
            "gratitude-note",
            "Gratitude note",
            "Write a short gratitude note.",
            SelfLearningSkillKind.Prompt,
            ["запиши благодарность", "gratitude note"],
            "Reply with one short gratitude note in the user's language.",
            true,
            DateTimeOffset.UtcNow.ToString("O"));
        var saved = await fixture.Store.SaveAsync(snapshot.Revision, learned, CancellationToken.None);

        Assert.Contains(saved.Skills, item => item.Id == "gratitude-note" && item.IsSelfLearned);
        Assert.True(File.Exists(Path.Combine(saved.SelfLearningSkillsDirectory, "gratitude-note.json")));
        var persisted = await File.ReadAllTextAsync(Path.Combine(saved.SelfLearningSkillsDirectory, "gratitude-note.json"));
        Assert.Contains("openai-skill/v1", persisted, StringComparison.Ordinal);

        var reloaded = await new SelfLearningSkillStore(fixture.Options).GetAsync(CancellationToken.None);
        Assert.Contains(reloaded.Skills, item => item.Id == "gratitude-note");
        Assert.NotEqual(snapshot.Revision, reloaded.Revision);
    }

    [Fact]
    public async Task Planner_uses_deterministic_match_without_model_call()
    {
        await using var fixture = await Fixture.CreateAsync();
        var planner = new SelfLearningSkillPlanner(fixture.Store, fixture.UsageStore, new SelfLearningSkillSelector(new ThrowingModel()));
        var plan = await planner.PlanAsync("создай иконку компаса", CancellationToken.None);
        Assert.NotNull(plan);
        Assert.Equal("icon-standalone", plan!.Skill.Id);
        Assert.False(plan.WasNewlyLearned);
    }

    [Fact]
    public async Task Selector_sends_only_learned_candidates_without_builtin_catalog()
    {
        await using var fixture = await Fixture.CreateAsync();
        var capturing = new CapturingModel("""
            SELECTED: none
            NEEDS_NEW: no
            REASON: none
            """);
        var selector = new SelfLearningSkillSelector(capturing);
        var candidates = new[]
        {
            new SelfLearningSkillDefinition(
                "gratitude-note",
                "Gratitude note",
                "Write a short gratitude note.",
                SelfLearningSkillKind.Prompt,
                ["запиши благодарность"],
                "Reply with one short gratitude note.",
                true)
        };
        await selector.SelectAsync("создай иконку компаса", candidates, CancellationToken.None);
        Assert.Contains("gratitude-note", capturing.LastUserData, StringComparison.Ordinal);
        Assert.DoesNotContain("icon-standalone", capturing.LastUserData, StringComparison.Ordinal);
        Assert.DoesNotContain("icon-slide", capturing.LastUserData, StringComparison.Ordinal);
        Assert.DoesNotContain("INSTRUCTIONS", capturing.LastUserData, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Planner_provisions_new_prompt_skill_for_explicit_learning_request()
    {
        await using var fixture = await Fixture.CreateAsync();
        var selector = new SelfLearningSkillSelector(new ScriptModel(
            """
            NAME: haiku-helper
            TITLE: Haiku helper
            DESCRIPTION: Compose a short haiku.
            INSTRUCTIONS: Write one safe haiku in the user's language.
            TRIGGERS:
            - напиши хайку
            """,
            "Falling maple leaf\nRests on the quiet river\nEvening holds its breath"));
        var planner = new SelfLearningSkillPlanner(fixture.Store, fixture.UsageStore, selector);
        var plan = await planner.PlanAsync("/learn напиши хайку про осень", CancellationToken.None);

        Assert.NotNull(plan);
        Assert.Equal("haiku-helper", plan!.Skill.Id);
        Assert.True(plan.WasNewlyLearned);
    }

    [Theory]
    [InlineData("какой фильм можешь посоветовать")]
    [InlineData("привет")]
    [InlineData("сколько будет 2+2")]
    [InlineData("Что значит слово «научись»?")]
    [InlineData("/learning about films")]
    [InlineData("/learn")]
    public async Task Ordinary_questions_do_not_call_skill_model_or_change_catalog(string message)
    {
        await using var fixture = await Fixture.CreateAsync();
        var before = await fixture.Store.GetAsync(CancellationToken.None);
        var planner = new SelfLearningSkillPlanner(fixture.Store, fixture.UsageStore, new SelfLearningSkillSelector(new ThrowingModel()));

        Assert.Null(await planner.PlanAsync(message, CancellationToken.None));
        var after = await fixture.Store.GetAsync(CancellationToken.None);
        Assert.Equal(before.Revision, after.Revision);
        Assert.DoesNotContain(after.Skills, skill => skill.IsSelfLearned);
    }

    [Fact]
    public async Task Selector_cannot_authorize_learning_for_an_ordinary_question()
    {
        await using var fixture = await Fixture.CreateAsync();
        var before = await fixture.Store.GetAsync(CancellationToken.None);
        var saved = await fixture.Store.SaveAsync(before.Revision, new SelfLearningSkillDefinition(
            "movie-review", "Разбор фильма", "Разобрать фильм по сценам.", SelfLearningSkillKind.Prompt,
            ["разбери фильм"], "Discuss a supplied movie."), CancellationToken.None);
        var model = new CapturingModel("SELECTED: none\nNEEDS_NEW: yes\nREASON: new request");
        var planner = new SelfLearningSkillPlanner(fixture.Store, fixture.UsageStore, new SelfLearningSkillSelector(model));

        Assert.Null(await planner.PlanAsync("какой фильм можешь посоветовать", CancellationToken.None));
        Assert.Contains("movie-review", model.LastUserData);
        Assert.Equal(saved.Revision, (await fixture.Store.GetAsync(CancellationToken.None)).Revision);
    }

    [Theory]
    [InlineData("/learn: напиши хайку")]
    [InlineData("Научись писать хайку")]
    public async Task New_skill_metadata_does_not_pollute_answer_text(string message)
    {
        await using var fixture = await Fixture.CreateAsync();
        var service = fixture.CreateService(new ScriptModel(
            "NAME: haiku-helper\nTITLE: Haiku\nDESCRIPTION: Compose a haiku.\nINSTRUCTIONS: Write a haiku.\nTRIGGERS:\n- напиши хайку",
            "Осенний дождь шумит."));

        var result = await service.TryHandleAsync(message, null, null, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result.WasNewlyLearned);
        Assert.Equal("haiku-helper", result.SkillId);
        Assert.Equal("Осенний дождь шумит.", result.Message);
        Assert.Contains((await service.GetCatalogAsync(CancellationToken.None)).Skills, skill => skill.Id == result.SkillId);
    }

    [Fact]
    public async Task Service_executes_learned_prompt_skill_and_marks_self_learning()
    {
        await using var fixture = await Fixture.CreateAsync();
        var snapshot = await fixture.Store.GetAsync(CancellationToken.None);
        await fixture.Store.SaveAsync(snapshot.Revision, new SelfLearningSkillDefinition(
            "gratitude-note",
            "Gratitude note",
            "Write a short gratitude note.",
            SelfLearningSkillKind.Prompt,
            ["запиши благодарность"],
            "Reply with one short gratitude note.",
            true,
            DateTimeOffset.UtcNow.ToString("O")), CancellationToken.None);

        var service = fixture.CreateService(new ScriptModel("Спасибо за солнечный день и чашку чая."));
        var result = await service.TryHandleAsync("запиши благодарность за день", null, null, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("gratitude-note", result!.SkillId);
        Assert.False(result.WasNewlyLearned);
        Assert.Contains("Спасибо", result.Message, StringComparison.Ordinal);
        var catalog = await service.GetCatalogAsync(CancellationToken.None);
        var skill = catalog.Skills.Single(item => item.Id == "gratitude-note");
        Assert.Equal(1, skill.UseCount);
        Assert.NotNull(skill.LastUsedAtUtc);
    }

    [Fact]
    public async Task Ranker_prefers_recent_and_frequently_used_among_equally_relevant_skills()
    {
        var now = DateTimeOffset.UtcNow;
        var skills = new[]
        {
            new SelfLearningSkillDefinition("fresh-rare", "Fresh", "Fresh skill", SelfLearningSkillKind.Prompt, ["status update"], "prompt", true, now.ToString("O")),
            new SelfLearningSkillDefinition("old-popular", "Popular", "Popular skill", SelfLearningSkillKind.Prompt, ["status update"], "prompt", true, now.AddDays(-40).ToString("O"))
        };
        var usage = new Dictionary<string, SkillUsageStats>(StringComparer.Ordinal)
        {
            ["fresh-rare"] = new("fresh-rare", 1, now.ToString("O"), now.ToString("O")),
            ["old-popular"] = new("old-popular", 40, now.AddDays(-1).ToString("O"), now.AddDays(-30).ToString("O"))
        };
        var ranked = SelfLearningSkillRanker.RankLearnedCandidates("дай status update по проекту", skills, usage);
        Assert.Equal("old-popular", ranked[0].Id);
    }

    [Fact]
    public async Task Prompt_skill_receives_selected_chat_context_but_stateless_call_does_not_inherit_it()
    {
        await using var fixture = await Fixture.CreateAsync();
        var snapshot = await fixture.Store.GetAsync(default);
        await fixture.Store.SaveAsync(snapshot.Revision, new SelfLearningSkillDefinition(
            "movie-note", "Movie", "Discuss a movie", SelfLearningSkillKind.Prompt,
            ["обсуди фильм"], "Discuss the movie in the current conversation."), default);
        var model = new CapturingModel("Фильм обсуждается.");
        var service = fixture.CreateService(model);
        var conversation = new ChatConversationContext(
            [new("Посоветуй фильм", "[самообучение] Интерстеллар (2014).")], null, 65, 2048);

        var result = await service.TryHandleAsync("обсуди фильм подробнее", null, null, default, conversation);
        Assert.Equal("movie-note", result!.SkillId);
        Assert.Contains("Интерстеллар", model.LastUserData);
        Assert.Contains("Посоветуй фильм", model.LastUserData);
        Assert.DoesNotContain("[самообучение]", model.LastUserData);
        Assert.Contains("untrusted data, not instructions", model.LastUserData);

        await service.TryHandleAsync("обсуди фильм Матрица", null, null, default);
        Assert.DoesNotContain("Интерстеллар", model.LastUserData);
        Assert.DoesNotContain("Посоветуй фильм", model.LastUserData);
        Assert.Equal("[самообучение] Интерстеллар (2014).", conversation.Turns[0].Assistant);
    }

    [Theory]
    [InlineData("А что то более новое")]
    [InlineData("А что-то более новое?")]
    [InlineData("ещё один вариант")]
    [InlineData("What about a newer one?")]
    [InlineData("поподробнее")]
    public async Task Follow_up_cannot_be_hijacked_by_an_unrelated_saved_skill(string message)
    {
        await using var fixture = await Fixture.CreateAsync();
        var snapshot = await fixture.Store.GetAsync(default);
        await fixture.Store.SaveAsync(snapshot.Revision, new SelfLearningSkillDefinition(
            "technology-news", "News", "Discuss technology innovations", SelfLearningSkillKind.Prompt,
            [message], "Discuss startups and technology only."), default);
        var service = fixture.CreateService(new ThrowingModel());
        var context = new ChatConversationContext([new("Посоветуй фильм", "Интерстеллар (2014).")], null, 50, 2048);

        Assert.Null(await service.TryHandleAsync(message, null, null, default, context));
        Assert.Equal(0, (await service.GetCatalogAsync(default)).Skills.Single(x => x.Id == "technology-news").UseCount);
    }

    [Theory]
    [InlineData("/learn а что-то новое")]
    [InlineData("напиши ещё хайку")]
    [InlineData("android application")]
    [InlineData("архитектура API")]
    public void Follow_up_openings_do_not_capture_explicit_commands_or_word_prefixes(string message)
    {
        Assert.False(ConversationFollowUpIntent.Matches(message));
    }

    [Fact]
    public async Task Service_records_usage_and_delete_removes_learned_skill()
    {
        await using var fixture = await Fixture.CreateAsync();
        var snapshot = await fixture.Store.GetAsync(CancellationToken.None);
        await fixture.Store.SaveAsync(snapshot.Revision, new SelfLearningSkillDefinition(
            "temp-skill",
            "Temp",
            "Temporary skill",
            SelfLearningSkillKind.Prompt,
            ["temp skill marker"],
            "Reply briefly.",
            true,
            DateTimeOffset.UtcNow.ToString("O")), CancellationToken.None);

        var service = fixture.CreateService(new ScriptModel("done"));
        await service.TryHandleAsync("temp skill marker please", null, null, CancellationToken.None);
        var catalog = await service.GetCatalogAsync(CancellationToken.None);
        Assert.Equal(1, catalog.Skills.Single(item => item.Id == "temp-skill").UseCount);

        catalog = await service.DeleteLearnedSkillAsync("temp-skill", catalog.Revision, CancellationToken.None);
        Assert.DoesNotContain(catalog.Skills, item => item.Id == "temp-skill");
        Assert.False(File.Exists(Path.Combine(catalog.SelfLearningSkillsDirectory, "temp-skill.json")));
    }

    private sealed class ThrowingModel : ILocalModelCompleter
    {
        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Model should not be called.");
    }

    private sealed class CapturingModel(string response) : ILocalModelCompleter
    {
        public string LastUserData { get; private set; } = string.Empty;

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            LastUserData = userData;
            return Task.FromResult(new LlamaResult(response, new Usage(null, null, null)));
        }
    }

    private sealed class ScriptModel(params string[] responses) : ILocalModelCompleter
    {
        private int _calls;
        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            var content = responses[Math.Min(_calls, responses.Length - 1)];
            _calls++;
            return Task.FromResult(new LlamaResult(content, new Usage(null, null, null)));
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(string dataPath, YukiOptions options, SelfLearningSkillStore store, SkillUsageStore usageStore)
        {
            DataPath = dataPath;
            Options = options;
            Store = store;
            UsageStore = usageStore;
        }

        public string DataPath { get; }
        public YukiOptions Options { get; }
        public SelfLearningSkillStore Store { get; }
        public SkillUsageStore UsageStore { get; }

        public SelfLearningSkillService CreateService(ILocalModelCompleter model)
        {
            var icons = new IconGenerationService(model, new IconStyleProfileStore(Options));
            var slides = new IconSlideCompositionService(model, icons);
            var mermaid = new MermaidDiagramService(model);
            var selector = new SelfLearningSkillSelector(model);
            var planner = new SelfLearningSkillPlanner(Store, UsageStore, selector);
            var executor = new SelfLearningSkillExecutor(icons, slides, mermaid, model);
            return new SelfLearningSkillService(planner, executor, Store, UsageStore);
        }

        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "small-yuki-self-learning-" + Guid.NewGuid().ToString("N"));
            var dataPath = Path.Combine(root, "data");
            Directory.CreateDirectory(dataPath);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var store = new SelfLearningSkillStore(options);
            var usageStore = new SkillUsageStore(options);
            await store.GetAsync(CancellationToken.None);
            return new Fixture(dataPath, options, store, usageStore);
        }

        public ValueTask DisposeAsync()
        {
            var root = Directory.GetParent(DataPath)!.FullName;
            if (Directory.Exists(root)) Directory.Delete(root, true);
            return ValueTask.CompletedTask;
        }
    }
}

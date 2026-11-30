namespace SmallYuki.Mcp.Tests;

public sealed class MermaidMiniSkillTests
{
    private const string CompositionPlan = """
        Add start node Save request
        Add validation node
        Add database node
        Connect start to validation to database
        """;

    private const string ValidFlowchart = """
        flowchart TD
          A[Save request] --> B{Validate}
          B -->|ok| C[(Database)]
          B -->|error| D[Show error]
        """;

    private const string CriticPass = """
        SCORE: 86
        NOTE: Основной поток и ветка ошибки покрыты.
        """;

    [Fact]
    public void Intent_gate_accepts_slash_and_natural_commands()
    {
        Assert.True(MermaidIntentGate.TrySelect("/mermaid процесс сохранения заказа", out var slash));
        Assert.Equal("процесс сохранения заказа", slash.Description);

        Assert.True(MermaidIntentGate.TrySelect("Создай диаграмму потока авторизации", out var natural));
        Assert.Contains("авторизации", natural.Description, StringComparison.Ordinal);

        Assert.False(MermaidIntentGate.TrySelect("просто обсудим диаграмму", out _));
    }

    [Fact]
    public void Syntax_guard_accepts_valid_flowchart_and_rejects_unsafe_markup()
    {
        Assert.True(MermaidSyntaxGuard.TryValidate(ValidFlowchart, out var type, out _));
        Assert.Equal("flowchart", type);

        Assert.False(MermaidSyntaxGuard.TryValidate("<script>alert(1)</script>", out _, out var reason));
        Assert.Equal("unsafe markup", reason);
    }

    [Fact]
    public void Block_builder_strips_markdown_fence()
    {
        const string fenced = """
            ```mermaid
            flowchart LR
              A --> B
            ```
            """;
        var source = MermaidBlockBuilder.ExtractSource(fenced);
        Assert.NotNull(source);
        Assert.StartsWith("flowchart LR", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Orchestration_does_not_stage_mermaid_requests()
    {
        var orchestration = new TaskOrchestrationService(null!, null!, null!, null!, null!);
        Assert.False(orchestration.RequiresStagedProgress("/mermaid checkout flow"));
        Assert.False(orchestration.RequiresStagedProgress("Создай mermaid диаграмму процесса оплаты"));
    }

    [Fact]
    public async Task Service_runs_plan_build_validate_critic_pipeline()
    {
        var model = new StubModel(CompositionPlan, ValidFlowchart, CriticPass);
        var result = await new MermaidDiagramService(model).GenerateAsync(
            new MermaidIntent("checkout save flow"),
            CancellationToken.None);

        Assert.False(result.IsFallback);
        Assert.Contains("Save request", result.Source, StringComparison.Ordinal);
        Assert.Equal("flowchart", result.DiagramType);
        Assert.Equal(86, result.QualityScore);
        Assert.Equal(3, model.Calls);
        Assert.Contains("```mermaid", MermaidDiagramService.FormatMessage(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Score_exactly_85_repairs_then_accepts_a_later_candidate()
    {
        var model = new StubModel(CompositionPlan, ValidFlowchart, "SCORE: 85\nNOTE: Нужна доработка.", ValidFlowchart, CriticPass);
        var result = await new MermaidDiagramService(model).GenerateAsync(new MermaidIntent("flow"), CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.Equal(86, result.QualityScore);
        Assert.Equal(5, model.Calls);
    }

    [Fact]
    public async Task Exhausted_repairs_return_nonempty_safe_flowchart()
    {
        var model = new StubModel(CompositionPlan, "flowchart TD\n A -->", "flowchart TD\n A -->", "flowchart TD\n A -->", "flowchart TD\n A -->");
        var result = await new MermaidDiagramService(model).GenerateAsync(new MermaidIntent("flow"), CancellationToken.None);
        Assert.True(result.IsFallback);
        Assert.True(MermaidSyntaxGuard.TryValidate(result.Source, out var type, out _));
        Assert.Equal("flowchart", type);
        Assert.Equal(0, result.QualityScore);
    }

    [Fact]
    public void Syntax_guard_rejects_dangling_edges()
    {
        Assert.False(MermaidSyntaxGuard.TryValidate("flowchart TD\n A -->", out _, out var reason));
        Assert.Equal("dangling edge", reason);
    }

    [Fact]
    public void Syntax_guard_rejects_unsupported_flowchart_label_directive()
    {
        Assert.False(MermaidSyntaxGuard.TryValidate("flowchart TD\n A --> B\n label A \"Клиент\"", out _, out var reason));
        Assert.Equal("unsupported flowchart directive", reason);
    }

    [Fact]
    public async Task Unsupported_label_is_repaired_before_critic_acceptance()
    {
        var invalid = "flowchart TD\n A --> B\n label A \"Клиент\"";
        var model = new StubModel(CompositionPlan, invalid, ValidFlowchart, CriticPass);
        var result = await new MermaidDiagramService(model).GenerateAsync(new MermaidIntent("flow"), CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.DoesNotContain("label A", result.Source, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Empty_initial_source_returns_honest_safe_fallback_without_critic()
    {
        var model = new StubModel(CompositionPlan, "");
        var result = await new MermaidDiagramService(model).GenerateAsync(new MermaidIntent("flow"), CancellationToken.None);
        Assert.True(result.IsFallback);
        Assert.True(MermaidSyntaxGuard.TryValidate(result.Source, out _, out _));
        var message = MermaidDiagramService.FormatMessage(result);
        Assert.Contains("Показана базовая безопасная", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Оценка критика", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MermaidDiagramKind.Sequence)]
    [InlineData(MermaidDiagramKind.Class)]
    [InlineData(MermaidDiagramKind.Gantt)]
    public async Task Non_flowchart_intents_are_normalized_to_safe_flowchart(MermaidDiagramKind requestedKind)
    {
        var model = new StubModel(CompositionPlan, ValidFlowchart, CriticPass);
        var result = await new MermaidDiagramService(model).GenerateAsync(new MermaidIntent("flow", requestedKind), CancellationToken.None);
        Assert.Equal("flowchart", result.DiagramType);
        Assert.Equal("flowchart TD", MermaidBlockBuilder.DefaultHeader(requestedKind));
    }

    [Fact]
    public async Task Structurally_safe_low_score_source_is_kept_after_bounded_repairs()
    {
        var low = "SCORE: 40\nNOTE: Нужна детализация.";
        var model = new StubModel(CompositionPlan, ValidFlowchart, low, ValidFlowchart, low, ValidFlowchart, low, ValidFlowchart, low);
        var result = await new MermaidDiagramService(model).GenerateAsync(new MermaidIntent("flow"), CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.Null(result.QualityScore);
        Assert.Null(result.QualityNote);
        Assert.Equal(MermaidSyntaxGuard.NormalizeSource(ValidFlowchart), result.Source);
        Assert.DoesNotContain("Оценка критика", MermaidDiagramService.FormatMessage(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Matcher_selects_builtin_mermaid_skill()
    {
        await using var fixture = await SelfLearningSkillFixture.CreateAsync();
        var skills = (await fixture.Store.GetAsync(CancellationToken.None)).Skills;
        var matched = SelfLearningSkillMatcher.TryMatch("/mermaid onboarding flow", skills);
        Assert.NotNull(matched);
        Assert.Equal("mermaid-diagram", matched.Id);
        Assert.Equal(SelfLearningSkillKind.Mermaid, matched.Kind);
    }

    private sealed class StubModel(params string[] responses) : ILocalModelCompleter
    {
        public int Calls { get; private set; }

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new LlamaResult(responses[Math.Min(Calls - 1, responses.Length - 1)], new Usage(null, null, null)));
        }
    }

    private sealed class SelfLearningSkillFixture : IAsyncDisposable
    {
        private readonly string _root;

        private SelfLearningSkillFixture(string root, SelfLearningSkillStore store)
        {
            _root = root;
            Store = store;
        }

        internal SelfLearningSkillStore Store { get; }

        internal static async Task<SelfLearningSkillFixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "small-yuki-mermaid-skill-" + Guid.NewGuid().ToString("N"));
            var dataPath = Path.Combine(root, "data");
            Directory.CreateDirectory(dataPath);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var store = new SelfLearningSkillStore(options);
            await store.GetAsync(CancellationToken.None);
            return new SelfLearningSkillFixture(root, store);
        }

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
            return ValueTask.CompletedTask;
        }
    }
}

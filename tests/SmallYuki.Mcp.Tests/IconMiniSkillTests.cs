namespace SmallYuki.Mcp.Tests;

public sealed class IconMiniSkillTests
{
    private const string LighthouseFeatures = "- striped lighthouse tower\n- circular lantern room\n- rocky base";
    private const string CompositionPlan = "tower body as tall rect\nlantern room as circle on top\nrock base as wide path";
    private const string DetailedSvgA = "<svg viewBox=\"0 0 64 64\"><path d=\"M12 18h32v26H12Z\" fill=\"#b6502b\"/><circle cx=\"32\" cy=\"14\" r=\"6\" fill=\"#b6502b\"/></svg>";
    private const string DetailedSvgB = "<svg viewBox=\"0 0 64 64\"><ellipse cx=\"32\" cy=\"32\" rx=\"16\" ry=\"23\" fill=\"#b6502b\"/><rect x=\"20\" y=\"48\" width=\"24\" height=\"8\" fill=\"#b6502b\"/></svg>";
    private const string DetailedSvgC = "<svg viewBox=\"0 0 64 64\"><path d=\"M18 48h28V30H18Z\" fill=\"none\" stroke=\"#24324a\" stroke-width=\"3\"/><circle cx=\"32\" cy=\"24\" r=\"8\" fill=\"#24324a\"/></svg>";
    private const string StrictPass = "RECOGNIZABLE: yes\nSCORE: 85\nMISSING: none\nFIX: keep the silhouette clear";
    private const string StrictFail = "RECOGNIZABLE: yes\nSCORE: 90\nMISSING:\n- required feature\nFIX: add the missing feature";
    private const string BasicPass = "RECOGNIZABLE: yes\nSCORE: 78\nMISSING: none\nFIX: refine detail";

    [Theory]
    [InlineData("/icon lighthouse", 3, "lighthouse")]
    [InlineData("/icon2 compass", 2, "compass")]
    public void Gate_accepts_only_explicit_bounded_commands(string message, int count, string description)
    {
        Assert.True(IconIntentGate.TrySelect(message, out var intent));
        Assert.Equal(count, intent.VariantCount);
        Assert.Equal(description, intent.Description);
        Assert.False(IconIntentGate.TrySelect("draw a lighthouse icon", out _));
    }

    [Theory]
    [InlineData("создай иконку для панели", "для панели")]
    [InlineData("Можешь сгенерируй иконку для раздела", "для раздела")]
    [InlineData("Создай иконку: шестеренка настроек", "шестеренка настроек")]
    [InlineData("Создай иконку - контурный компас", "контурный компас")]
    public void Gate_accepts_whole_natural_russian_icon_commands(string message, string description)
    {
        Assert.True(IconIntentGate.TrySelect(message, out var intent));
        Assert.Equal(3, intent.VariantCount); Assert.Equal(description, intent.Description);
        Assert.False(IconIntentGate.TrySelect("Обсудим иконку шестеренка", out _));
    }

    [Fact]
    public void Gate_accepts_multiline_natural_icon_commands()
    {
        const string message = "Создай иконку\nОтличительные черты силуэта шестеренки\n- зубья по кругу\n- центральное отверстие";
        Assert.True(IconIntentGate.TrySelect(message, out var intent));
        Assert.Equal(3, intent.VariantCount);
        Assert.Equal(IconRequestKind.Standalone, intent.Kind);
        Assert.Equal("шестеренки", intent.Description);
        Assert.Contains("зубья по кругу", intent.RequestedFeatures!);
        Assert.Contains("центральное отверстие", intent.RequestedFeatures!);
    }

    [Fact]
    public async Task Generator_uses_requested_features_without_decomposition_call()
    {
        await using var fixture = await Fixture.CreateAsync(
            CompositionPlan,
            DetailedSvgA,
            DetailedSvgB);
        var intent = new IconIntent("gear mechanism", 2, RequestedFeatures: ["gear teeth", "center hole", "circular body"], StrictSilhouette: false);
        await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(intent, "minimal", CancellationToken.None);
        Assert.Equal(3, fixture.Model.Calls);
        Assert.Contains("gear teeth", fixture.Model.UserData[1], StringComparison.Ordinal);
        Assert.Contains("Composition plan", fixture.Model.UserData[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Создай слайд для презентации про настройки с иконкой шестеренки", "шестеренки", "про настройки с иконкой шестеренки")]
    [InlineData("/slide иконка компас для обучения", "компас для обучения", "иконка компас для обучения")]
    public void Gate_accepts_slide_subcommands(string message, string iconDescription, string brief)
    {
        Assert.True(IconIntentGate.TrySelect(message, out var intent));
        Assert.Equal(IconRequestKind.Slide, intent.Kind);
        Assert.Equal(2, intent.VariantCount);
        Assert.Equal(iconDescription, intent.Description);
        Assert.Equal(brief, intent.SlideBrief);
    }

    [Fact]
    public void Slide_copy_parser_accepts_title_and_bullets()
    {
        Assert.True(IconSlideComposer.TryParseSlideCopy("TITLE: Настройки\nBULLETS:\n- Быстрый доступ\n- Единый стиль", out var copy));
        Assert.Equal("Настройки", copy.Title);
        Assert.Equal(2, copy.Bullets.Count);
    }

    [Fact]
    public void Slide_composer_builds_safe_layout_svg_with_icon_and_text()
    {
        const string icon = "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><circle cx=\"32\" cy=\"32\" r=\"18\" fill=\"#24324a\"/></svg>";
        var composed = IconSlideComposer.Compose(new SlideCopy("Настройки", ["Быстрый доступ", "Единый стиль"]), icon);
        Assert.Contains("<text", composed, StringComparison.Ordinal);
        Assert.Contains("<circle", composed, StringComparison.Ordinal);
        Assert.Equal(composed, IconGenerationService.NormalizeSvg(composed));
    }

    [Fact]
    public async Task Slide_subcommand_returns_text_icons_and_composed_preview()
    {
        const string slideCopy = "TITLE: Настройки\nBULLETS:\n- Быстрый доступ\n- Единый стиль";
        await using var fixture = await Fixture.CreateAsync(
            slideCopy,
            "- gear silhouette\n- rounded teeth\n- center hole",
            CompositionPlan,
            DetailedSvgA,
            StrictPass,
            DetailedSvgB,
            StrictPass);
        Assert.True(IconIntentGate.TrySelect("Создай слайд для презентации про настройки с иконкой шестеренки", out var intent));
        var icons = new IconGenerationService(fixture.Model, fixture.Store);
        var result = await new IconSlideCompositionService(fixture.Model, icons).ComposeAsync(intent, "minimal", CancellationToken.None);

        Assert.False(result.IsFallback);
        Assert.Equal(2, result.Variants.Count);
        Assert.Contains("Настройки", result.SlideText, StringComparison.Ordinal);
        Assert.StartsWith("data:image/svg+xml;base64,", result.ComposedSlidePreviewDataUri, StringComparison.Ordinal);
    }

    [Fact]
    public void Orchestration_does_not_stage_icon_requests()
    {
        var orchestration = new TaskOrchestrationService(
            null!, null!, null!, null!, null!);
        Assert.False(orchestration.RequiresStagedProgress("Создай иконку шестеренки для панели настроек"));
        Assert.False(orchestration.RequiresStagedProgress("Создай слайд для презентации про настройки с иконкой шестеренки"));
        Assert.False(orchestration.RequiresStagedProgress("/mermaid checkout flow"));
    }

    [Fact]
    public void Feature_parser_accepts_bullets_and_numbered_lines()
    {
        Assert.True(IconGenerationService.TryParseFeatureList("- striped lighthouse tower\n- circular lantern room\n- rocky base", out var features));
        Assert.Equal(3, features.Count);
        Assert.True(IconGenerationService.TryParseFeatureList("1. compass needle\n2. circular bezel", out features));
        Assert.Equal(2, features.Count);
        Assert.False(IconGenerationService.TryParseFeatureList("just prose", out _));
    }

    [Fact]
    public async Task Generator_passes_decomposed_features_into_variant_prompt()
    {
        await using var fixture = await Fixture.CreateAsync(
            LighthouseFeatures,
            CompositionPlan,
            DetailedSvgA,
            DetailedSvgB);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("lighthouse on a rock", 2, StrictSilhouette: false), "minimal", CancellationToken.None);

        Assert.False(result.IsFallback);
        Assert.Equal(2, result.Variants.Count);
        Assert.Contains("striped lighthouse tower", fixture.Model.UserData[2], StringComparison.Ordinal);
        Assert.Contains("circular lantern room", fixture.Model.UserData[2], StringComparison.Ordinal);
        Assert.Contains("rocky base", fixture.Model.UserData[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generator_normalizes_model_svg_to_safe_data_uris()
    {
        await using var fixture = await Fixture.CreateAsync(
            LighthouseFeatures,
            CompositionPlan,
            DetailedSvgA,
            DetailedSvgB,
            DetailedSvgC);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("Sunrise mark", 3, StrictSilhouette: false), "minimal", CancellationToken.None);

        Assert.Equal(3, result.Variants.Count);
        Assert.All(result.Variants, variant => Assert.StartsWith("data:image/svg+xml;base64,", variant.PreviewDataUri, StringComparison.Ordinal));
        Assert.DoesNotContain("<svg", result.Variants[0].PreviewDataUri, StringComparison.OrdinalIgnoreCase);
        Assert.False(result.IsFallback);
    }

    [Fact]
    public async Task Invalid_model_payload_returns_no_unrelated_fallback_preview()
    {
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, "<svg><script>alert(1)</script></svg>", "still not json");
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("Unsafe", 3, StrictSilhouette: false), "minimal", CancellationToken.None);
        Assert.True(result.IsFallback); Assert.Empty(result.Variants); Assert.Equal(6, fixture.Model.Calls);
    }

    [Fact]
    public async Task Invalid_first_svg_is_repaired_once_without_echoing_unsafe_markup()
    {
        const string repaired = "<svg viewBox=\"0 0 64 64\"><circle cx=\"32\" cy=\"32\" r=\"20\" fill=\"#24324a\"/><path d=\"M32 8 L34 18 L30 18 Z\" fill=\"#24324a\"/></svg>";
        const string second = "<svg viewBox=\"0 0 64 64\"><rect x=\"16\" y=\"16\" width=\"32\" height=\"32\" fill=\"#24324a\"/><circle cx=\"32\" cy=\"32\" r=\"8\" fill=\"#fff\"/></svg>";
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, "<svg><script>UNSAFE_MARKUP</script></svg>", repaired, second);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("Safe request", 2, StrictSilhouette: false), "minimal", CancellationToken.None);

        Assert.Equal(5, fixture.Model.Calls); Assert.Equal(2, result.Variants.Count); Assert.False(result.IsFallback);
        Assert.DoesNotContain(fixture.Model.UserData, item => item.Contains("UNSAFE_MARKUP", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Strict_slots_accept_score_85_with_no_missing_features()
    {
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, DetailedSvgA, StrictPass, DetailedSvgB, StrictPass);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("lighthouse tower subject", 2), "minimal", CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.All(result.Variants, variant => { Assert.Equal(85, variant.QualityScore); Assert.Null(variant.QualityNote); });
    }

    [Fact]
    public async Task Structurally_safe_strict_slot_exhaustion_returns_basic_variant()
    {
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, DetailedSvgA, StrictPass,
            DetailedSvgB, StrictFail, DetailedSvgB, StrictFail, DetailedSvgB, StrictFail);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("lighthouse tower subject", 2), "minimal", CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.Equal(2, result.Variants.Count);
        Assert.Equal("model-basic", result.Variants[1].Provenance);
    }

    [Fact]
    public async Task Strict_rejection_supplies_bounded_missing_features_to_next_candidate()
    {
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan,
            DetailedSvgA, StrictFail, DetailedSvgB, StrictPass, DetailedSvgC, StrictPass);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("lighthouse tower subject", 2), "minimal", CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.Contains("Missing features to add literally: required feature.", fixture.Model.UserData[4], StringComparison.Ordinal);
        Assert.Contains("one literal subject only", fixture.Model.UserData[4], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("маяк на скале")]
    [InlineData("компас")]
    [InlineData("шестеренка настроек")]
    [InlineData("lighthouse")]
    [InlineData("рыба")]
    [InlineData("рыбка")]
    [InlineData("рыбки")]
    [InlineData("fish")]
    [InlineData("котёнок")]
    [InlineData("котёнка")]
    [InlineData("cat")]
    [InlineData("kitten")]
    public async Task Closed_primitive_aliases_use_two_host_templates_without_model_calls(string description)
    {
        await using var fixture = await Fixture.CreateAsync();
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent(description, 2), "minimal", CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.Equal(2, result.Variants.Count);
        Assert.Equal(0, fixture.Model.Calls);
        Assert.All(result.Variants, variant => { Assert.Equal("host-template", variant.Provenance); Assert.Null(variant.QualityScore); Assert.Null(variant.QualityNote); });
    }

    [Fact]
    public async Task Near_miss_primitive_description_stays_on_model_path()
    {
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, DetailedSvgA, StrictPass, DetailedSvgB, StrictPass);
        await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("маяк у моря", 2), "minimal", CancellationToken.None);
        Assert.True(fixture.Model.Calls > 0);
    }

    [Fact]
    public async Task Fish_near_miss_never_selects_host_template()
    {
        const string placeholder = "<svg viewBox=\"0 0 64 64\"><circle cx=\"32\" cy=\"32\" r=\"18\"/></svg>";
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, placeholder, placeholder, placeholder);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("рыбка в аквариуме", 2), "minimal", CancellationToken.None);
        Assert.True(fixture.Model.Calls > 0);
        Assert.True(result.IsFallback);
        Assert.Empty(result.Variants);
    }

    [Fact]
    public async Task Cat_near_miss_never_selects_host_template()
    {
        const string placeholder = "<svg viewBox=\"0 0 64 64\"><circle cx=\"32\" cy=\"32\" r=\"18\"/></svg>";
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, placeholder, placeholder, placeholder);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("котенок в корзине", 2), "minimal", CancellationToken.None);
        Assert.True(fixture.Model.Calls > 0);
        Assert.True(result.IsFallback);
        Assert.Empty(result.Variants);
    }

    [Fact]
    public async Task Strict_generation_keeps_safe_basic_slot_and_strict_slot_without_extra_calls()
    {
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan,
            DetailedSvgA, BasicPass, DetailedSvgB, BasicPass, DetailedSvgC, BasicPass,
            DetailedSvgA, StrictPass);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("lighthouse tower subject", 2), "minimal", CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.Equal(2, result.Variants.Count);
        Assert.Equal("model-basic", result.Variants[0].Provenance);
        Assert.Null(result.Variants[0].QualityScore);
        Assert.Equal("Базовый вариант модели: безопасная SVG-структура; соответствие предмету не подтверждено строгой проверкой.", result.Variants[0].QualityNote);
        Assert.Equal("model-strict", result.Variants[1].Provenance);
        Assert.Equal(85, result.Variants[1].QualityScore);
        Assert.Equal(10, fixture.Model.Calls);
    }

    [Fact]
    public void Normalizer_rejects_active_or_external_svg_features()
    {
        Assert.Throws<InvalidOperationException>(() => IconGenerationService.NormalizeSvg("<svg viewBox=\"0 0 64 64\"><script>alert(1)</script></svg>"));
        Assert.Throws<InvalidOperationException>(() => IconGenerationService.NormalizeSvg("<svg viewBox=\"0 0 64 64\"><path d=\"M0 0\" style=\"fill:url(https://example.test/x)\"/></svg>"));
        var normalized = IconGenerationService.NormalizeSvg("<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M0 0\"/></svg>");
        Assert.Contains("xmlns=\"http://www.w3.org/2000/svg\"", normalized, StringComparison.Ordinal);
        Assert.Contains("<path", normalized, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Here is it:\n<svg viewBox=\"0 0 64 64\"><circle cx=\"32\" cy=\"32\" r=\"18\"/></svg>\nDone")]
    [InlineData("```svg\n<svg viewBox=\"0 0 64 64\"><circle cx=\"32\" cy=\"32\" r=\"18\"/></svg>\n```")]
    public async Task Wrapped_single_svg_is_accepted_by_non_strict_intake(string wrapped)
    {
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, wrapped, DetailedSvgB);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("lighthouse tower subject", 2, StrictSilhouette: false), "minimal", CancellationToken.None);
        Assert.False(result.IsFallback);
    }

    [Fact]
    public async Task Wrapped_single_svg_is_accepted_by_strict_intake()
    {
        var wrapped = $"reasoning wrapper\n{DetailedSvgA}\nfinal";
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, wrapped, StrictPass, DetailedSvgB, StrictPass);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("lighthouse tower subject", 2), "minimal", CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.All(result.Variants, variant => Assert.Equal("model-strict", variant.Provenance));
    }

    [Fact]
    public async Task Strict_svg_format_failure_uses_short_rescue_without_echoing_raw_response()
    {
        const string invalid = "thinking... not an svg";
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, invalid, DetailedSvgA, StrictPass, DetailedSvgB, StrictPass);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("house", 2), "minimal", CancellationToken.None);
        Assert.False(result.IsFallback);
        Assert.Contains("Return exactly one SVG element", fixture.Model.UserData[3], StringComparison.Ordinal);
        Assert.DoesNotContain(invalid, fixture.Model.UserData[3], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<svg viewBox=\"0 0 64 64\"></svg><svg viewBox=\"0 0 64 64\"></svg>")]
    [InlineData("text <svg viewBox=\"0 0 64 64\"><circle cx=\"1\" cy=\"1\" r=\"1\">")]
    [InlineData("not svg at all")]
    [InlineData("text <svg viewBox=\"0 0 64 64\"><script>alert(1)</script></svg>")]
    public async Task Invalid_or_unsafe_wrapped_svg_is_rejected(string wrapped)
    {
        await using var fixture = await Fixture.CreateAsync(LighthouseFeatures, CompositionPlan, wrapped, wrapped, wrapped, wrapped);
        var result = await new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("lighthouse tower subject", 2, StrictSilhouette: false), "minimal", CancellationToken.None);
        Assert.True(result.IsFallback);
        Assert.Empty(result.Variants);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Invalid_public_variant_count_is_rejected_before_profile_or_model_call(int count)
    {
        await using var fixture = await Fixture.CreateAsync("{}");
        await Assert.ThrowsAsync<ArgumentException>(() => new IconGenerationService(fixture.Model, fixture.Store).GenerateAsync(new IconIntent("valid", count), "missing-profile", CancellationToken.None));
        Assert.Equal(0, fixture.Model.Calls);
    }

    [Fact]
    public async Task Profiles_are_revisioned_and_cannot_replace_builtins()
    {
        await using var fixture = await Fixture.CreateAsync("{}");
        var current = await fixture.Store.GetAsync(CancellationToken.None);
        var saved = await fixture.Store.SaveAsync(current.Revision, [new IconStyleProfile("calm", "Calm", "ocean", 3, true)], CancellationToken.None);
        Assert.Contains(saved.Profiles, item => item.Id == "minimal" && item.IsBuiltIn);
        Assert.Contains(saved.Profiles, item => item.Id == "calm" && !item.IsBuiltIn);
        await Assert.ThrowsAsync<IconProfilesRevisionConflictException>(() => fixture.Store.SaveAsync(current.Revision, [], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Store.SaveAsync(saved.Revision, [new IconStyleProfile("minimal", "Bad", "mono", 2, false)], CancellationToken.None));
    }

    private sealed class StubModel(params string[] responses) : ILocalModelCompleter
    {
        public int Calls { get; private set; }
        public List<string> UserData { get; } = [];
        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            UserData.Add(userData);
            Calls++;
            return Task.FromResult(new LlamaResult(responses[Math.Min(Calls - 1, responses.Length - 1)], new Usage(null, null, null)));
        }
    }
    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(string path, IconStyleProfileStore store, StubModel model) { Path = path; Store = store; Model = model; }
        public string Path { get; } public IconStyleProfileStore Store { get; } public StubModel Model { get; }
        public static async Task<Fixture> CreateAsync(params string[] responses)
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "small-yuki-icons-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path);
            var store = new IconStyleProfileStore(new YukiOptions("http://127.0.0.1:8081/v1/", "test", path, "test", 30, Directory.GetCurrentDirectory(), 16));
            await store.GetAsync(CancellationToken.None); return new Fixture(path, store, new StubModel(responses));
        }
        public ValueTask DisposeAsync() { Directory.Delete(Path, true); return ValueTask.CompletedTask; }
    }
}

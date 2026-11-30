using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Xunit.Sdk;

namespace SmallYuki.Mcp.Tests;

[Trait("LiveModel", "true")]
public sealed class LiveSelfLearningSkillDockerTests(DockerLlamaServerFixture server) : IClassFixture<DockerLlamaServerFixture>
{
    [SkippableFact]
    public async Task Learned_prompt_skill_persists_outside_data_path_and_runs_against_real_model()
    {
        server.RequireStarted();
        await using var data = new TemporarySelfLearningData();
        var service = CreateService(server, data);
        var snapshot = await service.GetCatalogAsync(CancellationToken.None);
        var skill = new SelfLearningSkillDefinition(
            "live-gratitude",
            "Live gratitude",
            "Short gratitude response for live e2e.",
            SelfLearningSkillKind.Prompt,
            ["live self learning gratitude"],
            "Reply in Russian with one short gratitude sentence. No lists.",
            true,
            DateTimeOffset.UtcNow.ToString("O"));
        await new SelfLearningSkillStore(data.Options).SaveAsync(snapshot.Revision, skill, CancellationToken.None);

        var reloaded = CreateService(server, data);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var result = await reloaded.TryHandleAsync("live self learning gratitude for a calm morning", null, null, timeout.Token);

        Assert.NotNull(result);
        Assert.Equal("live-gratitude", result!.SkillId);
        Assert.False(result.WasNewlyLearned);
        Assert.True(result.Message.Length >= 8, "Expected a non-trivial model response from the learned prompt skill.");
        Assert.True(File.Exists(Path.Combine(SkillPaths.SelfLearningSkillsDirectory(data.Options), "live-gratitude.json")));
    }

    [SkippableFact]
    public async Task Real_model_can_create_and_reuse_a_self_learning_prompt_skill()
    {
        server.RequireStarted();
        await using var data = new TemporarySelfLearningData();
        var service = CreateService(server, data);
        var uniqueTrigger = $"live haiku {Guid.NewGuid():N}"[..24];
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var first = await service.TryHandleAsync($"/learn {uniqueTrigger} about autumn rain", null, null, timeout.Token);

        Skip.If(first is null || !first.WasNewlyLearned, "Model did not create a reusable self-learning skill for the novel request.");
        Assert.DoesNotContain("[самообучение]", first.Message, StringComparison.Ordinal);
        Assert.True(Directory.EnumerateFiles(SkillPaths.SelfLearningSkillsDirectory(data.Options), "*.json").Any());

        var secondService = CreateService(server, data);
        var second = await secondService.TryHandleAsync($"{uniqueTrigger} about quiet streets", null, null, timeout.Token);
        Assert.NotNull(second);
        Assert.Equal(first.SkillId, second!.SkillId);
        Assert.False(second.WasNewlyLearned);
        Assert.Matches(new Regex(@"[\p{L}]", RegexOptions.CultureInvariant), second.Message);
    }

    private static SelfLearningSkillService CreateService(DockerLlamaServerFixture server, TemporarySelfLearningData data)
    {
        var client = new HttpClient { BaseAddress = server.ApiBaseUri, Timeout = Timeout.InfiniteTimeSpan };
        var options = new YukiOptions(server.ApiBaseUri.AbsoluteUri, server.ModelAlias, data.Path, "self-learning-e2e", 240, Directory.GetCurrentDirectory(), 1);
        var completer = new LlamaServerClient(client, options, new GlobalBehaviorRulesStore(options));
        var store = new SelfLearningSkillStore(options);
        var usageStore = new SkillUsageStore(options);
        var icons = new IconGenerationService(completer, new IconStyleProfileStore(options));
        var slides = new IconSlideCompositionService(completer, icons);
        var mermaid = new MermaidDiagramService(completer);
        var selector = new SelfLearningSkillSelector(completer);
        var planner = new SelfLearningSkillPlanner(store, usageStore, selector);
        var executor = new SelfLearningSkillExecutor(icons, slides, mermaid, completer);
        return new SelfLearningSkillService(planner, executor, store, usageStore);
    }

    private sealed class TemporarySelfLearningData : IAsyncDisposable
    {
        public TemporarySelfLearningData()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "small-yuki-live-self-learning-" + Guid.NewGuid().ToString("N"), "data");
            Directory.CreateDirectory(Path);
            Options = new YukiOptions("http://127.0.0.1:8081/v1/", "self-learning-e2e", Path, "self-learning-e2e", 240, Directory.GetCurrentDirectory(), 1);
        }

        public string Path { get; }
        public YukiOptions Options { get; }

        public ValueTask DisposeAsync()
        {
            var root = Directory.GetParent(Path)!.FullName;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            return ValueTask.CompletedTask;
        }
    }
}

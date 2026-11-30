using System.Net.Http.Json;
using SmallYuki.Mcp;
using Xunit.Abstractions;
using System.Text.Json;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Opt-in semantic coverage gate on the real local model through the production one-shot executor
/// and wire parser. No file, MCP read, policy grant, retry or repair is available to the model.
/// </summary>
[Trait("LiveModel", "true")]
public sealed class MiniAssistantLiveQualityTests(ITestOutputHelper output)
{
    [SkippableTheory]
    [InlineData("Осталось: проверить отмену до начала запроса; проверить отмену во время генерации.",
        "проверить отмену до начала запроса", "проверить отмену во время генерации")]
    [InlineData("TODO: test cancellation before dispatch; test cancellation during generation.",
        "test cancellation before dispatch", "test cancellation during generation")]
    [InlineData("Мария отвечает за отчёт. Иван отвечает за тесты.",
        "Мария отвечает за отчёт", "Иван отвечает за тесты")]
    [InlineData("Maria owns the report. Ivan owns the tests.",
        "Maria owns the report", "Ivan owns the tests")]
    [InlineData("Нужно: обновить README; добавить тест тайм-аута.",
        "обновить README", "добавить тест тайм-аута")]
    [InlineData("Tests have not run. The build succeeded.",
        "Tests have not run", "The build succeeded")]
    [InlineData("Алёна проверяет платёж. Артём готовит отчёт.",
        "Алёна проверяет платёж", "Артём готовит отчёт")]
    [InlineData("The retry limit is 3. The timeout is 8 seconds.",
        "The retry limit is 3", "The timeout is 8 seconds")]
    [InlineData("---", "", "")]
    /// <summary>
    /// Requires both literal source items, or an empty result for a punctuation-only input.
    /// </summary>
    /// <param name="source">Synthetic text sent to the local model.</param>
    /// <param name="first">First required literal evidence fragment; empty marks the empty-source case.</param>
    /// <param name="second">Second required literal evidence fragment.</param>
    /// <returns>Completes when semantic coverage and the execution receipt pass.</returns>
    public async Task Extraction_covers_explicit_source_items(string source, string first, string second)
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("SMALL_YUKI_MINI_LIVE_QUALITY") == "true",
            "Set SMALL_YUKI_MINI_LIVE_QUALITY=true to send synthetic examples to the local model.");

        // The endpoint is fixed loopback: running this test never routes source data to a remote provider.
        using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:8081/v1/"), Timeout = Timeout.InfiniteTimeSpan };
        var executor = new MiniAssistantExecutor(new LoopbackCompleter(http, output));
        var result = await executor.ExecuteAsync(new("extract", source), CancellationToken.None);

        output.WriteLine(JsonSerializer.Serialize(result));
        Assert.Equal("completed", result.Status);
        Assert.Equal(1, result.ModelCalls);
        Assert.False(result.Provenance.ToolAttempted);
        if (first.Length == 0)
        {
            Assert.Empty(result.Items);
            return;
        }

        // Valid JSON alone is insufficient: every expected fact needs its own supported item.
        Assert.Equal(2, result.Items.Count);
        foreach (var expected in new[] { first, second })
        {
            Assert.Contains(result.Items, item => item.Evidence.Contains(expected, StringComparison.Ordinal));
        }
    }

    /// <summary>Checks a real long prose answer through the ordinary continuation pipeline, with a deliberately small segment budget.</summary>
    [SkippableFact]
    public async Task Long_answer_is_returned_as_one_complete_text()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("SMALL_YUKI_MINI_LIVE_QUALITY") == "true", "Explicit local model opt-in required.");
        var root = Path.Combine(Path.GetTempPath(), "yuki-long-answer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "small-yuki-local", root, "live-fixture", 30, root, 16,
                FinalResponseTokens: 64, MaximumResponseContinuations: 32);
            using var http = new HttpClient { BaseAddress = new Uri(options.LlamaBaseUrl), Timeout = TimeSpan.FromSeconds(40) };
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            var manager = new ApprovedMcpClientManager(options, policy, Microsoft.Extensions.Logging.Abstractions.NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(new LlamaServerClient(http, options, rules),
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy), policy,
                new InteractionHistoryStore(options), new LocalYukiConfigurationReader(options, policy, manager, rules), runtimeOptions: options);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var result = await service.RunAsync("Напиши развёрнутое письмо коллеге о переносе встречи. Подробно объясни причины, предложи новую дату и опиши повестку. Заверши словами: КОНЕЦ ПИСЬМА.", deadline.Token);
            output.WriteLine(JsonSerializer.Serialize(new { result.CompletionStatus, result.ContinuationsUsed, result.FinishReason, characters = result.FinalAnswer.Length }));
            output.WriteLine(result.FinalAnswer);
            Assert.Equal(CompletionStatus.Complete, result.CompletionStatus);
            Assert.False(result.IsTruncated);
            Assert.True(result.ContinuationsUsed > 0);
            Assert.Contains("КОНЕЦ ПИСЬМА", result.FinalAnswer);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// Sends one production-format request to the already running loopback model and retains truncation metadata.
    /// </summary>
    private sealed class LoopbackCompleter(HttpClient http, ITestOutputHelper output) : ILocalModelCompleter
    {
        /// <summary>
        /// Performs one generation with host instructions and budgets; HTTP and parsing failures propagate to the executor.
        /// </summary>
        /// <param name="systemInstruction">Code-owned operation and safety instructions.</param>
        /// <param name="userData">Serialized caller data.</param>
        /// <param name="maxTokens">Host output token limit.</param>
        /// <param name="cancellationToken">Total executor deadline and caller cancellation.</param>
        /// <returns>The production wire parser's content, usage and truncation receipt.</returns>
        public async Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            using var response = await http.PostAsJsonAsync("chat/completions",
                LlamaCompletionRequest.Create("small-yuki-local", systemInstruction, userData, maxTokens), cancellationToken);
            response.EnsureSuccessStatusCode();
            var result = await LlamaCompletionResponse.ReadAsync(response, cancellationToken);
            output.WriteLine("Synthetic corpus model response: " + result.Content);
            return result;
        }
    }
}

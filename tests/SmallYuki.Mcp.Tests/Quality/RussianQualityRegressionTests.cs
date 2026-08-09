using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests.Quality;

/// <summary>Deterministic structural release gates for the synthetic Russian corpus; no live model or network is used.</summary>
public sealed class RussianQualityRegressionTests
{
    [Fact]
    public async Task Summary_is_stable_structured_and_measured_with_a_stubbed_local_response()
    {
        await using var harness = QualityHarness.Create(_ => Response(SyntheticRussianQualityCorpus.ExpectedSummary));
        var stopwatch = Stopwatch.StartNew();
        var results = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => harness.Service.SummarizeAsync(SyntheticRussianQualityCorpus.SummaryInput, "brief", CancellationToken.None)));
        stopwatch.Stop();

        Assert.Equal(SyntheticRussianQualityCorpus.Version, "ru-synthetic-v1");
        Assert.All(results, result => Assert.Equal(SyntheticRussianQualityCorpus.ExpectedSummary, result.Summary));
        Assert.All(results, result => Assert.DoesNotContain("задепло", result.Summary, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, harness.ModelCalls);
        Assert.InRange(stopwatch.ElapsedMilliseconds, 0, 5_000);
    }

    [Fact]
    public async Task Extraction_repairs_invalid_output_once_and_returns_the_closed_structure()
    {
        await using var harness = QualityHarness.Create(call => call == 1 ? Response("{invalid-json") : Response(SyntheticRussianQualityCorpus.RepairedExtractionJson));

        var result = await harness.Service.ExtractAsync(SyntheticRussianQualityCorpus.ExtractionInput, "tasks", CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Null(result.Diagnostic);
        Assert.Equal(2, harness.ModelCalls);
        var item = Assert.Single(result.Items.EnumerateArray());
        Assert.Equal("Проверить шаблон отчёта до пятницы", item.GetProperty("value").GetString());
        Assert.Equal("high", item.GetProperty("confidence").GetString());
        Assert.Equal(["confidence", "evidence", "value"], item.EnumerateObject().Select(property => property.Name).OrderBy(name => name));
    }

    [Fact]
    public async Task Compact_planning_contains_no_raw_phase_output_and_preserves_only_safe_structure()
    {
        await using var harness = QualityHarness.Create(_ => Response(SyntheticRussianQualityCorpus.CompactPlanningAnswer));

        var result = await harness.Orchestration.RunForDisplayAsync(
            SyntheticRussianQualityCorpus.CompactPlanningTask,
            OrchestrationDetailLevel.Compact,
            CancellationToken.None);

        Assert.Equal(OrchestrationDetailLevel.Compact, result.DetailLevel);
        Assert.NotNull(result.Compact);
        Assert.Null(result.Full);
        Assert.Equal(SyntheticRussianQualityCorpus.CompactPlanningAnswer, result.Compact.FinalAnswer);
        Assert.Equal(["Scope", "Worker (simple)"], result.Compact.PhaseSummaries.Select(phase => phase.Role));
        var serialized = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("\"output\"", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TaskId", serialized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unsupported_russian_task_is_truthfully_escalated_without_a_model_call()
    {
        await using var harness = QualityHarness.Create(_ => Response("must not be used"));

        var result = await harness.Orchestration.RunForDisplayAsync(
            SyntheticRussianQualityCorpus.UnsupportedTask,
            OrchestrationDetailLevel.Compact,
            CancellationToken.None);

        Assert.NotNull(result.Compact);
        Assert.False(result.Compact.IsTruncated);
        Assert.Empty(result.Compact.Candidates);
        Assert.Equal(0, harness.ModelCalls);
        Assert.Contains("Выполнение не начато", result.Compact.FinalAnswer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Truncation_is_explicit_in_the_compact_release_gate()
    {
        await using var harness = QualityHarness.Create(_ => Response("Неполный ответ", "length"), maximumContinuations: 0);

        var result = await harness.Orchestration.RunForDisplayAsync(
            SyntheticRussianQualityCorpus.CompactPlanningTask,
            OrchestrationDetailLevel.Compact,
            CancellationToken.None);

        Assert.NotNull(result.Compact);
        Assert.True(result.Compact.IsTruncated);
        Assert.Equal("length", result.Compact.FinishReason);
        Assert.Contains(result.Compact.RisksOrGaps, risk => risk.Contains("generation limit", StringComparison.OrdinalIgnoreCase));
    }

    private static HttpResponseMessage Response(string content, string finishReason = "stop") =>
        new()
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                choices = new[] { new { message = new { content }, finish_reason = finishReason } },
                usage = new { }
            }), Encoding.UTF8, "application/json")
        };

    private sealed class QualityHarness : IAsyncDisposable
    {
        private readonly string _root;
        private readonly HttpClient _http;
        private readonly LanceMemoryStore _memory;
        private readonly Func<int> _modelCalls;

        private QualityHarness(string root, HttpClient http, LanceMemoryStore memory, YukiToolService service, TaskOrchestrationService orchestration, Func<int> modelCalls)
        {
            _root = root;
            _http = http;
            _memory = memory;
            Service = service;
            Orchestration = orchestration;
            _modelCalls = modelCalls;
        }

        public YukiToolService Service { get; }
        public TaskOrchestrationService Orchestration { get; }
        public int ModelCalls => _modelCalls();

        public static QualityHarness Create(Func<int, HttpResponseMessage> response, int maximumContinuations = 3)
        {
            var root = Path.Combine(Path.GetTempPath(), $"small-yuki-quality-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, 16, MaximumResponseContinuations: maximumContinuations);
            var calls = 0;
            var http = new HttpClient(new StubHandler(_ => Task.FromResult(response(Interlocked.Increment(ref calls)))))
            {
                BaseAddress = new Uri(options.LlamaBaseUrl)
            };
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            var reader = new LocalFileReader(options, policy);
            var writer = new WorkspaceFileWriter(options, policy);
            var memory = new LanceMemoryStore(options);
            var history = new InteractionHistoryStore(options);
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var llama = new LlamaServerClient(http, options, rules);
            var orchestration = new TaskOrchestrationService(
                llama,
                new WorkspaceScout(options, reader, policy),
                policy,
                history,
                new LocalYukiConfigurationReader(options, policy, externalMcp, rules),
                runtimeOptions: options);
            var service = new YukiToolService(
                llama,
                memory,
                policy,
                reader,
                writer,
                new LocalModelTaskQueue(options),
                history,
                orchestration,
                externalMcp,
                new SimpleAppBuilder(writer, policy));
            return new QualityHarness(root, http, memory, service, orchestration, () => Volatile.Read(ref calls));
        }

        public async ValueTask DisposeAsync()
        {
            _http.Dispose();
            await _memory.DisposeAsync();
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request);
    }
}

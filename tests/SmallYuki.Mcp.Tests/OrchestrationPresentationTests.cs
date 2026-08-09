using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Behavioral coverage for the bounded default orchestration presentation.</summary>
public sealed class OrchestrationPresentationTests
{
    [Fact]
    public async Task Default_presentation_is_compact_bounded_and_has_no_raw_phase_output()
    {
        await using var system = TestSystem.Create();
        system.CreateWorkspaceCandidates(11);

        var response = await system.Tool.OrchestrateTaskPresentationAsync(ComplexTask, null, CancellationToken.None);

        Assert.Equal(OrchestrationDetailLevel.Compact, response.DetailLevel);
        Assert.Null(response.Full);
        var compact = Assert.IsType<CompactOrchestrationResult>(response.Compact);
        Assert.Equal("raw-phase-13", compact.FinalAnswer);
        Assert.Equal(compact.FinalAnswer, compact.Plan);
        Assert.Equal(10, compact.Candidates.Count);
        Assert.All(compact.Candidates, candidate => Assert.False(Path.IsPathRooted(candidate.Path)));
        Assert.Equal(OrchestrationScanStatus.Completed, compact.ScanStatus);
        Assert.Equal(ExpectedPhaseOrder, compact.PhaseSummaries.Select(phase => phase.Role));
        Assert.Contains(compact.PhaseSummaries, phase => phase.Role == "Critic" && !phase.IsTruncated && phase.FinishReason == "stop");

        var serialized = JsonSerializer.Serialize(response);
        Assert.DoesNotContain("\"output\"", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("raw-phase-01", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(system.Root, serialized, StringComparison.Ordinal);
        var history = Assert.Single(await system.History.ReadRecentAsync(1, CancellationToken.None));
        Assert.Equal("raw-phase-13", history.Output);
        Assert.Empty(history.Attachments ?? []);
        AssertTelemetry(system.Telemetry, expectedModelRequests: 13, expectedOrchestrations: 1);
    }

    [Fact]
    public async Task Explicit_full_presentation_retains_the_legacy_raw_execution_artifact()
    {
        await using var system = TestSystem.Create();
        system.CreateWorkspaceCandidates(11);

        var response = await system.Tool.OrchestrateTaskPresentationAsync(ComplexTask, "FULL", CancellationToken.None);

        Assert.Equal(OrchestrationDetailLevel.Full, response.DetailLevel);
        Assert.Null(response.Compact);
        var full = Assert.IsType<OrchestrationResult>(response.Full);
        Assert.Equal(11, full.FileMap.Count);
        Assert.Equal(ExpectedPhaseOrder, full.Subchats.Select(phase => phase.Role));
        Assert.Equal("raw-phase-01", full.Subchats.Single(phase => phase.Role == "Decomposition: 1/6").Output);
        Assert.Equal("raw-phase-13", full.FinalAnswer);
        Assert.Equal(OrchestrationScanStatus.Completed, full.ScanStatus);
        AssertTelemetry(system.Telemetry, expectedModelRequests: 13, expectedOrchestrations: 1);
    }

    [Fact]
    public async Task Invalid_presentation_detail_is_rejected_before_execution()
    {
        await using var system = TestSystem.Create();

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            system.Tool.OrchestrateTaskPresentationAsync(ComplexTask, "verbose", CancellationToken.None));

        Assert.Equal("detailLevel", exception.ParamName);
        Assert.Equal(0, system.ModelCalls);
        Assert.Empty(await system.History.ReadRecentAsync(1, CancellationToken.None));
        Assert.Equal(0, system.Telemetry.GetHealth().SampleCount);
    }

    [Fact]
    public async Task Underlying_sequential_execution_keeps_phase_order_history_attachments_and_telemetry()
    {
        await using var system = TestSystem.Create();
        system.CreateWorkspaceCandidates(11, includeMarkdown: true);

        var result = await system.Orchestration.RunAsync(ComplexTask, CancellationToken.None, historyOperation: "chat", historyChatId: "compact-test-chat");

        Assert.Equal(ExpectedPhaseOrder, result.Subchats.Select(phase => phase.Role));
        var attachment = Assert.Single(result.Attachments!);
        Assert.Equal("Readme.md", attachment.Name);
        Assert.DoesNotContain(system.Root, attachment.PreviewUrl, StringComparison.Ordinal);
        var history = Assert.Single(await system.History.ReadRecentAsync(1, CancellationToken.None));
        Assert.Equal("chat", history.Operation);
        Assert.Equal("compact-test-chat", history.ChatId);
        Assert.Single(history.Attachments!);
        AssertTelemetry(system.Telemetry, expectedModelRequests: 13, expectedOrchestrations: 1);
    }

    private static readonly string[] ExpectedPhaseOrder =
    [
        "Scope", "Decomposition: 1/6", "Decomposition: 2/6", "Decomposition: 3/6", "Decomposition: 4/6", "Decomposition: 5/6", "Decomposition: 6/6",
        "Role assignments", "Scout: file map", "Scout: methods", "Architect / key specialist", "Developer", "UI designer", "QA", "Critic"
    ];

    private const string ComplexTask = "Исправь bug в коде Service и добавь простой интерфейс";

    private static void AssertTelemetry(YukiOperationTelemetry telemetry, int expectedModelRequests, int expectedOrchestrations)
    {
        var health = telemetry.GetHealth();
        Assert.True(health.Enabled);
        Assert.Equal(expectedModelRequests + expectedOrchestrations, health.SampleCount);
        Assert.Contains(health.Aggregates, aggregate => aggregate.Stage == YukiOperationStage.ModelRequest && aggregate.Outcome == YukiOperationOutcome.Succeeded && aggregate.Count == expectedModelRequests);
        Assert.Contains(health.Aggregates, aggregate => aggregate.Stage == YukiOperationStage.TaskOrchestration && aggregate.Outcome == YukiOperationOutcome.Succeeded && aggregate.Count == expectedOrchestrations);
    }

    private sealed class TestSystem : IAsyncDisposable
    {
        private readonly HttpClient _http;
        private readonly LanceMemoryStore _memory;

        private TestSystem(string root, HttpClient http, LanceMemoryStore memory, InteractionHistoryStore history, YukiOperationTelemetry telemetry, TaskOrchestrationService orchestration, YukiToolService tool, Func<int> modelCalls)
        {
            Root = root;
            _http = http;
            _memory = memory;
            History = history;
            Telemetry = telemetry;
            Orchestration = orchestration;
            Tool = tool;
            _modelCalls = modelCalls;
        }

        private readonly Func<int> _modelCalls;

        public string Root { get; }
        public InteractionHistoryStore History { get; }
        public YukiOperationTelemetry Telemetry { get; }
        public TaskOrchestrationService Orchestration { get; }
        public YukiToolService Tool { get; }
        public int ModelCalls => _modelCalls();

        public static TestSystem Create()
        {
            var root = Path.Combine(Path.GetTempPath(), $"small-yuki-presentation-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, 16, PrivateMetricsEnabled: true);
            var modelCalls = 0;
            var http = new HttpClient(new StubHandler(_ => Task.FromResult(Response($"raw-phase-{Interlocked.Increment(ref modelCalls):D2}"))))
            {
                BaseAddress = new Uri(options.LlamaBaseUrl)
            };
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            var telemetry = new YukiOperationTelemetry(options);
            var llama = new LlamaServerClient(http, options, rules, new InProcessModelAdmission(options), new PrivateModelMetrics(options), telemetry);
            var history = new InteractionHistoryStore(options);
            var reader = new LocalFileReader(options, policy);
            var writer = new WorkspaceFileWriter(options, policy);
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var attachments = new WorkspaceAttachmentService(options, reader, policy);
            var orchestration = new TaskOrchestrationService(
                llama,
                new WorkspaceScout(options, reader, policy),
                policy,
                history,
                new LocalYukiConfigurationReader(options, policy, externalMcp, rules),
                attachments,
                options,
                telemetry);
            var memory = new LanceMemoryStore(options);
            var tool = new YukiToolService(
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
            return new TestSystem(root, http, memory, history, telemetry, orchestration, tool, () => Volatile.Read(ref modelCalls));
        }

        public void CreateWorkspaceCandidates(int count, bool includeMarkdown = false)
        {
            for (var index = 1; index <= count; index++)
            {
                File.WriteAllText(Path.Combine(Root, $"Service{index:D2}.cs"), "public sealed class Service { }");
            }

            if (includeMarkdown)
            {
                File.WriteAllText(Path.Combine(Root, "Readme.md"), "# Safe attachment");
            }
        }

        public async ValueTask DisposeAsync()
        {
            _http.Dispose();
            await _memory.DisposeAsync();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static HttpResponseMessage Response(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($"{{\"choices\":[{{\"message\":{{\"content\":\"{content}\"}},\"finish_reason\":\"stop\"}}],\"usage\":{{}}}}", Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request);
    }
}

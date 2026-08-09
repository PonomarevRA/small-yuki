using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests.Smoke;

/// <summary>
/// Local deterministic release smoke. Run with:
/// dotnet test tests/SmallYuki.Mcp.Tests/SmallYuki.Mcp.Tests.csproj --no-restore --filter FullyQualifiedName~DeterministicLocalSmokeTests
/// </summary>
public sealed class DeterministicLocalSmokeTests
{
    [Fact]
    public async Task Ordered_local_smoke_contract_passes_without_live_services()
    {
        await using var system = await SmokeSystem.CreateAsync();

        // 1. Health
        var health = await system.Tool.HealthAsync(CancellationToken.None);
        Assert.True(health.LlamaServerReachable);

        // 2. Direct summary
        var summary = await system.Tool.SummarizeAsync("Safe smoke summary input.", "brief", CancellationToken.None);
        Assert.False(string.IsNullOrWhiteSpace(summary.Summary));

        // 3. Queued summary
        var queued = await system.Tool.EnqueueSummaryAsync("Safe queued input.", "brief", CancellationToken.None);
        var completed = await WaitForQueuedSummaryAsync(system.Tool, queued.Id);
        Assert.Equal("completed", completed.Status);
        Assert.False(string.IsNullOrWhiteSpace(completed.Summary));

        // 4. All supported extraction kinds
        foreach (var kind in new[] { "tasks", "events", "contacts", "facts" })
        {
            var extraction = await system.Tool.ExtractAsync("Safe structured input.", kind, CancellationToken.None);
            Assert.Null(extraction.Diagnostic);
            Assert.Equal(JsonValueKind.Array, extraction.Items.ValueKind);
        }

        // 5. Default compact, scoped orchestration
        var orchestration = await system.Tool.OrchestrateTaskPresentationAsync("Исправь bug в коде и добавь тест", null, CancellationToken.None);
        var compact = Assert.IsType<CompactOrchestrationResult>(orchestration.Compact);
        Assert.Null(orchestration.Full);
        Assert.InRange(compact.Candidates.Count, 0, 10);
        Assert.All(compact.Candidates, candidate => Assert.False(Path.IsPathRooted(candidate.Path)));

        // 6. Preview followed by a negative apply: no write is allowed.
        var preview = system.Tool.ProposeSimpleApp(new SimpleAppProposalRequest("Safe checklist", "smoke-checklist", "checklist"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            system.Tool.ApplySimpleAppPlanAsync(new SimpleAppApplyRequest(preview.ProposalId, Approved: false), CancellationToken.None));
        Assert.False(Directory.Exists(Path.Combine(system.Root, "smoke-checklist")));

        // 7. Explicitly approved local stdio MCP call.
        using var arguments = JsonDocument.Parse("{}");
        var external = await system.Tool.CallApprovedMcpToolAsync(
            new ApprovedMcpToolCall("smoke", "read", arguments.RootElement.Clone()),
            CancellationToken.None);
        Assert.False(external.IsError);
        Assert.Equal("completed", external.Reason);
        Assert.Equal(JsonValueKind.Array, external.Content.ValueKind);

        // Public smoke diagnostics must remain content/path/source/id free.
        var publicResult = JsonSerializer.Serialize(new { health, orchestration, external });
        Assert.DoesNotContain(system.Root, publicResult, StringComparison.Ordinal);
        Assert.DoesNotContain("Safe smoke", publicResult, StringComparison.Ordinal);
    }

    private static async Task<QueuedTaskResult> WaitForQueuedSummaryAsync(YukiToolService tool, string id)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var state = tool.GetQueuedTask(id);
            if (state.Status == "completed")
            {
                return state;
            }

            await Task.Delay(10);
        }

        throw new Xunit.Sdk.XunitException("Local smoke queued summary did not complete within its bounded wait.");
    }

    private sealed class SmokeSystem : IAsyncDisposable
    {
        private const string McpFixture = """
            #!/bin/sh
            while IFS= read -r message; do
              id=$(printf '%s' "$message" | sed -n 's/.*"id":[[:space:]]*\([^,}]*\).*/\1/p')
              case "$message" in
                *'"method":"initialize"'*) printf '{"jsonrpc":"2.0","id":%s,"result":{"protocolVersion":"2025-03-26","capabilities":{"tools":{}},"serverInfo":{"name":"smoke","version":"1"}}}\n' "$id" ;;
                *'"method":"tools/list"'*) printf '{"jsonrpc":"2.0","id":%s,"result":{"tools":[{"name":"read","description":"smoke","inputSchema":{"type":"object"}}]}}\n' "$id" ;;
                *'"method":"tools/call"'*) printf '{"jsonrpc":"2.0","id":%s,"result":{"content":[{"type":"text","text":"ok"}]}}\n' "$id" ;;
              esac
            done
            """;

        private readonly HttpClient _http;
        private readonly LanceMemoryStore _memory;
        private readonly LocalModelTaskQueue _queue;

        private SmokeSystem(string root, HttpClient http, LanceMemoryStore memory, LocalModelTaskQueue queue, YukiToolService tool)
        {
            Root = root;
            _http = http;
            _memory = memory;
            _queue = queue;
            Tool = tool;
        }

        public string Root { get; }
        public YukiToolService Tool { get; }

        public static async Task<SmokeSystem> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), $"small-yuki-smoke-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "smoke", Path.Combine(root, "data"), "smoke", 30, root, 16);
            var http = new HttpClient(new StubHandler(request => Task.FromResult(ModelResponse(request)))) { BaseAddress = new Uri(options.LlamaBaseUrl) };
            var policy = new LocalPolicyStore(options);
            await policy.SaveAsync(LocalPolicy.Default with { McpClientEnabled = true }, CancellationToken.None);
            var rules = new GlobalBehaviorRulesStore(options);
            var external = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var script = Path.Combine(root, "smoke-mcp.sh");
            await File.WriteAllTextAsync(script, McpFixture, CancellationToken.None);
            await external.SaveConfigurationAsync(new McpClientConfiguration([
                new ApprovedMcpServer("smoke", "/bin/sh", [script], root, ["read"])
            ]), CancellationToken.None);

            var llama = new LlamaServerClient(http, options, rules);
            var history = new InteractionHistoryStore(options);
            var reader = new LocalFileReader(options, policy);
            var writer = new WorkspaceFileWriter(options, policy);
            var queue = new LocalModelTaskQueue(options);
            await queue.StartAsync(CancellationToken.None);
            var orchestration = new TaskOrchestrationService(
                llama,
                new WorkspaceScout(options, reader, policy),
                policy,
                history,
                new LocalYukiConfigurationReader(options, policy, external, rules),
                new WorkspaceAttachmentService(options, reader, policy),
                options);
            var memory = new LanceMemoryStore(options);
            await memory.InitializeAsync();
            var tool = new YukiToolService(llama, memory, policy, reader, writer, queue, history, orchestration, external, new SimpleAppBuilder(writer, policy));
            File.WriteAllText(Path.Combine(root, "Smoke.cs"), "public sealed class Smoke { }");
            return new SmokeSystem(root, http, memory, queue, tool);
        }

        public async ValueTask DisposeAsync()
        {
            await _queue.StopAsync(CancellationToken.None);
            _http.Dispose();
            await _memory.DisposeAsync();
            Directory.Delete(Root, recursive: true);
        }

        private static HttpResponseMessage ModelResponse(HttpRequestMessage request) => request.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"[]\"},\"finish_reason\":\"stop\"}],\"usage\":{}}", Encoding.UTF8, "application/json")
            };
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request);
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Privacy, bounds, and fixed-outcome contract coverage for opt-in host-local telemetry.</summary>
public sealed class TelemetryContractTests
{
    [Fact]
    public void Disabled_telemetry_retains_no_samples_or_aggregates()
    {
        var telemetry = new YukiOperationTelemetry(Options(Directory.GetCurrentDirectory(), privateMetricsEnabled: false));

        telemetry.Record(YukiOperationStage.ModelRequest, YukiOperationOutcome.Succeeded, 99);

        var health = telemetry.GetHealth();
        Assert.False(health.Enabled);
        Assert.Equal(0, health.SampleCount);
        Assert.Empty(health.Aggregates);
    }

    [Fact]
    public void Enabled_telemetry_has_an_exact_128_sample_cap_and_bounded_durations()
    {
        var telemetry = new YukiOperationTelemetry(Options(Directory.GetCurrentDirectory(), privateMetricsEnabled: true));

        for (var index = 0; index < 130; index++)
        {
            telemetry.Record(YukiOperationStage.ModelRequest, YukiOperationOutcome.Succeeded, long.MaxValue);
        }

        var health = telemetry.GetHealth();
        var aggregate = Assert.Single(health.Aggregates);
        Assert.True(health.Enabled);
        Assert.Equal(128, health.SampleCount);
        Assert.Equal(128, aggregate.Count);
        Assert.Equal(3_600_000, aggregate.AverageDurationMilliseconds);
        Assert.Equal(3_600_000, aggregate.MaximumDurationMilliseconds);
    }

    [Fact]
    public async Task Model_telemetry_uses_fixed_success_cancelled_and_rejected_outcomes_without_sensitive_content()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root, queueLimit: 1, privateMetricsEnabled: true);
            var telemetry = new YukiOperationTelemetry(options);
            var firstRequestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            using var http = new HttpClient(new StubHandler(async _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstRequestStarted.SetResult();
                    await releaseFirstRequest.Task;
                }

                return Response("MODEL_RESPONSE_PRIVATE_VALUE");
            })) { BaseAddress = new Uri(options.LlamaBaseUrl) };
            var client = new LlamaServerClient(
                http,
                options,
                new GlobalBehaviorRulesStore(options),
                new InProcessModelAdmission(options),
                new PrivateModelMetrics(options),
                telemetry);

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CompleteAsync(
                "PROMPT_SECRET_77", "INPUT_SECRET_88 /private/source/tool/server/id", 64, cancellation.Token));

            var first = client.CompleteAsync("PROMPT_SECRET_77", "INPUT_SECRET_88 /private/source/tool/server/id", 64, CancellationToken.None);
            await firstRequestStarted.Task;
            var second = client.CompleteAsync("PROMPT_SECRET_77", "INPUT_SECRET_88 /private/source/tool/server/id", 64, CancellationToken.None);
            Assert.True(SpinWait.SpinUntil(() => client.QueueStatus.Waiting == 1, TimeSpan.FromSeconds(1)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.CompleteAsync(
                "PROMPT_SECRET_77", "INPUT_SECRET_88 /private/source/tool/server/id", 64, CancellationToken.None));
            releaseFirstRequest.SetResult();
            await Task.WhenAll(first, second);

            var health = client.OperationTelemetry;
            Assert.True(health.Enabled);
            Assert.Equal(4, health.SampleCount);
            Assert.Contains(health.Aggregates, item => item.Stage == YukiOperationStage.ModelRequest && item.Outcome == YukiOperationOutcome.Succeeded && item.Count == 2);
            Assert.Contains(health.Aggregates, item => item.Stage == YukiOperationStage.ModelRequest && item.Outcome == YukiOperationOutcome.Cancelled && item.Count == 1);
            Assert.Contains(health.Aggregates, item => item.Stage == YukiOperationStage.ModelRequest && item.Outcome == YukiOperationOutcome.Rejected && item.Count == 1);

            var serialized = JsonSerializer.Serialize(health);
            Assert.Contains("aggregates", serialized, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("samples", serialized, StringComparison.OrdinalIgnoreCase);
            foreach (var sensitive in new[] { "PROMPT_SECRET_77", "INPUT_SECRET_88", "MODEL_RESPONSE_PRIVATE_VALUE", "/private", "source", "tool", "server", "id", "exception" })
            {
                Assert.DoesNotContain(sensitive, serialized, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Orchestration_adds_one_content_free_record_without_changing_phase_order()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root, privateMetricsEnabled: true);
            var telemetry = new YukiOperationTelemetry(options);
            using var http = new HttpClient(new StubHandler(_ => Task.FromResult(Response("orchestration response"))))
            {
                BaseAddress = new Uri(options.LlamaBaseUrl)
            };
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            var llama = new LlamaServerClient(http, options, rules, new InProcessModelAdmission(options), new PrivateModelMetrics(options), telemetry);
            var reader = new LocalFileReader(options, policy);
            var externalMcp = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var service = new TaskOrchestrationService(
                llama,
                new WorkspaceScout(options, reader, policy),
                policy,
                new InteractionHistoryStore(options),
                new LocalYukiConfigurationReader(options, policy, externalMcp, rules),
                operationTelemetry: telemetry);

            var result = await service.RunAsync("Составь короткое письмо клиенту", CancellationToken.None);

            Assert.Equal(["Scope", "Worker (simple)"], result.Subchats.Select(phase => phase.Role));
            var health = llama.OperationTelemetry;
            Assert.Equal(2, health.SampleCount);
            Assert.Contains(health.Aggregates, item => item.Stage == YukiOperationStage.ModelRequest && item.Outcome == YukiOperationOutcome.Succeeded && item.Count == 1);
            Assert.Contains(health.Aggregates, item => item.Stage == YukiOperationStage.TaskOrchestration && item.Outcome == YukiOperationOutcome.Succeeded && item.Count == 1);
            var serialized = JsonSerializer.Serialize(health);
            Assert.DoesNotContain("orchestration response", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain(root, serialized, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static YukiOptions Options(string root, int queueLimit = 16, bool privateMetricsEnabled = false)
    {
        return new YukiOptions("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, queueLimit, PrivateMetricsEnabled: privateMetricsEnabled);
    }

    private static string CreateTemporaryDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-telemetry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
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

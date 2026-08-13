using System.Net.Http.Json;
using System.Text.Json;
using SmallYuki.Mcp;
using Xunit.Sdk;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Opt-in observation only: this never pretends that a scripted fixture is a live-model result. It sends one
/// caller-owned bounded review request to an explicit loopback OpenAI-compatible endpoint, without repository,
/// file, or outbound MCP access.
/// </summary>
[Trait("LiveModel", "true")]
public sealed class MinimalEvidenceReviewLiveSmokeTests
{
    [SkippableFact]
    public async Task Explicit_loopback_live_model_reports_its_observed_minimal_evidence_verdict()
    {
        Skip.IfNot(string.Equals(Environment.GetEnvironmentVariable("SMALL_YUKI_EVIDENCE_GRAPH_LIVE_SMOKE"), "true", StringComparison.OrdinalIgnoreCase),
            "Set SMALL_YUKI_EVIDENCE_GRAPH_LIVE_SMOKE=true to run this local observational smoke test.");

        var endpoint = Environment.GetEnvironmentVariable("SMALL_YUKI_LLAMA_BASE_URL");
        var model = Environment.GetEnvironmentVariable("SMALL_YUKI_MODEL");
        Uri? baseUri = null;
        var validEndpoint = !string.IsNullOrWhiteSpace(endpoint) && Uri.TryCreate(endpoint, UriKind.Absolute, out baseUri) && IsLoopback(baseUri);
        Skip.If(string.IsNullOrWhiteSpace(model) || !validEndpoint,
            "Live smoke requires explicit loopback SMALL_YUKI_LLAMA_BASE_URL and SMALL_YUKI_MODEL.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var http = new HttpClient { BaseAddress = EnsureTrailingSlash(baseUri!), Timeout = Timeout.InfiniteTimeSpan };
        using (var health = await http.GetAsync("models", timeout.Token))
        {
            Skip.IfNot(health.IsSuccessStatusCode, "Configured local loopback model is not healthy.");
        }
        var executor = new SchemaMicroSkillExecutor(new LoopbackCompleter(http, model!));
        var task = new DelegationTaskCard(
            "minimal_evidence_review", "Inspect bounded channel scheduling", "Caller-owned code only", "strict evidence verdict", "qa",
            new ReviewDiffOptions(EvidenceGraph: new EvidenceGraphOptions(["concurrency"])));
        var snippets = new[]
        {
            new DelegationSnippet("Entry.cs", 1, 2, "await ProduceAsync();\nawait ProcessAsync();", "entrypoint"),
            new DelegationSnippet("Producer.cs", 1, 2, "for (var i = 0; i < 21; i++) await channel.Writer.WriteAsync(i);", "producer"),
            new DelegationSnippet("Consumer.cs", 1, 1, "await ProcessAsync(channel.Reader);", "consumer"),
            new DelegationSnippet("Channel.cs", 1, 1, "Channel.CreateBounded<int>(20);", "resource")
        };

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), timeout.Token);

        Assert.True(result.IsCompleted, $"Observed live response was rejected: {result.EscalationCode} {result.EscalationReason}");
        var verdict = result.Output!.Value.GetProperty("verdict").GetString();
        Assert.Contains(verdict, new[] { "findings", "no_findings", "inconclusive" });
    }

    private static bool IsLoopback(Uri uri) => uri.Scheme is "http" or "https" &&
        (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal) ||
         string.Equals(uri.Host, "::1", StringComparison.Ordinal));

    private static Uri EnsureTrailingSlash(Uri uri) => uri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) ? uri : new Uri(uri.AbsoluteUri + "/", UriKind.Absolute);

    private sealed class LoopbackCompleter(HttpClient http, string model) : ILocalModelCompleter
    {
        public async Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            using var response = await http.PostAsJsonAsync("chat/completions", LlamaCompletionRequest.Create(model, systemInstruction, userData, maxTokens), cancellationToken);
            response.EnsureSuccessStatusCode();
            return await LlamaCompletionResponse.ReadAsync(response, cancellationToken);
        }
    }
}

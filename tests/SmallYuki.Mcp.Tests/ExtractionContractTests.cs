using System.Net;
using System.Text;
using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Regression coverage for the public extract_items boundary and its one-repair safety rule.</summary>
public sealed class ExtractionContractTests
{
    public static TheoryData<string> SupportedKinds => new()
    {
        "tasks", "events", "contacts", "facts"
    };

    public static TheoryData<string> SchemaInvalidResponses => new()
    {
        { "{}" },
        { "[{\"value\":\"v\",\"evidence\":\"e\",\"confidence\":\"high\",\"extra\":true}]" },
        { "[{\"value\":\"v\",\"confidence\":\"high\"}]" },
        { "[{\"value\":7,\"evidence\":\"e\",\"confidence\":\"high\"}]" },
        { "[{\"value\":\" \",\"evidence\":\"e\",\"confidence\":\"high\"}]" },
        { $"[{{\"value\":\"{new string('v', 601)}\",\"evidence\":\"e\",\"confidence\":\"high\"}}]" },
        { $"[{{\"value\":\"v\",\"evidence\":\"{new string('e', 1201)}\",\"confidence\":\"high\"}}]" },
        { "[{\"value\":\"v\",\"evidence\":\"e\",\"confidence\":\"certain\"}]" },
        { TooManyItems() }
    };

    [Theory]
    [MemberData(nameof(SupportedKinds))]
    public async Task Every_supported_kind_accepts_the_common_closed_schema(string kind)
    {
        await using var harness = Harness.Create(_ => JsonResponse(ValidResponse()));

        var result = await harness.Service.ExtractAsync("The source mentions one supported item.", kind, CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Null(result.Diagnostic);
        Assert.Equal(ValidResponse(), result.Items.GetRawText());
        Assert.Equal(1, harness.ModelCalls);
        var entry = Assert.Single(await harness.History.ReadRecentAsync(5, CancellationToken.None));
        Assert.Equal($"extract:{kind}", entry.Operation);
        Assert.Equal(ValidResponse(), entry.Output);
    }

    [Theory]
    [MemberData(nameof(SchemaInvalidResponses))]
    public async Task Schema_violations_are_repaired_once_then_persist_only_the_valid_result(string invalidResponse)
    {
        await using var harness = Harness.Create(call => JsonResponse(call == 1 ? invalidResponse : ValidResponse()));

        var result = await harness.Service.ExtractAsync("The source mentions one supported item.", "tasks", CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Null(result.Diagnostic);
        Assert.Equal(2, harness.ModelCalls);
        Assert.Contains("The previous tasks extraction response was rejected", harness.SystemInstructions[1], StringComparison.Ordinal);
        var entry = Assert.Single(await harness.History.ReadRecentAsync(5, CancellationToken.None));
        Assert.Equal(ValidResponse(), entry.Output);
    }

    [Fact]
    public async Task Malformed_json_is_repaired_exactly_once()
    {
        await using var harness = Harness.Create(call => JsonResponse(call == 1 ? "[{not-json" : ValidResponse()));

        var result = await harness.Service.ExtractAsync("The source mentions one supported item.", "facts", CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(2, harness.ModelCalls);
        Assert.Single(await harness.History.ReadRecentAsync(5, CancellationToken.None));
    }

    [Fact]
    public async Task Truncated_response_is_repaired_exactly_once()
    {
        await using var harness = Harness.Create(call => call == 1
            ? JsonResponse("[{\"value\":\"partial", "length")
            : JsonResponse(ValidResponse()));

        var result = await harness.Service.ExtractAsync("The source mentions one supported item.", "events", CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(2, harness.ModelCalls);
        Assert.Single(await harness.History.ReadRecentAsync(5, CancellationToken.None));
    }

    [Fact]
    public async Task A_second_invalid_response_returns_safe_diagnostic_and_creates_no_history()
    {
        await using var harness = Harness.Create(_ => JsonResponse("{}"));

        var result = await harness.Service.ExtractAsync("The source mentions one supported item.", "contacts", CancellationToken.None);

        Assert.False(result.IsCompleted);
        Assert.Equal(JsonValueKind.Array, result.Items.ValueKind);
        Assert.Equal(0, result.Items.GetArrayLength());
        var diagnostic = Assert.IsType<ExtractionDiagnostic>(result.Diagnostic);
        Assert.Equal("schema-invalid", diagnostic.Code);
        Assert.Equal("repair", diagnostic.Stage);
        Assert.True(diagnostic.RepairAttempted);
        Assert.Matches("^[0-9a-f]{32}$", diagnostic.DiagnosticId);
        Assert.Equal(2, harness.ModelCalls);
        Assert.Empty(await harness.History.ReadRecentAsync(5, CancellationToken.None));
    }

    [Fact]
    public async Task Cancellation_before_model_admission_never_repairs_or_writes_history()
    {
        await using var harness = Harness.Create(_ => JsonResponse(ValidResponse()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            harness.Service.ExtractAsync("The source mentions one supported item.", "tasks", cancellation.Token));

        Assert.Equal(0, harness.ModelCalls);
        Assert.Empty(await harness.History.ReadRecentAsync(5, CancellationToken.None));
    }

    [Fact]
    public async Task Model_timeout_propagates_without_repair_or_history()
    {
        await using var harness = Harness.Create(_ => Task.FromException<HttpResponseMessage>(new TaskCanceledException("simulated timeout")));

        await Assert.ThrowsAsync<TaskCanceledException>(() =>
            harness.Service.ExtractAsync("The source mentions one supported item.", "tasks", CancellationToken.None));

        Assert.Equal(1, harness.ModelCalls);
        Assert.Empty(await harness.History.ReadRecentAsync(5, CancellationToken.None));
    }

    [Fact]
    public async Task Queue_full_rejection_never_starts_a_repair()
    {
        var firstRequestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var harness = Harness.Create(async call =>
        {
            if (call == 1)
            {
                firstRequestStarted.SetResult();
                await releaseFirstRequest.Task;
            }

            return JsonResponse(ValidResponse());
        }, queueLimit: 1);

        var first = harness.Service.ExtractAsync("First item.", "tasks", CancellationToken.None);
        await firstRequestStarted.Task;
        var second = harness.Service.ExtractAsync("Second item.", "tasks", CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => harness.Llama.QueueStatus.Waiting == 1, TimeSpan.FromSeconds(1)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Service.ExtractAsync("Third item.", "tasks", CancellationToken.None));

        Assert.Equal(1, harness.ModelCalls);
        releaseFirstRequest.SetResult();
        await Task.WhenAll(first, second);
        Assert.Equal(2, harness.ModelCalls);
    }

    [Fact]
    public async Task Policy_denial_never_calls_the_model_or_repairs()
    {
        await using var harness = Harness.Create(_ => JsonResponse(ValidResponse()));
        await harness.Policy.SaveAsync(LocalPolicy.Default with { ExtractEnabled = false }, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Service.ExtractAsync("The source mentions one supported item.", "tasks", CancellationToken.None));

        Assert.Equal(0, harness.ModelCalls);
        Assert.Empty(await harness.History.ReadRecentAsync(5, CancellationToken.None));
    }

    private static string ValidResponse() => "[{\"value\":\"Follow up with the client\",\"evidence\":\"The source explicitly requests a client follow-up.\",\"confidence\":\"high\"}]";

    private static string TooManyItems() => JsonSerializer.Serialize(Enumerable.Range(1, 33)
        .Select(number => new { value = $"value-{number}", evidence = $"evidence-{number}", confidence = "low" }));

    private static HttpResponseMessage JsonResponse(string content, string? finishReason = null)
    {
        var payload = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content }, finish_reason = finishReason ?? "stop" } },
            usage = new { }
        });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly string _root;
        private readonly HttpClient _http;
        private readonly LanceMemoryStore _memory;

        private Harness(string root, HttpClient http, LanceMemoryStore memory, LocalPolicyStore policy, InteractionHistoryStore history, LlamaServerClient llama, YukiToolService service, List<string> systemInstructions, Func<int> modelCalls)
        {
            _root = root;
            _http = http;
            _memory = memory;
            Policy = policy;
            History = history;
            Llama = llama;
            Service = service;
            SystemInstructions = systemInstructions;
            _modelCalls = modelCalls;
        }

        private readonly Func<int> _modelCalls;

        public LocalPolicyStore Policy { get; }
        public InteractionHistoryStore History { get; }
        public LlamaServerClient Llama { get; }
        public YukiToolService Service { get; }
        public List<string> SystemInstructions { get; }
        public int ModelCalls => _modelCalls();

        public static Harness Create(Func<int, HttpResponseMessage> respond, int queueLimit = 16) =>
            Create(call => Task.FromResult(respond(call)), queueLimit);

        public static Harness Create(Func<int, Task<HttpResponseMessage>> respond, int queueLimit = 16)
        {
            var root = Path.Combine(Path.GetTempPath(), $"small-yuki-extraction-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, queueLimit);
            var calls = 0;
            var instructions = new List<string>();
            var http = new HttpClient(new StubHandler(async request =>
            {
                var call = Interlocked.Increment(ref calls);
                var payload = await request.Content!.ReadAsStringAsync();
                using var document = JsonDocument.Parse(payload);
                instructions.Add(document.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!);
                return await respond(call);
            })) { BaseAddress = new Uri(options.LlamaBaseUrl) };
            var policy = new LocalPolicyStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            var llama = new LlamaServerClient(http, options, rules);
            var history = new InteractionHistoryStore(options);
            var reader = new LocalFileReader(options, policy);
            var writer = new WorkspaceFileWriter(options, policy);
            var memory = new LanceMemoryStore(options);
            var service = new YukiToolService(
                llama,
                memory,
                policy,
                reader,
                writer,
                new LocalModelTaskQueue(options),
                history,
                null!,
                null!,
                null!);
            return new Harness(root, http, memory, policy, history, llama, service, instructions, () => Volatile.Read(ref calls));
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

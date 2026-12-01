using System.Net;
using System.Text;
using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class GlobalBehaviorRulesTests
{
    [Fact]
    public async Task Store_normalizes_rules_persists_them_and_refreshes_compact_context_after_save()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var store = new GlobalBehaviorRulesStore(options);
            var initial = await store.GetAsync(CancellationToken.None);

            var saved = await store.SaveAsync(initial.Revision, ["  Отвечай   кратко ", "отвечай кратко", "Отмечай допущения"], CancellationToken.None);
            var context = await store.GetModelContextAsync(CancellationToken.None);
            var reloaded = await new GlobalBehaviorRulesStore(options).GetAsync(CancellationToken.None);

            Assert.Equal(["Отвечай кратко", "Отмечай допущения"], saved.Rules);
            Assert.Equal(saved.Revision, reloaded.Revision);
            Assert.Contains("Отвечай кратко", context, StringComparison.Ordinal);
            Assert.Contains("image generation", context, StringComparison.Ordinal);
            Assert.Contains("cannot be verified", context, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Store_rejects_stale_revision_and_unbounded_rules()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var store = new GlobalBehaviorRulesStore(options);
            var initial = await store.GetAsync(CancellationToken.None);
            await store.SaveAsync(initial.Revision, ["Первое правило"], CancellationToken.None);

            await Assert.ThrowsAsync<BehaviorRulesRevisionConflictException>(() =>
                store.SaveAsync(initial.Revision, ["Устаревшая запись"], CancellationToken.None));
            var latest = await store.GetAsync(CancellationToken.None);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.SaveAsync(latest.Revision, [new string('x', 181)], CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Model_client_appends_global_preferences_and_honesty_fallback_to_every_system_prompt()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var options = Options(root);
            var store = new GlobalBehaviorRulesStore(options);
            var current = await store.GetAsync(CancellationToken.None);
            await store.SaveAsync(current.Revision, ["Отвечай списком"], CancellationToken.None);
            string? systemPrompt = null;
            using var http = new HttpClient(new StubHandler(async request =>
            {
                using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                systemPrompt = document.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
                return Response("ok");
            })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
            var client = new LlamaServerClient(http, options, store);

            await client.CompleteAsync("Base instruction", "data", 24, CancellationToken.None);

            Assert.Contains("Base instruction", systemPrompt, StringComparison.Ordinal);
            Assert.Contains("Отвечай списком", systemPrompt, StringComparison.Ordinal);
            Assert.Contains("image generation", systemPrompt, StringComparison.Ordinal);
            Assert.Contains("cannot be verified", systemPrompt, StringComparison.Ordinal);
            Assert.Contains("actual project files", systemPrompt, StringComparison.Ordinal);
            Assert.Contains("General explanations may use model knowledge", systemPrompt, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static YukiOptions Options(string root) =>
        new("http://127.0.0.1:8081/v1/", "test", Path.Combine(root, "data"), "test", 30, root, 16);

    private static string CreateTemporaryDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-rules-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static HttpResponseMessage Response(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($"{{\"choices\":[{{\"message\":{{\"content\":\"{content}\"}}}}],\"usage\":{{}}}}", Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request);
    }
}

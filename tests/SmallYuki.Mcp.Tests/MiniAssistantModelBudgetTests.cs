using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SmallYuki.Mcp.Tests;

/// <summary>Model replacement changes input and output budgets without granting tools or widening fast-profile ceilings.</summary>
public sealed class MiniAssistantModelBudgetTests
{
    [Theory]
    [InlineData(2_048, 104)]
    [InlineData(8_192, 872)]
    [InlineData(32_768, 2_000)]
    public void Context_window_controls_the_estimated_input_budget(int context, int expected)
    {
        var model = new YukiOptions("http://127.0.0.1:8081/v1/", "replacement-model", "/tmp/data", "fixture", 240, "/tmp", 16,
            ContextWindowTokens: context);
        Assert.Equal(expected, MiniAssistantModelBudget.Create(model).MaximumInputCharacters);
    }

    [Fact]
    public void Smaller_output_and_timeout_settings_are_respected()
    {
        var model = new YukiOptions("http://127.0.0.1:8081/v1/", "another-model", "/tmp/data", "fixture", 3, "/tmp", 16,
            FinalResponseTokens: 64);
        var options = MiniAssistantModelBudget.Create(model);
        Assert.Equal(64, options.MaximumOutputTokens);
        Assert.Equal(TimeSpan.FromSeconds(3), options.TotalTimeout);
    }
    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task Thinking_is_default_for_a_declared_capable_model(bool supported, bool? enabled, bool expected)
    {
        var root = Path.Combine(Path.GetTempPath(), "yuki-thinking-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var model = new YukiOptions("http://127.0.0.1:8081/v1/", "model", root, "fixture", 30, root, 16,
                SupportsThinking: supported, EnableThinking: enabled);
            var handler = new CaptureHandler();
            using var http = new HttpClient(handler) { BaseAddress = new Uri(model.LlamaBaseUrl) };
            var client = new LlamaServerClient(http, model, new GlobalBehaviorRulesStore(model));
            await client.CompleteAsync("instruction", "data", 192, CancellationToken.None);
            var request = handler.Request;
            Assert.Equal(expected, request.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
            Assert.Equal(expected, request.TryGetProperty("thinking_budget_tokens", out _));
            Assert.Equal(expected ? 288 : 192, request.GetProperty("max_tokens").GetInt32());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>Captures the actual production wire payload without opening a socket.</summary>
    private sealed class CaptureHandler : HttpMessageHandler
    {
        internal JsonElement Request { get; private set; }

        /// <summary>Copies one request payload and returns a synthetic completed model response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Request = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                choices = new[] { new { message = new { content = "answer" }, finish_reason = "stop" } },
                usage = new { }
            }) };
        }
    }
}

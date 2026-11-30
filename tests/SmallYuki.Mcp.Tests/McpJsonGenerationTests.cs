using System.Net;
using System.Text;
using System.Text.Json;

namespace SmallYuki.Mcp.Tests;

/// <summary>Wire contracts prove endpoint schema opt-in and absence of hidden unconstrained retries.</summary>
public sealed class McpJsonGenerationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mcp_schema_is_sent_only_when_endpoint_support_is_explicit(bool enabled)
    {
        var handler = new Handler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var root = Path.Combine(Path.GetTempPath(), "yuki-json-" + Guid.NewGuid().ToString("N"));
        var options = new YukiOptions(http.BaseAddress.ToString(), "fixture", root, "fixture", 3, Path.GetTempPath(), 4,
            McpJsonSchemaConstraintEnabled: enabled);
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));
        var schema = JsonSerializer.SerializeToElement(new { type = "object", additionalProperties = false });
        await McpJsonGeneration.RunAsync(client, "instruction", "untrusted data", 64, schema, CancellationToken.None);
        Assert.Equal(1, handler.Calls);
        using var payload = JsonDocument.Parse(handler.Payload!);
        Assert.Equal(enabled, payload.RootElement.TryGetProperty("response_format", out var format));
        if (enabled)
        {
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            Assert.True(JsonElement.DeepEquals(schema, format.GetProperty("json_schema").GetProperty("schema")));
        }
    }

    [Fact]
    public async Task Endpoint_rejection_does_not_fall_back_to_an_unconstrained_generation()
    {
        var handler = new Handler { Status = HttpStatusCode.BadRequest };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = new YukiOptions(http.BaseAddress.ToString(), "fixture", Path.GetTempPath(), "fixture", 3, Path.GetTempPath(), 4,
            McpJsonSchemaConstraintEnabled: true);
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));
        await Assert.ThrowsAsync<HttpRequestException>(() => McpJsonGeneration.RunAsync(client, "instruction", "data", 64,
            JsonSerializer.SerializeToElement(new { type = "object" }), CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>Captures a single serialized local request without opening a socket or writing model content to telemetry.</summary>
    private sealed class Handler : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        internal string? Payload { get; private set; }
        internal HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++; Payload = await request.Content!.ReadAsStringAsync(token);
            return new(Status) { Content = new StringContent("""{"choices":[{"message":{"content":"{}"},"finish_reason":"stop"}]}""", Encoding.UTF8, "application/json") };
        }
    }
}

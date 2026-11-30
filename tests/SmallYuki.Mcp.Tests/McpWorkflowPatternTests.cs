using System.Net;
using System.Text;
using System.Text.Json;

namespace SmallYuki.Mcp.Tests;

/// <summary>Checks binding changes on reconnect and llama.cpp prefill compatibility at the wire boundary.</summary>
public sealed class McpWorkflowPatternTests
{
    [Fact]
    public void Recipes_rebind_to_changed_schemas_and_missing_reads_never_become_permissions()
    {
        var names = new[] { "list_projects", "search_nodes", "describe_node" };
        var tools = names.Select(name => new ApprovedMcpTool("atlas", name, null, null)
            { InputSchema = JsonSerializer.SerializeToElement(new { type = "object" }) }).ToArray();
        var first = McpWorkflowPatterns.Bind("atlas-callers", tools);
        Assert.Equal(8, first.MaximumCalls);
        Assert.Equal(first.SchemaFingerprint, McpWorkflowPatterns.Bind("atlas-callers", tools.Reverse().ToArray()).SchemaFingerprint);
        tools[1] = tools[1] with { InputSchema = JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "query" } }) };
        Assert.NotEqual(first.SchemaFingerprint, McpWorkflowPatterns.Bind("atlas-callers", tools).SchemaFingerprint);
        Assert.Throws<InvalidOperationException>(() => McpWorkflowPatterns.Bind("atlas-callers", tools.Take(2).ToArray()));
        tools[2] = tools[2] with { InputSchema = null };
        Assert.Equal("mcp_schema_missing", Assert.Throws<InvalidOperationException>(() => McpWorkflowPatterns.Bind("atlas-callers", tools)).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Native_continuation_returns_only_the_suffix_with_old_and_new_runtime_echo_behavior(bool echo)
    {
        var prefix = new string('я', 80) + "PifMwr";
        const string suffix = "Formula.cs\nПолный ответ.";
        using var http = new HttpClient(new ReplyHandler((echo ? prefix : "") + suffix)) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = new YukiOptions(http.BaseAddress.ToString(), "fixture", Path.GetTempPath(), "fixture", 3, Path.GetTempPath(), 4);
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));
        var result = await client.ContinueAsync("instruction", "data", prefix, 100, default);
        Assert.Equal(suffix, result.Content);
        Assert.False(result.IsTruncated);
    }

    /// <summary>Returns one controlled runtime message without socket access.</summary>
    private sealed class ReplyHandler(string text) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = text }, finish_reason = "stop" } } }), Encoding.UTF8, "application/json") });
    }
}

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Contract coverage for the locally spawned, explicit outbound MCP boundary.
/// The child is a deterministic shell fixture; it never opens a network connection.
/// </summary>
public sealed class ApprovedMcpClientContractTests
{
    [Fact]
    public async Task Approved_call_returns_normalized_content_and_retains_legacy_result_json()
    {
        await using var harness = await McpFixtureHarness.CreateAsync("success");

        var result = await harness.CallAsync("read");

        Assert.False(result.IsError);
        Assert.False(result.IsTruncated);
        Assert.Equal("completed", result.Reason);
        Assert.Equal(JsonValueKind.Array, result.Content.ValueKind);
        Assert.Equal("fixture response", result.Content[0].GetProperty("text").GetString());
#pragma warning disable CS0618
        Assert.Contains("fixture response", result.ResultJson, StringComparison.Ordinal);
#pragma warning restore CS0618
    }

    [Fact]
    public async Task Tool_error_returns_normalized_content_and_stable_tool_failed_reason()
    {
        await using var harness = await McpFixtureHarness.CreateAsync("tool-error");

        var result = await harness.CallAsync("read");

        Assert.True(result.IsError);
        Assert.False(result.IsTruncated);
        Assert.Equal("tool_failed", result.Reason);
        Assert.Equal(JsonValueKind.Array, result.Content.ValueKind);
        Assert.Equal("fixture failure", result.Content[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Oversized_raw_result_is_bounded_and_has_no_usable_content()
    {
        await using var harness = await McpFixtureHarness.CreateAsync("oversized");

        var result = await harness.CallAsync("read");

        Assert.False(result.IsError);
        Assert.True(result.IsTruncated);
        Assert.Equal("truncated", result.Reason);
        Assert.Equal(JsonValueKind.Array, result.Content.ValueKind);
        Assert.Equal(0, result.Content.GetArrayLength());
#pragma warning disable CS0618
        using var legacy = JsonDocument.Parse(result.ResultJson);
#pragma warning restore CS0618
        Assert.True(legacy.RootElement.GetProperty("truncated").GetBoolean());
        Assert.False(string.IsNullOrEmpty(legacy.RootElement.GetProperty("preview").GetString()));
    }

    [Theory]
    [InlineData("missing-content")]
    [InlineData("non-array-content")]
    public async Task Invalid_remote_content_is_reported_as_invalid_result_with_empty_normalized_content(string mode)
    {
        await using var harness = await McpFixtureHarness.CreateAsync(mode);

        var result = await harness.CallAsync("read");

        Assert.False(result.IsError);
        Assert.False(result.IsTruncated);
        Assert.Equal("invalid_result", result.Reason);
        Assert.Equal(JsonValueKind.Array, result.Content.ValueKind);
        Assert.Equal(0, result.Content.GetArrayLength());
    }

    [Fact]
    public async Task Unicode_text_is_not_artificially_truncated_by_json_escaping()
    {
        await using var harness = await McpFixtureHarness.CreateAsync("unicode");
        var result = await harness.CallAsync("read");
        Assert.Equal("completed", result.Reason);
        Assert.False(result.IsTruncated);
        Assert.Equal(20_000, result.Content[0].GetProperty("text").GetString()!.Length);
        Assert.StartsWith("я", result.Content[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Disabled_policy_denies_before_configuration_or_child_process_access()
    {
        await using var harness = await McpFixtureHarness.CreateAsync("success", policyEnabled: false);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.CallAsync("read"));

        Assert.Contains("McpClient is disabled", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Non_allowlisted_tool_is_denied_even_when_the_mcp_policy_is_enabled()
    {
        await using var harness = await McpFixtureHarness.CreateAsync("success", allowedTools: ["read"]);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.CallAsync("write"));

        Assert.Contains("not approved", exception.Message, StringComparison.Ordinal);
    }

    private sealed class McpFixtureHarness : IAsyncDisposable
    {
        private const string FixtureScript = """
            #!/bin/sh
            mode="$1"
            while IFS= read -r message; do
              id=$(printf '%s' "$message" | sed -n 's/.*"id":[[:space:]]*\([^,}]*\).*/\1/p')
              case "$message" in
                *'"method":"initialize"'*)
                  printf '{"jsonrpc":"2.0","id":%s,"result":{"protocolVersion":"2025-03-26","capabilities":{"tools":{}},"serverInfo":{"name":"contract-fixture","version":"1.0"}}}\n' "$id"
                  ;;
                *'"method":"tools/list"'*)
                  printf '{"jsonrpc":"2.0","id":%s,"result":{"tools":[{"name":"read","description":"fixture","inputSchema":{"type":"object"}}]}}\n' "$id"
                  ;;
                *'"method":"tools/call"'*)
                  case "$mode" in
                    success)
                      printf '{"jsonrpc":"2.0","id":%s,"result":{"content":[{"type":"text","text":"fixture response"}]}}\n' "$id"
                      ;;
                    tool-error)
                      printf '{"jsonrpc":"2.0","id":%s,"result":{"content":[{"type":"text","text":"fixture failure"}],"isError":true}}\n' "$id"
                      ;;
                    oversized)
                      payload=$(head -c 100100 /dev/zero | tr '\000' x)
                      printf '{"jsonrpc":"2.0","id":%s,"result":{"content":[{"type":"text","text":"%s"}]}}\n' "$id" "$payload"
                      ;;
                    unicode)
                      payload=$(awk 'BEGIN { for (i=0;i<20000;i++) printf "я" }')
                      printf '{"jsonrpc":"2.0","id":%s,"result":{"content":[{"type":"text","text":"%s"}]}}\n' "$id" "$payload"
                      ;;
                    missing-content)
                      printf '{"jsonrpc":"2.0","id":%s,"result":{}}\n' "$id"
                      ;;
                    non-array-content)
                      printf '{"jsonrpc":"2.0","id":%s,"result":{"content":{"type":"text","text":"not an array"}}}\n' "$id"
                      ;;
                  esac
                  ;;
              esac
            done
            """;

        private readonly string _root;
        private readonly ApprovedMcpClientManager _manager;

        private McpFixtureHarness(string root, ApprovedMcpClientManager manager)
        {
            _root = root;
            _manager = manager;
        }

        public static async Task<McpFixtureHarness> CreateAsync(
            string mode,
            bool policyEnabled = true,
            IReadOnlyList<string>? allowedTools = null)
        {
            var root = Path.Combine(Path.GetTempPath(), $"small-yuki-mcp-contract-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var scriptPath = Path.Combine(root, "mcp-fixture.sh");
            await File.WriteAllTextAsync(scriptPath, FixtureScript);

            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, root, 16);
            var policy = new LocalPolicyStore(options);
            await policy.SaveAsync(LocalPolicy.Default with { McpClientEnabled = policyEnabled }, CancellationToken.None);

            var manager = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            await manager.SaveConfigurationAsync(new McpClientConfiguration([
                new ApprovedMcpServer("fixture", "/bin/sh", [scriptPath, mode], root, allowedTools ?? ["read"])
            ]), CancellationToken.None);

            return new McpFixtureHarness(root, manager);
        }

        public Task<ApprovedMcpToolResult> CallAsync(string toolName)
        {
            using var arguments = JsonDocument.Parse("{}");
            return _manager.CallApprovedToolAsync(
                new ApprovedMcpToolCall("fixture", toolName, arguments.RootElement.Clone()),
                CancellationToken.None);
        }

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }

            return ValueTask.CompletedTask;
        }
    }
}

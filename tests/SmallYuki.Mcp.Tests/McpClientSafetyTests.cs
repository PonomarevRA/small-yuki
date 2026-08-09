using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class McpClientSafetyTests
{
    [Fact]
    public async Task Configuration_save_is_validated_before_it_atomically_replaces_the_previous_allowlist()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-mcp-configuration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, root, 16);
            var manager = new ApprovedMcpClientManager(options, new LocalPolicyStore(options), NullLogger<ApprovedMcpClientManager>.Instance);
            var valid = new McpClientConfiguration([
                new ApprovedMcpServer("trusted-bcs", "/bin/echo", ["mcp"], root, ["search_documents"])
            ]);

            await manager.SaveConfigurationAsync(valid, CancellationToken.None);
            var persistedBeforeInvalidSave = await File.ReadAllTextAsync(Path.Combine(root, "mcp-servers.json"));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SaveConfigurationAsync(
                new McpClientConfiguration([
                    new ApprovedMcpServer("trusted-bcs", "/bin/echo", [], root, ["*"])
                ]),
                CancellationToken.None));

            var loaded = await manager.GetConfigurationAsync(CancellationToken.None);

            Assert.Contains("exact tool allowlist", exception.Message, StringComparison.Ordinal);
            Assert.Equal(persistedBeforeInvalidSave, await File.ReadAllTextAsync(Path.Combine(root, "mcp-servers.json")));
            Assert.Equal("trusted-bcs", Assert.Single(loaded.Servers!).Id);
            Assert.Equal("search_documents", Assert.Single(loaded.Servers!).SafeAllowedTools.Single());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Configuration_read_and_save_do_not_require_enabling_or_starting_an_mcp_server()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-mcp-configuration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, root, 16);
            var manager = new ApprovedMcpClientManager(options, new LocalPolicyStore(options), NullLogger<ApprovedMcpClientManager>.Instance);

            await manager.SaveConfigurationAsync(new McpClientConfiguration([
                new ApprovedMcpServer("local-tool", "/bin/echo", ["must-not-run"], root, ["summarize"])
            ]), CancellationToken.None);

            var loaded = await manager.GetConfigurationAsync(CancellationToken.None);

            Assert.Equal("local-tool", Assert.Single(loaded.Servers!).Id);
            var status = await manager.GetStatusAsync(CancellationToken.None);
            Assert.False(status.Enabled);
            Assert.Equal("local-tool", Assert.Single(status.ConfiguredServerIds));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Outbound_mcp_is_disabled_by_default_before_any_configuration_is_read()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-mcp-client-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, root, 16);
            var policy = new LocalPolicyStore(options);
            var manager = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            using var arguments = JsonDocument.Parse("{}");

            var status = await manager.GetStatusAsync(CancellationToken.None);
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                manager.CallApprovedToolAsync(new ApprovedMcpToolCall("not-configured", "read", arguments.RootElement.Clone()), CancellationToken.None));

            Assert.False(status.Enabled);
            Assert.Empty(status.ConfiguredServerIds);
            Assert.Contains("McpClient", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Legacy_bcs_gateway_is_upgraded_to_a_non_inherited_runtime_profile()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-bcs-profile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, root, 16);
            var manager = new ApprovedMcpClientManager(options, new LocalPolicyStore(options), NullLogger<ApprovedMcpClientManager>.Instance);

            await manager.SaveConfigurationAsync(new McpClientConfiguration([
                new ApprovedMcpServer("bcs-mcp-gateway", "/bin/echo", ["gateway"], null, ["confluence.search_saved_chunks"])
            ]), CancellationToken.None);

            var server = Assert.Single((await manager.GetConfigurationAsync(CancellationToken.None)).Servers!);

            Assert.Equal("bcs-runtime", server.RuntimeProfile);
            Assert.Empty(server.SafeEnvironment);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Server_configuration_rejects_environment_keys_outside_the_small_runtime_allowlist()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-mcp-environment-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, root, 16);
            var manager = new ApprovedMcpClientManager(options, new LocalPolicyStore(options), NullLogger<ApprovedMcpClientManager>.Instance);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SaveConfigurationAsync(new McpClientConfiguration([
                new ApprovedMcpServer("trusted", "/bin/echo", [], null, ["read"], new Dictionary<string, string> { ["TOKEN"] = "must-not-pass" })
            ]), CancellationToken.None));

            Assert.Contains("environment", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

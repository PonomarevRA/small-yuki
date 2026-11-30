using System.Diagnostics;
using System.Text.Json;
using Xunit.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using static SmallYuki.Mcp.Tests.MiniAssistantFixtures;

namespace SmallYuki.Mcp.Tests;

/// <summary>Real local stdio fixture only: proves pinned-manager dispatch counts without a real service or model.</summary>
public sealed class MiniAssistantPinnedReadTests(ITestOutputHelper output)
{
    [SkippableFact]
    public async Task Wrong_pin_or_retargeted_configuration_never_starts_fixture_or_calls_a_tool()
    {
        Skip.If(OperatingSystem.IsWindows(), "POSIX stdio fixture");
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")),
            "Fixture refuses an inherited operator configuration path.");
        await using var fixture = await PinnedFixture.CreateAsync();
        var request = new ApprovedMcpToolCall("fixture", "read", JsonSerializer.SerializeToElement(new { }));
        var fingerprint = MiniAssistantTargetFingerprint.Compute(fixture.Server);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Manager.CallApprovedToolPinnedAsync(request, new string('0', 64), CancellationToken.None));
        Assert.False(File.Exists(fixture.StartedPath));
        Assert.False(File.Exists(fixture.CalledPath));

        await fixture.Manager.SaveConfigurationAsync(new([fixture.Server with { Arguments = [fixture.ScriptPath, "changed"] }]), CancellationToken.None);
        var adapter = new MiniAssistantApprovedReadExecutor(fixture.Manager.CallApprovedToolPinnedAsync, fingerprint);
        var model = new Model();
        var result = await new MiniAssistantExecutor(model, ReadCapabilities, adapter).ExecuteAsync(ReadRequest(), CancellationToken.None);
        Assert.Null(result.Provenance.ActualCall);
        Assert.Equal(0, result.Provenance.ConfirmedToolCalls);
        Assert.Equal(0, model.Calls);
        Assert.False(File.Exists(fixture.StartedPath));
        Assert.False(File.Exists(fixture.CalledPath));
    }

    [SkippableFact]
    public async Task Matching_pin_uses_one_fixture_call_and_one_fake_synthesis()
    {
        Skip.If(OperatingSystem.IsWindows(), "POSIX stdio fixture");
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")),
            "Fixture refuses an inherited operator configuration path.");
        await using var fixture = await PinnedFixture.CreateAsync();
        var adapter = new MiniAssistantApprovedReadExecutor(fixture.Manager.CallApprovedToolPinnedAsync,
            MiniAssistantTargetFingerprint.Compute(fixture.Server));
        var model = new Model();
        var result = await new MiniAssistantExecutor(model, ReadCapabilities, adapter).ExecuteAsync(ReadRequest(), CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.True(result.Provenance.ActualCall);
        Assert.Equal(1, result.Provenance.ConfirmedToolCalls);
        Assert.Single(await File.ReadAllLinesAsync(fixture.StartedPath));
        Assert.Single(await File.ReadAllLinesAsync(fixture.CalledPath));
        Assert.Equal(1, model.Calls);
    }

    [SkippableFact]
    public async Task Workflow_discovery_starts_only_its_pinned_target_and_revocation_prevents_dispatch()
    {
        Skip.If(OperatingSystem.IsWindows(), "POSIX stdio fixture");
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")), "Inherited operator config");
        await using var fixture = await PinnedFixture.CreateAsync();
        await fixture.Manager.SaveConfigurationAsync(new([fixture.Server, fixture.Server with { Id = "unrelated" }]), CancellationToken.None);
        var grantPath = fixture.ScriptPath + ".grants.json";
        await WriteGrantsAsync(grantPath, fixture.Server);
        await using var session = new McpWorkflowReadSession(fixture.Manager, new MiniAssistantReadGrantStore(grantPath), "fixture");
        var tools = await session.ListAsync(CancellationToken.None);
        Assert.Equal("read", Assert.Single(tools).Name);
        Assert.NotNull(tools[0].InputSchema);
        Assert.Single(await File.ReadAllLinesAsync(fixture.StartedPath));
        Assert.False(File.Exists(fixture.CalledPath));
        await File.WriteAllTextAsync(grantPath, JsonSerializer.Serialize(new { schemaVersion = MiniAssistantReadGrantStore.SchemaVersion, grants = Array.Empty<object>() }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.CallAsync("read", JsonSerializer.SerializeToElement(new { }), CancellationToken.None));
        Assert.Single(await File.ReadAllLinesAsync(fixture.StartedPath));
        Assert.False(File.Exists(fixture.CalledPath));
    }

    [SkippableFact]
    public async Task Workflow_cannot_switch_target_after_discovery_even_with_a_new_valid_grant()
    {
        Skip.If(OperatingSystem.IsWindows(), "POSIX stdio fixture");
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")), "Inherited operator config");
        await using var fixture = await PinnedFixture.CreateAsync();
        var grantPath = fixture.ScriptPath + ".grants.json";
        await WriteGrantsAsync(grantPath, fixture.Server);
        await using var session = new McpWorkflowReadSession(fixture.Manager, new MiniAssistantReadGrantStore(grantPath), "fixture");
        await session.ListAsync(CancellationToken.None);
        var changed = fixture.Server with { Arguments = [fixture.ScriptPath, "changed"] };
        await fixture.Manager.SaveConfigurationAsync(new([changed]), CancellationToken.None);
        await WriteGrantsAsync(grantPath, changed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.CallAsync("read", JsonSerializer.SerializeToElement(new { }), CancellationToken.None));
        Assert.Single(await File.ReadAllLinesAsync(fixture.StartedPath));
        Assert.False(File.Exists(fixture.CalledPath));
    }

    [SkippableFact]
    public async Task Workflow_reuses_one_child_and_catalog_then_disposes_it()
    {
        Skip.If(OperatingSystem.IsWindows(), "POSIX stdio fixture");
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")), "Inherited operator config");
        await using var fixture = await PinnedFixture.CreateAsync();
        var grantPath = fixture.ScriptPath + ".grants.json";
        await WriteGrantsAsync(grantPath, fixture.Server);
        var args = JsonSerializer.SerializeToElement(new { });
        await using var session = new McpWorkflowReadSession(fixture.Manager, new MiniAssistantReadGrantStore(grantPath), "fixture");
        Assert.Single(await session.ListAsync(CancellationToken.None));
        Assert.Single(await session.ListAsync(CancellationToken.None));
        Assert.Equal("completed", (await session.CallAsync("read", args, CancellationToken.None)).Reason);
        Assert.Equal("completed", (await session.CallAsync("read", args, CancellationToken.None)).Reason);
        Assert.Single(await File.ReadAllLinesAsync(fixture.StartedPath));
        Assert.Single(await File.ReadAllLinesAsync(fixture.ListedPath));
        Assert.Equal(2, (await File.ReadAllLinesAsync(fixture.CalledPath)).Length);
        var pid = int.Parse(await File.ReadAllTextAsync(fixture.StartedPath));

        var changed = fixture.Server with { Arguments = [fixture.ScriptPath, "changed"] };
        await fixture.Manager.SaveConfigurationAsync(new([changed]), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.CallAsync("read", args, CancellationToken.None));
        Assert.Equal(2, (await File.ReadAllLinesAsync(fixture.CalledPath)).Length);

        await session.DisposeAsync();
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(pid));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ListAsync(CancellationToken.None));
    }

    [SkippableFact]
    public async Task Workflow_stops_using_a_catalog_after_the_server_announces_change()
    {
        Skip.If(OperatingSystem.IsWindows(), "POSIX stdio fixture");
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")), "Inherited operator config");
        await using var fixture = await PinnedFixture.CreateAsync();
        var grantPath = fixture.ScriptPath + ".grants.json";
        await WriteGrantsAsync(grantPath, fixture.Server);
        await using var session = new McpWorkflowReadSession(fixture.Manager, new MiniAssistantReadGrantStore(grantPath), "fixture");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await session.ListAsync(deadline.Token);
        await session.CallAsync("read", JsonSerializer.SerializeToElement(new { notify = true }), deadline.Token);
        while (true)
        {
            try
            {
                await session.ListAsync(deadline.Token);
            }
            catch (InvalidOperationException error)
            {
                Assert.Equal("mcp_catalog_changed_during_workflow", error.Message);
                break;
            }
            await Task.Delay(10, deadline.Token);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.CallAsync("read", JsonSerializer.SerializeToElement(new { }), deadline.Token));
        Assert.Single(await File.ReadAllLinesAsync(fixture.ListedPath));
        Assert.Single(await File.ReadAllLinesAsync(fixture.CalledPath));
    }

    [SkippableFact]
    public async Task Compare_cold_calls_and_one_workflow_connection_on_neutral_stdio_fixture()
    {
        Skip.If(Environment.GetEnvironmentVariable("SMALL_YUKI_RUN_STDIO_BENCH") != "1",
            "Explicitly opt in to the slower stdio timing experiment.");
        Skip.If(OperatingSystem.IsWindows(), "POSIX stdio fixture");
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")), "Inherited operator config");
        for (var sample = 0; sample < 10; sample++)
        {
            var arms = sample % 2 == 0 ? new[] { false, true } : new[] { true, false };
            foreach (var scoped in arms)
            {
                await using var fixture = await PinnedFixture.CreateAsync();
                var grantPath = fixture.ScriptPath + ".grants.json";
                await WriteGrantsAsync(grantPath, fixture.Server);
                var args = JsonSerializer.SerializeToElement(new { });
                var timer = Stopwatch.StartNew();
                if (scoped)
                {
                    await using var session = new McpWorkflowReadSession(fixture.Manager, new MiniAssistantReadGrantStore(grantPath), "fixture");
                    Assert.Single(await session.ListAsync(CancellationToken.None));
                    Assert.Equal("completed", (await session.CallAsync("read", args, CancellationToken.None)).Reason);
                    Assert.Equal("completed", (await session.CallAsync("read", args, CancellationToken.None)).Reason);
                }
                else
                {
                    var pin = MiniAssistantTargetFingerprint.Compute(fixture.Server);
                    Assert.Single(await fixture.Manager.ListPinnedToolsAsync("fixture", pin, CancellationToken.None));
                    var request = new ApprovedMcpToolCall("fixture", "read", args);
                    Assert.Equal("completed", (await fixture.Manager.CallApprovedToolPinnedAsync(request, pin, CancellationToken.None)).Reason);
                    Assert.Equal("completed", (await fixture.Manager.CallApprovedToolPinnedAsync(request, pin, CancellationToken.None)).Reason);
                }
                timer.Stop();
                var count = scoped ? 1 : 3;
                Assert.Equal(count, (await File.ReadAllLinesAsync(fixture.StartedPath)).Length);
                Assert.Equal(count, (await File.ReadAllLinesAsync(fixture.InitializedPath)).Length);
                Assert.Equal(count, (await File.ReadAllLinesAsync(fixture.ListedPath)).Length);
                Assert.Equal(2, (await File.ReadAllLinesAsync(fixture.CalledPath)).Length);
                output.WriteLine($"stdio-bench {(scoped ? "scoped" : "cold")} {sample} {timer.ElapsedMilliseconds}");
            }
        }
    }

    [SkippableFact]
    public async Task Pythonpath_accepts_explicit_existing_absolute_directories_and_rejects_relative_paths()
    {
        Skip.If(OperatingSystem.IsWindows(), "POSIX stdio fixture");
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")), "Inherited operator config");
        await using var fixture = await PinnedFixture.CreateAsync();
        var valid = fixture.Server with { Environment = new Dictionary<string, string> { ["PYTHONPATH"] = Path.GetDirectoryName(fixture.ScriptPath)! } };
        await fixture.Manager.SaveConfigurationAsync(new([valid]), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Manager.SaveConfigurationAsync(new([valid with
            { Environment = new Dictionary<string, string> { ["PYTHONPATH"] = "." } }]), CancellationToken.None));
        Assert.False(File.Exists(fixture.StartedPath));
    }

    /// <summary>Writes a fixture-owned exact read grant with restrictive operator-file permissions.</summary>
    private static async Task WriteGrantsAsync(string path, ApprovedMcpServer server)
    {
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { schemaVersion = MiniAssistantReadGrantStore.SchemaVersion,
            grants = new[] { new { serverId = server.Id, toolName = "read", targetFingerprint = MiniAssistantTargetFingerprint.Compute(server) } } }));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>Owns one simple read server plus independent launch/call receipts in a fresh temporary directory.</summary>
    private sealed class PinnedFixture : IAsyncDisposable
    {
        private const string Script = """
            #!/bin/sh
            printf '%s\n' "$$" >> started.txt
            while IFS= read -r message; do
              id=$(printf '%s' "$message" | sed -n 's/.*"id":[[:space:]]*\([^,}]*\).*/\1/p')
              case "$message" in
                *'"method":"initialize"'*)
                  printf 'initialized\n' >> initialized.txt
                  printf '{"jsonrpc":"2.0","id":%s,"result":{"protocolVersion":"2025-03-26","capabilities":{"tools":{}},"serverInfo":{"name":"mini-fixture","version":"1.0"}}}\n' "$id"
                  ;;
                *'"method":"tools/list"'*)
                  printf 'listed\n' >> listed.txt
                  printf '{"jsonrpc":"2.0","id":%s,"result":{"tools":[{"name":"read","inputSchema":{"type":"object"}}]}}\n' "$id"
                  ;;
                *'"method":"tools/call"'*)
                  printf 'called\n' >> called.txt
                  case "$message" in
                    *'"notify":true'*) printf '{"jsonrpc":"2.0","method":"notifications/tools/list_changed"}\n' ;;
                  esac
                  printf '{"jsonrpc":"2.0","id":%s,"result":{"content":[{"type":"text","text":"real fixture read"}]}}\n' "$id"
                  ;;
              esac
            done
            """;

        private readonly string _root;
        internal string StartedPath => Path.Combine(_root, "started.txt");
        internal string InitializedPath => Path.Combine(_root, "initialized.txt");
        internal string ListedPath => Path.Combine(_root, "listed.txt");
        internal string CalledPath => Path.Combine(_root, "called.txt");
        internal string ScriptPath => Path.Combine(_root, "fixture.sh");
        internal ApprovedMcpServer Server { get; }
        internal ApprovedMcpClientManager Manager { get; }

        /// <summary>Retains fixture-owned dependencies only; live configuration and inherited MCP servers are not used.</summary>
        private PinnedFixture(string root, ApprovedMcpClientManager manager)
        {
            _root = root;
            Manager = manager;
            Server = new("fixture", "/bin/sh", [ScriptPath], root, ["read"]);
        }

        /// <summary>Creates isolated executable text, policy and allowlist without connecting until the test invokes the manager.</summary>
        internal static async Task<PinnedFixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "small-yuki-mini-pin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "fixture", root, "fixture", 2, root, 16);
            var policy = new LocalPolicyStore(options);
            await policy.SaveAsync(LocalPolicy.Default with { McpClientEnabled = true }, CancellationToken.None);
            var manager = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var fixture = new PinnedFixture(root, manager);
            await File.WriteAllTextAsync(fixture.ScriptPath, Script);
            await manager.SaveConfigurationAsync(new([fixture.Server]), CancellationToken.None);
            return fixture;
        }

        /// <summary>The manager has already disposed its per-call client; remove only the owned fixture directory.</summary>
        public ValueTask DisposeAsync()
        {
            Directory.Delete(_root, true);
            return ValueTask.CompletedTask;
        }
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Control.Features.MiniAssistant;
using static SmallYuki.Mcp.Tests.MiniAssistantFixtures;

namespace SmallYuki.Mcp.Tests;

/// <summary>Public policy, operator grants, target identity and HTTP contracts using only temporary files and fake dependencies.</summary>
public sealed class MiniAssistantPublicTests
{
    [Fact]
    public void Target_fingerprint_binds_all_launch_fields_but_not_dictionary_or_allowlist_order()
    {
        var server = Server();
        var fingerprint = MiniAssistantTargetFingerprint.Compute(server);
        Assert.Matches("^[0-9a-f]{64}$", fingerprint);
        foreach (var changed in new[]
        {
            server with { Id = "other" }, server with { Command = "/bin/echo" },
            server with { Arguments = ["different"] }, server with { WorkingDirectory = "/" },
            server with { Environment = new Dictionary<string, string> { ["USER"] = "different" } },
            server with { AllowedTools = ["read", "write"] }, server with { RuntimeProfile = "other" }
        }) Assert.NotEqual(fingerprint, MiniAssistantTargetFingerprint.Compute(changed));
        Assert.Equal(fingerprint, MiniAssistantTargetFingerprint.Compute(server with
        {
            AllowedTools = ["second", "read"],
            Environment = new Dictionary<string, string> { ["USER"] = "fixture", ["HOME"] = "/tmp" }
        }));
        Assert.Throws<ArgumentException>(() => MiniAssistantTargetFingerprint.Compute(server with { WorkingDirectory = null }));
    }

    [Fact]
    public async Task Grant_file_is_explicit_bounded_and_strict_with_no_default_targets()
    {
        using var fixture = new PublicFixture();
        var path = Path.Combine(fixture.Root, "grants.json");
        var store = new MiniAssistantReadGrantStore(path);
        Assert.Empty(await store.ReadAsync(CancellationToken.None));
        await File.WriteAllTextAsync(path, GrantJson());
        Assert.Single(await store.ReadAsync(CancellationToken.None));
        foreach (var text in new[]
        {
            "{\"schemaVersion\":\"wrong\",\"grants\":[]}",
            "{\"schemaVersion\":\"small-yuki/mini-read-capabilities-v1\",\"grants\":[],\"ignored\":true}",
            GrantJson().Replace("\"read\"", "\"*\"", StringComparison.Ordinal),
            GrantJson().Replace(new string('a',64), "wrong", StringComparison.Ordinal),
            new string('x',65_537)
        })
        {
            await File.WriteAllTextAsync(path, text);
            await Assert.ThrowsAnyAsync<Exception>(() => store.ReadAsync(CancellationToken.None));
        }
        var duplicate = JsonSerializer.Serialize(new
        {
            schemaVersion = MiniAssistantReadGrantStore.SchemaVersion,
            grants = new[] { new { serverId = "fixture", toolName = "read", targetFingerprint = new string('a',64) },
                new { serverId = "fixture", toolName = "read", targetFingerprint = new string('b',64) } }
        });
        await File.WriteAllTextAsync(path, duplicate);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(CancellationToken.None));
    }

    [SkippableFact]
    public async Task Operator_file_rejects_final_symlink_and_group_writable_permissions()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip.If(true, "Unix file permission fixture");
            return;
        }
        using var fixture = new PublicFixture();
        var path = Path.Combine(fixture.Root, "grants.json");
        var alias = Path.Combine(fixture.Root, "alias.json");
        await File.WriteAllTextAsync(path, GrantJson());
        File.CreateSymbolicLink(alias, path);
        await Assert.ThrowsAsync<InvalidDataException>(() => new MiniAssistantReadGrantStore(alias).ReadAsync(CancellationToken.None));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);
        await Assert.ThrowsAsync<InvalidDataException>(() => new MiniAssistantReadGrantStore(path).ReadAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("answer", false, true, false)]
    [InlineData("summary", false, true, false)]
    [InlineData("extract", true, false, false)]
    [InlineData("approved_read", true, true, false)]
    public async Task Public_wrapper_enforces_existing_operation_policy_before_model_or_read(
        string kind, bool summary, bool extract, bool mcp)
    {
        using var fixture = new PublicFixture();
        await fixture.Policy.SaveAsync(LocalPolicy.Default with { SummarizeEnabled = summary, ExtractEnabled = extract, McpClientEnabled = mcp }, CancellationToken.None);
        var request = kind == "approved_read" ? ReadRequest() : new MiniAssistantRequest(kind, "source");
        var result = await fixture.Service.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal("rejected", result.Status);
        Assert.Equal("policy_disabled", result.Provenance.Error);
        Assert.Equal(0, fixture.Model.Calls);
        Assert.False(result.Provenance.ToolAttempted);
    }

    [Fact]
    public async Task Public_plain_mode_does_not_read_grants_or_history_and_unknown_read_is_denied()
    {
        using var fixture = new PublicFixture();
        await File.WriteAllTextAsync(fixture.GrantsPath, "broken operator file");
        var result = await fixture.Service.ExecuteAsync(new("answer", "Question"), CancellationToken.None);
        Assert.Equal("completed", result.Status);
        Assert.Equal(1, fixture.Model.Calls);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "history.jsonl")));
        await fixture.Policy.SaveAsync(LocalPolicy.Default with { McpClientEnabled = true }, CancellationToken.None);
        File.Delete(fixture.GrantsPath);
        var read = await fixture.Service.ExecuteAsync(ReadRequest(), CancellationToken.None);
        Assert.Equal("read_capability_denied", read.Provenance.Error);
        Assert.False(read.Provenance.ToolAttempted);
        Assert.Equal(1, fixture.Model.Calls);
    }

    [Theory]
    [InlineData("http://evil.example")]
    [InlineData("http://127.0.0.1:8100")]
    [InlineData("null")]
    [InlineData("")]
    public async Task Fast_http_rejects_foreign_or_absent_origin_without_model_work(string origin)
    {
        using var fixture = new PublicFixture();
        var context = Context("{}", origin);
        var result = await MiniAssistantEndpointMapping.HandleAsync(context, fixture.Service, CancellationToken.None);
        Assert.Equal(403, ((IStatusCodeHttpResult)result).StatusCode);
        Assert.Equal(0, fixture.Model.Calls);
    }

    [Fact]
    public async Task Fast_http_accepts_typed_stateless_request_and_returns_host_receipt()
    {
        using var fixture = new PublicFixture();
        var context = Context("{\"kind\":\"answer\",\"input\":\"Question\"}");
        var result = await MiniAssistantEndpointMapping.HandleAsync(context, fixture.Service, CancellationToken.None);
        Assert.Equal(200, ((IStatusCodeHttpResult)result).StatusCode);
        var receipt = Assert.IsType<MiniAssistantResult>(((IValueHttpResult)result).Value);
        Assert.Equal("completed", receipt.Status);
        Assert.False(receipt.Provenance.ActualCall);
        Assert.Equal(1, fixture.Model.Calls);
        Assert.DoesNotContain("history", fixture.Model.Data!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("{\"kind\":\"answer\",\"input\":\"x\",\"history\":[\"hidden transcript\"]}", 400)]
    [InlineData("null", 400)]
    [InlineData("invalid JSON", 400)]
    public async Task Fast_http_rejects_invalid_or_hidden_transcript_payload(string body, int status)
    {
        using var fixture = new PublicFixture();
        var result = await MiniAssistantEndpointMapping.HandleAsync(Context(body), fixture.Service, CancellationToken.None);
        Assert.Equal(status, ((IStatusCodeHttpResult)result).StatusCode);
        Assert.Equal(0, fixture.Model.Calls);
    }

    [Fact]
    public async Task Fast_http_enforces_wire_size_even_without_content_length_and_checks_peer_host_type()
    {
        using var fixture = new PublicFixture();
        var oversized = Context(new string('x', 65_537));
        oversized.Request.ContentLength = null;
        Assert.Equal(413, ((IStatusCodeHttpResult)await MiniAssistantEndpointMapping.HandleAsync(oversized, fixture.Service, CancellationToken.None)).StatusCode);
        var wrongType = Context("{}");
        wrongType.Request.ContentType = "text/plain";
        Assert.Equal(415, ((IStatusCodeHttpResult)await MiniAssistantEndpointMapping.HandleAsync(wrongType, fixture.Service, CancellationToken.None)).StatusCode);
        var remote = Context("{}");
        remote.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        Assert.Equal(403, ((IStatusCodeHttpResult)await MiniAssistantEndpointMapping.HandleAsync(remote, fixture.Service, CancellationToken.None)).StatusCode);
        var rebind = Context("{}", "http://evil.example:8090");
        rebind.Request.Host = new HostString("evil.example", 8090);
        Assert.Equal(403, ((IStatusCodeHttpResult)await MiniAssistantEndpointMapping.HandleAsync(rebind, fixture.Service, CancellationToken.None)).StatusCode);
        Assert.Equal(0, fixture.Model.Calls);
    }

    [Fact]
    public async Task Adapter_observer_error_envelope_is_not_synthesized_and_exception_is_not_false_confirmation()
    {
        var content = JsonSerializer.SerializeToElement(new[] { new { type = "text", text = "{\"error\":{\"code\":\"observer_unavailable\"}}" } });
        var calls = 0;
        var adapter = new MiniAssistantApprovedReadExecutor((_, pin, _) =>
        {
            calls++;
            Assert.Equal(new string('a', 64), pin);
            return Task.FromResult(new ApprovedMcpToolResult("fixture", "observer_metrics", false, "", false) { Content = content, Reason = "completed" });
        }, new string('a', 64));
        var outcome = await adapter.ExecuteAsync(new("fixture", "observer_metrics", JsonSerializer.SerializeToElement(new { })), CancellationToken.None);
        Assert.True(outcome.IsError);
        Assert.Equal(MiniAssistantDispatch.Confirmed, outcome.Dispatch);
        Assert.Equal(1, calls);
        var model = new Model();
        var result = await new MiniAssistantExecutor(model, new([new("fixture", "observer_metrics")]), adapter)
            .ExecuteAsync(ReadRequest("observer_metrics"), CancellationToken.None);
        Assert.Equal("tool_failed", result.Status);
        Assert.Equal(0, model.Calls);
    }

    [SkippableFact]
    public async Task Capability_discovery_exposes_only_current_exact_pairs_without_process_or_model_work()
    {
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")),
            "Fixture refuses an inherited operator configuration path.");
        using var fixture = new PublicFixture();
        await fixture.Policy.SaveAsync(LocalPolicy.Default with { McpClientEnabled = true }, CancellationToken.None);
        var marker = Path.Combine(fixture.Root, "must-not-start");
        var script = Path.Combine(fixture.Root, "never-start.sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\ntouch must-not-start\n");
        var target = new ApprovedMcpServer("fixture", "/bin/sh", [script, "NEVER_EXPOSE_ARGUMENT"], fixture.Root,
            ["read"], new Dictionary<string, string> { ["USER"] = "NEVER_EXPOSE_ENV" });
        await fixture.Manager.SaveConfigurationAsync(new([target]), CancellationToken.None);
        var fingerprint = MiniAssistantTargetFingerprint.Compute(target);
        var grants = new[]
        {
            new { serverId = "fixture", toolName = "read", targetFingerprint = fingerprint },
            new { serverId = "unknown", toolName = "read", targetFingerprint = fingerprint },
            new { serverId = "fixture", toolName = "not_allowlisted", targetFingerprint = fingerprint }
        };
        await File.WriteAllTextAsync(fixture.GrantsPath,
            JsonSerializer.Serialize(new { schemaVersion = MiniAssistantReadGrantStore.SchemaVersion, grants }));
        var capabilities = await fixture.Service.GetCapabilitiesAsync(CancellationToken.None);
        var pair = Assert.Single(capabilities.EligibleReads);
        Assert.Equal(new MiniAssistantEligibleRead("fixture", "read"), pair);
        Assert.Null(capabilities.Error);
        Assert.Equal(192, capabilities.Budgets.MaximumOutputTokens);
        Assert.True(capabilities.Policy.McpClientEnabled);
        var serialized = JsonSerializer.Serialize(capabilities);
        Assert.DoesNotContain("NEVER_EXPOSE", serialized);
        Assert.DoesNotContain(fingerprint, serialized);
        Assert.DoesNotContain(fixture.Root, serialized);
        Assert.False(File.Exists(marker));
        Assert.Equal(0, fixture.Model.Calls);

        await fixture.Manager.SaveConfigurationAsync(new([target with { Arguments = [script, "retargeted"] }]), CancellationToken.None);
        Assert.Empty((await fixture.Service.GetCapabilitiesAsync(CancellationToken.None)).EligibleReads);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Capability_discovery_policy_off_or_bad_grant_file_fails_closed_with_safe_metadata()
    {
        using var fixture = new PublicFixture();
        var disabled = await fixture.Service.GetCapabilitiesAsync(CancellationToken.None);
        Assert.Empty(disabled.EligibleReads);
        Assert.False(disabled.Policy.McpClientEnabled);
        await fixture.Policy.SaveAsync(LocalPolicy.Default with { McpClientEnabled = true }, CancellationToken.None);
        await File.WriteAllTextAsync(fixture.GrantsPath, "PRIVATE_INVALID_GRANT");
        var unavailable = await fixture.Service.GetCapabilitiesAsync(CancellationToken.None);
        Assert.Equal("capabilities_or_policy_unavailable", unavailable.Error);
        Assert.Empty(unavailable.EligibleReads);
        Assert.DoesNotContain("PRIVATE_INVALID", JsonSerializer.Serialize(unavailable));
        Assert.Equal(0, fixture.Model.Calls);
    }

    /// <summary>Known synthetic target; computing its fingerprint never runs its executable.</summary>
    private static ApprovedMcpServer Server() => new("fixture", "/bin/sh", ["fixture.sh"], "/tmp", ["read", "second"],
        new Dictionary<string, string> { ["HOME"] = "/tmp", ["USER"] = "fixture" });

    /// <summary>Creates one valid operator grant for file-parser tests, without enabling a live target.</summary>
    private static string GrantJson() => JsonSerializer.Serialize(new
    {
        schemaVersion = MiniAssistantReadGrantStore.SchemaVersion,
        grants = new[] { new { serverId = "fixture", toolName = "read", targetFingerprint = new string('a', 64) } }
    });

    /// <summary>Models a same-origin loopback JSON request, with an owned in-memory body.</summary>
    private static DefaultHttpContext Context(string body, string origin = "http://127.0.0.1:8090")
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("127.0.0.1", 8090);
        context.Request.Headers.Origin = origin;
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        return context;
    }

    /// <summary>Owns only a fresh temporary policy/grant directory and fake model; the manager never connects in these tests.</summary>
    private sealed class PublicFixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "small-yuki-mini-public-" + Guid.NewGuid().ToString("N"));
        internal string GrantsPath => Path.Combine(Root, "grants.json");
        internal Model Model { get; } = new();
        internal LocalPolicyStore Policy { get; }
        internal ApprovedMcpClientManager Manager { get; }
        internal MiniAssistantService Service { get; }

        /// <summary>Constructs dependencies with explicitly isolated paths; no global operator file is read.</summary>
        internal PublicFixture()
        {
            Directory.CreateDirectory(Root);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "fixture", Root, "fixture", 1, Root, 16);
            Policy = new LocalPolicyStore(options);
            Manager = new ApprovedMcpClientManager(options, Policy, NullLogger<ApprovedMcpClientManager>.Instance);
            Service = new MiniAssistantService(Model, Policy, new MiniAssistantReadGrantStore(GrantsPath), Manager, new());
        }

        /// <summary>Deletes only this fixture's owned directory after all awaited work has completed.</summary>
        public void Dispose() => Directory.Delete(Root, true);
    }
}

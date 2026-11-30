using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using SmallYuki.Control.Features.Observability;
using SmallYuki.Observability;

namespace SmallYuki.Mcp.Tests;

/// <summary>Uses only temporary journals and synthetic local producers; never calls models, configured MCP servers or live data.</summary>
public sealed class ObservabilityTests
{
    [Fact]
    public async Task Two_stdio_processes_publish_contiguous_durable_events_readable_after_both_exit()
    {
        var root = Temporary();
        try
        {
            var probe = ProbePath();
            using var first = StartWriter(probe, root);
            using var second = StartWriter(probe, root);
            await Task.WhenAll(first.WaitForExitAsync(), second.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, first.ExitCode);
            Assert.Equal(0, second.ExitCode);
            await using var reader = new OperationJournal(new(root), "control");
            var read = reader.ReadActivity(100, null, null, null, null, _ => true, _ => true);
            Assert.Equal(48, read.Events.Count);
            Assert.Equal(Enumerable.Range(1, 48).Select(value => value.ToString()), read.Events.Select(value => value.Event.Sequence));
            Assert.Equal(2, read.Events.Select(value => value.Event.SessionId).Distinct().Count());
            Assert.All(read.Events.GroupBy(value => value.Event.OperationId), group => Assert.Equal(new[] { "started", "finished" }, group.Select(value => value.Event.Phase)));
            Assert.Equal(24, reader.ReadTechnical(new(100, null, null, null)).Events.Count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Two_processes_using_directory_aliases_share_one_epoch_and_sequence()
    {
        var root = Temporary();
        var alias = Path.Combine(Path.GetTempPath(), "yuki-journal-alias-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateSymbolicLink(alias, root);
            Assert.Equal(new ObservabilityOptions(root).Directory, new ObservabilityOptions(alias).Directory);
            if (OperatingSystem.IsMacOS() && root.StartsWith("/var/", StringComparison.Ordinal))
                Assert.Equal(new ObservabilityOptions(root).Directory, new ObservabilityOptions("/private" + root).Directory);
            using var first = StartWriter(ProbePath(), root);
            using var second = StartWriter(ProbePath(), alias);
            await Task.WhenAll(first.WaitForExitAsync(), second.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, first.ExitCode); Assert.Equal(0, second.ExitCode);
            await using var reader = new OperationJournal(new(root), "control");
            var read = reader.ReadActivity(100, null, null, null, null, _ => true, _ => true);
            Assert.Equal(48, read.Events.Count);
            Assert.Single(read.Events.Select(value => value.Event.JournalEpoch).Distinct());
            Assert.Equal(Enumerable.Range(1, 48).Select(value => value.ToString()), read.Events.Select(value => value.Event.Sequence));
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
                Assert.Equal(JournalPaths.MutexKey(root), JournalPaths.MutexKey(root.ToUpperInvariant()));
        }
        finally { if (Directory.Exists(alias)) Directory.Delete(alias); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Mac_tmp_and_private_tmp_writers_use_the_same_durable_files()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var root = "/private/tmp/yuki-explicit-tmp-" + Guid.NewGuid().ToString("N");
        var alias = root.Replace("/private/tmp/", "/tmp/", StringComparison.Ordinal);
        Directory.CreateDirectory(root);
        try
        {
            Assert.Equal(new ObservabilityOptions(root), new ObservabilityOptions(alias));
            using var first = StartWriter(ProbePath(), root);
            using var second = StartWriter(ProbePath(), alias);
            await Task.WhenAll(first.WaitForExitAsync(), second.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, first.ExitCode); Assert.Equal(0, second.ExitCode);
            await using var reader = new OperationJournal(new(root), "control");
            var events = reader.ReadActivity(100, null, null, null, null, _ => true, _ => true).Events;
            Assert.Equal(48, events.Count);
            Assert.Equal(Enumerable.Range(1, 48).Select(value => value.ToString()), events.Select(value => value.Event.Sequence));
        }
        finally { Directory.Delete(root, true); }
    }

    [SkippableFact]
    public async Task Case_alias_writers_share_one_mutex_on_case_insensitive_volumes()
    {
        Skip.IfNot(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows());
        var root = Temporary();
        var alias = root.ToUpperInvariant();
        try
        {
            Skip.IfNot(Directory.Exists(alias), "Volume is case-sensitive; these paths do not alias.");
            using var first = StartWriter(ProbePath(), root);
            using var second = StartWriter(ProbePath(), alias);
            await Task.WhenAll(first.WaitForExitAsync(), second.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, first.ExitCode); Assert.Equal(0, second.ExitCode);
            await using var reader = new OperationJournal(new(root), "control");
            var events = reader.ReadActivity(100, null, null, null, null, _ => true, _ => true).Events;
            Assert.Equal(48, events.Count);
            Assert.Equal(Enumerable.Range(1, 48).Select(value => value.ToString()), events.Select(value => value.Event.Sequence));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("mcp")]
    [InlineData("acp")]
    [InlineData("control")]
    public async Task Actual_model_boundary_records_paired_metadata_without_private_metric_opt_in_or_content(string source)
    {
        var root = Temporary();
        try
        {
            await using (var journal = new OperationJournal(new(root), source))
            {
                var options = new YukiOptions("http://127.0.0.1:1/v1/", "test", Path.Combine(root, "unused-data"), "test", 30, root, 16);
                var telemetry = new YukiOperationTelemetry(options, journal);
                using var http = new HttpClient(new Handler()) { BaseAddress = new Uri(options.LlamaBaseUrl) };
                var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options), new InProcessModelAdmission(options), new PrivateModelMetrics(options), telemetry);
                var result = await client.CompleteAsync("PROMPT_PRIVATE", "HISTORY_PRIVATE /secret/workspace", 64, default);
                Assert.Equal("RESPONSE_PRIVATE", result.Content);
                Assert.False(telemetry.GetHealth().Enabled);
                Assert.Empty(telemetry.GetHealth().Aggregates);
            }
            await using var reader = new OperationJournal(new(root), "control");
            var read = reader.ReadActivity(100, null, null, null, null, _ => true, _ => true);
            Assert.Equal(2, read.Events.Count);
            Assert.All(read.Events, row => Assert.Equal(source, row.Event.Source));
            Assert.Equal("succeeded", read.Events[1].Event.Outcome);
            Assert.True(read.Events[1].Event.DurationMs >= 0);
            var stored = string.Join("", Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories).Select(File.ReadAllText));
            foreach (var forbidden in new[] { "PROMPT_PRIVATE", "RESPONSE_PRIVATE", "HISTORY_PRIVATE", "/secret/workspace" }) Assert.DoesNotContain(forbidden, stored);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Rotation_is_global_bounded_and_missing_committed_segment_fails_closed()
    {
        var root = Temporary();
        try
        {
            var options = new ObservabilityOptions(root, ActivityMaxBytes: 65536, TechnicalMaxBytes: 131072);
            for (var batch = 0; batch < 6; batch++)
            {
                await using var writer = new OperationJournal(options);
                for (var index = 0; index < 18; index++) { using var lease = writer.Begin("TaskOrchestration"); lease.Complete("failed"); }
            }
            await using var reader = new OperationJournal(options, "control");
            var status = reader.ActivityStatus();
            Assert.True(status.UsedBytes <= options.ActivityMaxBytes);
            Assert.True(long.Parse(status.OldestSequence) > 1);
            Assert.True(reader.TechnicalStatus().UsedBytes <= options.TechnicalMaxBytes);
            var segment = Directory.GetFiles(Path.Combine(root, "agent-activity"), "segment-*.jsonl")[0];
            File.Delete(segment);
            Assert.ThrowsAny<Exception>(() => reader.ActivityStatus());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Disabled_or_unavailable_sink_does_not_replace_primary_work_and_does_not_write_stdout()
    {
        var root = Temporary();
        try
        {
            var bad = Path.Combine(root, "file"); File.WriteAllText(bad, "sentinel");
            await using var unavailable = new OperationJournal(new(bad));
            using (var lease = unavailable.Begin("ModelRequest")) lease.Complete("succeeded");
            Assert.False(unavailable.Enabled);
            Assert.Equal("sentinel", File.ReadAllText(bad));
            var disabled = Path.Combine(root, "disabled");
            await using var off = new OperationJournal(new(disabled, false));
            using (var lease = off.Begin("ModelRequest")) lease.Complete("failed");
            Assert.False(Directory.Exists(disabled));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Generic_http_contracts_expose_real_metadata_cursors_privacy_and_local_security()
    {
        var root = Temporary();
        try
        {
            await using (var writer = new OperationJournal(new(root)))
            {
                using var one = writer.Begin("ModelRequest"); one.Complete("succeeded");
                using var two = writer.Begin("TaskOrchestration"); two.Complete("rejected");
            }
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton<OperationJournal>(_ => new(new(root), "control"));
            await using var app = builder.Build();
            app.MapObservabilityEndpoints();
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var samples = new Dictionary<string, JsonElement>();
            using var activity = JsonDocument.Parse(await client.GetStringAsync("/api/agent-activity/v1/events?limit=2"));
            samples["activityPage"] = activity.RootElement.Clone();
            Assert.Equal("failed", activity.RootElement.GetProperty("events")[1].GetProperty("outcome").GetString());
            Assert.Equal("admission_rejected", activity.RootElement.GetProperty("events")[1].GetProperty("errorCode").GetString());
            Assert.Equal("agent-activity-http/v1", activity.RootElement.GetProperty("schemaVersion").GetString());
            Assert.Equal("small-yuki", activity.RootElement.GetProperty("application").GetString());
            Assert.Equal(2, activity.RootElement.GetProperty("events").GetArrayLength());
            Assert.True(activity.RootElement.GetProperty("hasMore").GetBoolean());
            Assert.Equal(JsonValueKind.Null, activity.RootElement.GetProperty("health").GetProperty("queueBytes").ValueKind);
            var epoch = activity.RootElement.GetProperty("highWatermark").GetProperty("journalEpoch").GetString();
            using var empty = JsonDocument.Parse(await client.GetStringAsync($"/api/agent-activity/v1/events?journalEpoch={epoch}&afterSequence=4"));
            Assert.Equal("4", empty.RootElement.GetProperty("nextCursor").GetProperty("sequence").GetString());
            Assert.Empty(empty.RootElement.GetProperty("events").EnumerateArray());
            foreach (var path in new[] { "/api/technical-logs/v1/events", "/api/agent-activity/v1/status", "/api/technical-logs/v1/status", "/api/diagnostics/v1/metrics" })
            {
                var bytes = await client.GetByteArrayAsync(path);
                Assert.True(bytes.Length <= 262144);
                using var page = JsonDocument.Parse(bytes);
                Assert.Equal("small-yuki", page.RootElement.GetProperty("application").GetString());
                samples[path] = page.RootElement.Clone();
            }
            using var metrics = JsonDocument.Parse(await client.GetStringAsync("/api/diagnostics/v1/metrics"));
            Assert.Equal(Environment.ProcessId, metrics.RootElement.GetProperty("process").GetProperty("processId").GetInt32());
            Assert.Equal(JsonValueKind.Null, metrics.RootElement.GetProperty("storage").GetProperty("dataBytes").ValueKind);
            foreach (var query in new[] { "limit=01", "afterSequence=0", "limit=1&%6cimit=2", "limit=101" })
                Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/agent-activity/v1/events?" + query)).StatusCode);
            foreach (var query in new[] { "q=%GG", "q=%", "q=%80" })
                Assert.Contains(" 400 ", await RawGetAsync(client.BaseAddress!, "/api/agent-activity/v1/events?" + query));
            Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync("/api/agent-activity/v1/events?journalEpoch=old&afterSequence=0")).StatusCode);
            using var foreign = new HttpRequestMessage(HttpMethod.Get, "/api/technical-logs/v1/events"); foreign.Headers.Add("Origin", "https://foreign.invalid");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(foreign)).StatusCode);
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "observability-contract-samples.json"), JsonSerializer.Serialize(samples));
            await app.StopAsync();
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(-1, 100000000)]
    [InlineData(0, 100000000)]
    [InlineData(65535, 100000000)]
    [InlineData(500000001, 100000000)]
    [InlineData(50000000, -1)]
    [InlineData(50000000, 131071)]
    [InlineData(50000000, 100000001)]
    [InlineData(long.MaxValue, long.MaxValue)]
    public void Direct_settings_reject_unbounded_or_impossible_quotas(long activity, long technical)
    {
        Assert.Throws<ArgumentException>(() => new ObservabilityOptions(Path.Combine(Path.GetTempPath(), "yuki-invalid-settings"), ActivityMaxBytes: activity, TechnicalMaxBytes: technical));
    }

    [Theory]
    [InlineData("relative/path")]
    [InlineData("/")]
    public void Settings_reject_relative_paths_and_filesystem_roots(string path) =>
        Assert.Throws<ArgumentException>(() => new ObservabilityOptions(path));

    [Theory]
    [InlineData("SMALL_YUKI_ACTIVITY_MAX_BYTES", "-1")]
    [InlineData("SMALL_YUKI_ACTIVITY_MAX_BYTES", "0")]
    [InlineData("SMALL_YUKI_ACTIVITY_MAX_BYTES", "500000001")]
    [InlineData("SMALL_YUKI_TECHNICAL_MAX_BYTES", "100000001")]
    [InlineData("SMALL_YUKI_TECHNICAL_MAX_BYTES", "9223372036854775808")]
    [InlineData("SMALL_YUKI_OBSERVABILITY_ENABLED", "perhaps")]
    public void Operator_settings_validate_ranges_overflow_and_flag_syntax(string key, string value)
    {
        Assert.ThrowsAny<Exception>(() => ObservabilityOptions.FromEnvironment(name => name == key ? value : null));
    }

    [Fact]
    public void Control_and_mcp_resolve_same_journals_independent_of_workspace_and_data_path()
    {
        var shared = Path.Combine(Path.GetTempPath(), "yuki-shared-fixed");
        var control = ObservabilityOptions.FromEnvironment(name => name == "SMALL_YUKI_OBSERVABILITY_DIR" ? shared : name == "SMALL_YUKI_DATA_PATH" ? "/control" : null);
        var mcp = ObservabilityOptions.FromEnvironment(name => name == "SMALL_YUKI_OBSERVABILITY_DIR" ? shared : name == "SMALL_YUKI_DATA_PATH" ? "/mcp" : null);
        Assert.Equal(control, mcp);
        Assert.EndsWith(Path.DirectorySeparatorChar + "yuki-shared-fixed", control.Directory);
        Assert.Equal(50000000, control.ActivityMaxBytes);
        Assert.Equal(100000000, control.TechnicalMaxBytes);
    }

    [Theory]
    [InlineData(null, 8090)]
    [InlineData("0", 0)]
    [InlineData("18996", 18996)]
    public void Operator_port_override_preserves_default_and_explicit_loopback_ports(string? value, int port) =>
        Assert.Equal(port, ControlListenerOptions.PortFromEnvironment(_ => value));

    [Theory]
    [InlineData("-1")]
    [InlineData("65536")]
    [InlineData("08090")]
    [InlineData("http://foreign.invalid")]
    public void Operator_port_override_rejects_urls_and_noncanonical_numbers(string value) =>
        Assert.Throws<ArgumentException>(() => ControlListenerOptions.PortFromEnvironment(_ => value));

    [Fact]
    public void Source_runtime_is_versionable_but_generated_runtime_remains_ignored()
    {
        var root = Repository();
        var rules = File.ReadAllLines(Path.Combine(root, ".gitignore"));
        Assert.Contains("/runtime/", rules);
        Assert.DoesNotContain("runtime/", rules);
        Assert.True(File.Exists(Path.Combine(root, "src", "SmallYuki.Mcp", "Runtime", "YukiOperationTelemetry.cs")));
    }

    private static string Repository()
    {
        var root = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "tools", "SmallYuki.Observability.Probe"))) root = root.Parent;
        return root?.FullName ?? throw new InvalidOperationException("Repository root unavailable.");
    }

    private static async Task<string> RawGetAsync(Uri origin, string path)
    {
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(origin.Host, origin.Port);
        await using var stream = tcp.GetStream();
        var request = System.Text.Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {origin.Authority}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(request);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static string Temporary()
    { var path = Path.Combine(Path.GetTempPath(), "yuki-observability-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }

    private static Process StartWriter(string probe, string root)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(probe); start.ArgumentList.Add(root); start.ArgumentList.Add("12");
        return Process.Start(start) ?? throw new InvalidOperationException("Synthetic writer did not start.");
    }

    private static string ProbePath()
    {
        var root = Repository();
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        return Path.Combine(root, "tools", "SmallYuki.Observability.Probe", "bin", configuration, "net10.0", "SmallYuki.Observability.Probe.dll");
    }

    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"RESPONSE_PRIVATE\"},\"finish_reason\":\"stop\"}],\"usage\":{}}") });
    }
}

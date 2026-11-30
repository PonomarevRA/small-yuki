using System.Text;
using System.Text.Json;
using SmallYuki.Control.Features.Chats;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Exercises journal compatibility and contested admission lifecycles; no live model or operator files are used.
/// </summary>
public sealed class HarnessReviewRegressionTests
{
    [SkippableFact]
    public void App_preview_rejects_linked_parent_before_reading_external_target()
    {
        Skip.If(OperatingSystem.IsWindows(), "Symbolic-link creation requires operator privilege on Windows.");
        using var workspace = new JournalFixture();
        using var outside = new JournalFixture();
        File.WriteAllText(System.IO.Path.Combine(outside.Options.WorkspaceRoot, "index.html"), "EXTERNAL_PRIVATE_SOURCE");
        Directory.CreateSymbolicLink(System.IO.Path.Combine(workspace.Options.WorkspaceRoot, "linked"), outside.Options.WorkspaceRoot);
        var policy = new LocalPolicyStore(workspace.Options);
        var builder = new SimpleAppBuilder(new WorkspaceFileWriter(workspace.Options, policy), policy);
        Assert.Throws<InvalidOperationException>(() => builder.Propose(new("Preview", "linked", "landing")));
    }

    [Fact]
    public void App_preview_bounds_existing_targets_and_hashes_the_exact_bom_encoded_image()
    {
        using var fixture = new JournalFixture();
        var directory = System.IO.Path.Combine(fixture.Options.WorkspaceRoot, "site"); Directory.CreateDirectory(directory);
        var path = System.IO.Path.Combine(directory, "index.html");
        File.WriteAllText(path, "<h1>Привет</h1>", Encoding.Unicode);
        var bytes = File.ReadAllBytes(path);
        var policy = new LocalPolicyStore(fixture.Options);
        var builder = new SimpleAppBuilder(new WorkspaceFileWriter(fixture.Options, policy), policy);
        var proposal = builder.Propose(new("Preview", "site", "landing"));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(), proposal.Files[0].BeforeSha256);
        Assert.Contains("Привет", proposal.Files[0].Preview);
        File.WriteAllBytes(path, new byte[TextLimits.FileReadMaximumBytes + 1]);
        Assert.Throws<InvalidOperationException>(() => builder.Propose(new("Too large", "site", "landing")));
    }

    [Fact]
    public async Task Tail_reads_preserve_long_unicode_boundary_lines_malformed_recovery_and_legacy_scope()
    {
        using var fixture = new JournalFixture();
        var large = string.Concat(Enumerable.Repeat("ёж🙂\r\n", 20_000));
        await fixture.Store.AppendAsync("chat", "legacy", "old", default);
        await fixture.Store.AppendAsync("chat", "selected", large, default, chatId: "selected");
        await fixture.Store.AppendAsync("mcp", "foreign", "excluded", default, chatId: "selected");
        await File.AppendAllTextAsync(fixture.Path, "{broken}\r\n{unfinished", Encoding.UTF8);
        var selected = Assert.Single(await fixture.Store.ReadChatAsync("selected", 100, default));
        Assert.Equal(large, selected.Output);
        Assert.Equal("legacy", Assert.Single(await fixture.Store.ReadChatAsync("legacy", 1, default)).Input);
        Assert.Equal("foreign", (await fixture.Store.ReadRecentAsync(1, default))[0].Input);
    }

    [Fact]
    public async Task Tail_reader_handles_bom_crlf_unterminated_json_and_another_instances_rewrite()
    {
        using var fixture = new JournalFixture();
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var first = new InteractionHistoryEntry(DateTimeOffset.UnixEpoch, "chat", "one", "first", ChatId: "a");
        var second = first with { Input = "two", Output = "second", ChatId = "b" };
        await File.WriteAllTextAsync(fixture.Path, JsonSerializer.Serialize(first, json) + "\r\n" + JsonSerializer.Serialize(second, json), new UTF8Encoding(true));
        Assert.Equal(["one", "two"], (await fixture.Store.ReadRecentAsync(2, default)).Reverse().Select(x => x.Input));
        var other = new InteractionHistoryStore(fixture.Options);
        Assert.Equal(1, await other.DeleteChatAsync("b", default));
        Assert.Equal("one", Assert.Single(await fixture.Store.ReadRecentAsync(100, default)).Input);
        await other.AppendAsync("chat", "three", "new", default, chatId: "a");
        Assert.Equal(["one", "three"], (await fixture.Store.ReadChatAsync("a", 100, default)).Select(x => x.Input));
    }

    [Fact]
    public async Task Sparse_chat_reads_remain_cancellable_and_never_return_other_chats()
    {
        using var fixture = new JournalFixture();
        for (var i = 0; i < 250; i++) await fixture.Store.AppendAsync("chat", "foreign", new string('я', 1024), default, chatId: "other");
        Assert.Empty(await fixture.Store.ReadChatAsync("absent", 100, default));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Store.ReadChatAsync("absent", 100, cancelled.Token));
    }

    [Fact]
    public async Task Same_chat_lanes_never_overlap_under_contested_release_and_leases_dispose_once()
    {
        var sequencer = new ChatRequestSequencer();
        var active = 0;
        var count = 0;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            for (var turn = 0; turn < 100; turn++)
            {
                var lease = await sequencer.EnterAsync("same", default);
                Assert.Equal(1, Interlocked.Increment(ref active));
                await Task.Yield();
                count++;
                Interlocked.Decrement(ref active);
                await lease.DisposeAsync(); await lease.DisposeAsync();
            }
        }));
        Assert.Equal(2000, count);
    }

    [Fact]
    public async Task Cancelled_admission_racing_release_cannot_strand_the_model_slot()
    {
        var options = new JournalFixture();
        using (options)
        {
            var admission = new InProcessModelAdmission(options.Options);
            for (var iteration = 0; iteration < 200; iteration++)
            {
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var first = admission.ExecuteAsync(async _ => { await release.Task; return 1; }, default);
                using var cancel = new CancellationTokenSource();
                var cancelled = admission.ExecuteAsync(_ => Task.FromResult(2), cancel.Token);
                await Task.WhenAll(Task.Run(() => release.TrySetResult()), Task.Run(() => cancel.Cancel()));
                await first;
                try { await cancelled; } catch (OperationCanceledException) { }
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                Assert.Equal(3, await admission.ExecuteAsync(_ => Task.FromResult(3), deadline.Token));
                Assert.Equal(0, admission.Status.Active);
                Assert.Equal(0, admission.Status.Waiting);
            }
        }
    }

    private sealed class JournalFixture : IDisposable
    {
        private readonly string _root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "yuki-review-tests-" + Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(_root, "history.jsonl");
        public YukiOptions Options { get; }
        public InteractionHistoryStore Store { get; }
        public JournalFixture()
        {
            Directory.CreateDirectory(_root);
            Options = new("http://127.0.0.1:8081/v1/", "fixture", _root, "review", 3, _root, 4);
            Store = new(Options);
        }
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}

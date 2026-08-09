using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class LocalRuntimeTests
{
    [Fact]
    public async Task Model_requests_wait_in_a_bounded_fifo_queue()
    {
        var firstRequestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestNumber = 0;
        using var http = new HttpClient(new StubHandler(async _ =>
        {
            if (Interlocked.Increment(ref requestNumber) == 1)
            {
                firstRequestStarted.SetResult();
                await releaseFirstRequest.Task;
            }

            return JsonResponse();
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options(queueLimit: 2);
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));

        var first = client.CompleteAsync("system", "first", 10, CancellationToken.None);
        await firstRequestStarted.Task;
        var second = client.CompleteAsync("system", "second", 10, CancellationToken.None);

        Assert.True(SpinWait.SpinUntil(() => client.QueueStatus.Waiting == 1, TimeSpan.FromSeconds(1)));
        Assert.Equal(1, client.QueueStatus.Active);
        releaseFirstRequest.SetResult();

        await Task.WhenAll(first, second);
        Assert.Equal(0, client.QueueStatus.Waiting);
        Assert.Equal(0, client.QueueStatus.Active);
    }

    [Fact]
    public async Task Model_request_queue_rejects_when_waiting_limit_is_reached()
    {
        var firstRequestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestNumber = 0;
        using var http = new HttpClient(new StubHandler(async _ =>
        {
            if (Interlocked.Increment(ref requestNumber) == 1)
            {
                firstRequestStarted.SetResult();
                await releaseFirstRequest.Task;
            }

            return JsonResponse();
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options(queueLimit: 1);
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));

        var first = client.CompleteAsync("system", "first", 10, CancellationToken.None);
        await firstRequestStarted.Task;
        var second = client.CompleteAsync("system", "second", 10, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CompleteAsync("system", "third", 10, CancellationToken.None));

        releaseFirstRequest.SetResult();
        await Task.WhenAll(first, second);
    }

    [Fact]
    public async Task Admission_is_shared_within_a_host_and_labels_its_scope_honestly()
    {
        var firstRequestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestNumber = 0;
        using var http = new HttpClient(new StubHandler(async _ =>
        {
            if (Interlocked.Increment(ref requestNumber) == 1)
            {
                firstRequestStarted.SetResult();
                await releaseFirstRequest.Task;
            }

            return JsonResponse();
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options(queueLimit: 2);
        var admission = new InProcessModelAdmission(options);
        var rules = new GlobalBehaviorRulesStore(options);
        var firstClient = new LlamaServerClient(http, options, rules, admission, new PrivateModelMetrics(options));
        var secondClient = new LlamaServerClient(http, options, rules, admission, new PrivateModelMetrics(options));

        var first = firstClient.CompleteAsync("system", "first", 10, CancellationToken.None);
        await firstRequestStarted.Task;
        var second = secondClient.CompleteAsync("system", "second", 10, CancellationToken.None);

        Assert.True(SpinWait.SpinUntil(() => admission.Status.Waiting == 1, TimeSpan.FromSeconds(1)));
        Assert.Equal("in-process", firstClient.QueueStatus.Scope);
        Assert.Equal(firstClient.QueueStatus, secondClient.QueueStatus);
        releaseFirstRequest.SetResult();

        await Task.WhenAll(first, second);
    }

    [Fact]
    public async Task Cancellation_before_admission_never_calls_the_model()
    {
        var requestCount = 0;
        using var http = new HttpClient(new StubHandler(_ =>
        {
            Interlocked.Increment(ref requestCount);
            return Task.FromResult(JsonResponse());
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options();
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.CompleteAsync("system", "secret request", 10, cancellation.Token));

        Assert.Equal(0, requestCount);
        Assert.Equal(0, client.QueueStatus.Waiting);
        Assert.Equal(0, client.QueueStatus.Active);
    }

    [Fact]
    public async Task Private_metrics_are_opt_in_and_never_retain_model_content()
    {
        var disabledOptions = Options();
        var disabledMetrics = new PrivateModelMetrics(disabledOptions);
        var enabledOptions = Options() with { PrivateMetricsEnabled = true };
        var enabledMetrics = new PrivateModelMetrics(enabledOptions);
        using var http = new HttpClient(new StubHandler(_ => Task.FromResult(JsonResponse("private response"))))
        {
            BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
        };
        var client = new LlamaServerClient(
            http,
            enabledOptions,
            new GlobalBehaviorRulesStore(enabledOptions),
            new InProcessModelAdmission(enabledOptions),
            enabledMetrics);

        disabledMetrics.Record(new PrivateModelMetric(
            ModelRequestKind.General, 1, 1, 1, 1, 1, ModelMetricPhase.Completed, null));
        await client.CompleteAsync("private system instruction", "private user payload", 64, CancellationToken.None, ModelRequestKind.Summary);

        Assert.False(disabledMetrics.Snapshot.Enabled);
        Assert.Empty(disabledMetrics.Snapshot.Samples);
        var metric = Assert.Single(enabledMetrics.Snapshot.Samples);
        Assert.Equal(ModelRequestKind.Summary, metric.Kind);
        Assert.Equal("private system instruction".Length, metric.SystemInstructionCharacters);
        Assert.Equal("private user payload".Length, metric.InputCharacters);
        Assert.Equal("private response".Length, metric.OutputCharacters);
        Assert.Equal(ModelMetricPhase.Completed, metric.Phase);

        var serialized = JsonSerializer.Serialize(enabledMetrics.Snapshot);
        Assert.DoesNotContain("private system instruction", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("private user payload", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("private response", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("path", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("source", serialized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Model_request_uses_llama_server_token_limit_field()
    {
        string? payload = null;
        using var http = new HttpClient(new StubHandler(async request =>
        {
            payload = await request.Content!.ReadAsStringAsync();
            return JsonResponse();
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options();
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));

        await client.CompleteAsync("system", "data", 123, CancellationToken.None);

        using var document = System.Text.Json.JsonDocument.Parse(payload!);
        Assert.Equal(123, document.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.False(document.RootElement.TryGetProperty("maxTokens", out _));
    }

    [Fact]
    public async Task Model_response_exposes_a_length_finish_reason_as_truncation_metadata()
    {
        using var http = new HttpClient(new StubHandler(_ => Task.FromResult(JsonResponse("partial", "length"))))
        {
            BaseAddress = new Uri("http://127.0.0.1:8081/v1/")
        };
        var options = Options();
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));

        var result = await client.CompleteAsync("system", "data", 123, CancellationToken.None);

        Assert.True(result.IsTruncated);
        Assert.Equal("length", result.FinishReason);
        Assert.Equal("partial", result.Content);
    }

    [Fact]
    public async Task Local_file_reader_rejects_paths_outside_workspace()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(workspace, "note.txt"), "local text");
            var options = Options(workspaceRoot: workspace);
            var reader = new LocalFileReader(options, new LocalPolicyStore(options));

            var result = await reader.ReadAsync("note.txt", CancellationToken.None);

            Assert.Equal("local text", result.Content);
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync("../outside.txt", CancellationToken.None));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Local_file_reader_rejects_symbolic_links()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-workspace-{Guid.NewGuid():N}");
        var outside = Path.Combine(Path.GetTempPath(), $"small-yuki-outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);
        try
        {
            var secretPath = Path.Combine(outside, "secret.txt");
            await File.WriteAllTextAsync(secretPath, "do not read");
            File.CreateSymbolicLink(Path.Combine(workspace, "linked.txt"), secretPath);
            var options = Options(workspaceRoot: workspace);
            var reader = new LocalFileReader(options, new LocalPolicyStore(options));

            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync("linked.txt", CancellationToken.None));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task Workspace_writer_creates_a_validated_batch_and_reports_only_metadata()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-writer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var writer = new WorkspaceFileWriter(options, policy);

            var result = await writer.ApplyAsync(new WorkspaceFileBatch([
                new WorkspaceFileWrite("simple-app/index.html", "<h1>Hello</h1>"),
                new WorkspaceFileWrite("simple-app/app.js", "console.log('hello');")
            ]), CancellationToken.None);

            Assert.Equal(2, result.CreatedCount);
            Assert.Equal(0, result.OverwrittenCount);
            Assert.Equal("<h1>Hello</h1>", await File.ReadAllTextAsync(Path.Combine(workspace, "simple-app", "index.html")));
            Assert.All(result.Files, file => Assert.DoesNotContain("Hello", file.Path));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Workspace_writer_rejects_the_entire_batch_before_writing_when_one_path_is_invalid()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-writer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var writer = new WorkspaceFileWriter(options, policy);

            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ApplyAsync(new WorkspaceFileBatch([
                new WorkspaceFileWrite("would-have-been-created.txt", "safe"),
                new WorkspaceFileWrite("../outside.txt", "unsafe")
            ]), CancellationToken.None));

            Assert.False(File.Exists(Path.Combine(workspace, "would-have-been-created.txt")));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Workspace_writer_is_disabled_by_default()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-writer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var writer = new WorkspaceFileWriter(options, new LocalPolicyStore(options));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ApplyAsync(
                new WorkspaceFileBatch([new WorkspaceFileWrite("blocked.txt", "no")]), CancellationToken.None));

            Assert.Contains("FileWrite", exception.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(workspace, "blocked.txt")));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Workspace_writer_replaces_existing_file_and_marks_it_in_manifest()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-writer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var target = Path.Combine(workspace, "app.txt");
            await File.WriteAllTextAsync(target, "old");
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var writer = new WorkspaceFileWriter(options, policy);

            var result = await writer.ApplyAsync(new WorkspaceFileBatch([new WorkspaceFileWrite("app.txt", "new")]), CancellationToken.None);

            Assert.Equal("new", await File.ReadAllTextAsync(target));
            Assert.Equal(0, result.CreatedCount);
            Assert.Equal(1, result.OverwrittenCount);
            Assert.True(result.Files.Single().Overwritten);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Workspace_writer_rejects_symbolic_link_and_sensitive_targets()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-writer-{Guid.NewGuid():N}");
        var outside = Path.Combine(Path.GetTempPath(), $"small-yuki-outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);
        try
        {
            File.CreateSymbolicLink(Path.Combine(workspace, "linked.txt"), Path.Combine(outside, "secret.txt"));
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var writer = new WorkspaceFileWriter(options, policy);

            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ApplyAsync(
                new WorkspaceFileBatch([new WorkspaceFileWrite("linked.txt", "blocked")]), CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ApplyAsync(
                new WorkspaceFileBatch([new WorkspaceFileWrite(".git/config", "blocked")]), CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ApplyAsync(
                new WorkspaceFileBatch([new WorkspaceFileWrite(".env", "blocked")]), CancellationToken.None));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task Simple_app_proposal_is_no_write_and_apply_creates_a_human_readable_static_app()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-simple-app-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy);

            var proposal = builder.Propose(new SimpleAppProposalRequest("Страница для \"важных\" задач", "task-board", "landing"));

            Assert.Equal("landing", proposal.AppType);
            Assert.Equal(["task-board/app.js", "task-board/index.html", "task-board/styles.css"], proposal.Files.Select(file => file.Path).Order());
            Assert.False(Directory.Exists(Path.Combine(workspace, "task-board")));

            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var applied = await builder.ApplyAsync(new SimpleAppApplyRequest(proposal.ProposalId, true), CancellationToken.None);
            var script = await File.ReadAllTextAsync(Path.Combine(workspace, "task-board", "app.js"));

            Assert.Equal(3, applied.Manifest.CreatedCount);
            Assert.Contains($"const task = {System.Text.Json.JsonSerializer.Serialize("Страница для \"важных\" задач")};", script, StringComparison.Ordinal);
            Assert.Contains("status.textContent = \"Готово: \" + task", script, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Simple_app_plan_survives_policy_denial_and_is_single_use_after_apply()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-simple-app-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy);
            var proposal = builder.Propose(new SimpleAppProposalRequest("Короткий список дел", "daily-list", "checklist"));

            await Assert.ThrowsAsync<InvalidOperationException>(() => builder.ApplyAsync(
                new SimpleAppApplyRequest(proposal.ProposalId, true), CancellationToken.None));
            Assert.False(Directory.Exists(Path.Combine(workspace, "daily-list")));

            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            await builder.ApplyAsync(new SimpleAppApplyRequest(proposal.ProposalId, true), CancellationToken.None);
            await Assert.ThrowsAsync<InvalidOperationException>(() => builder.ApplyAsync(
                new SimpleAppApplyRequest(proposal.ProposalId, true), CancellationToken.None));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Fishing_game_template_is_offline_svg_and_works_from_a_fixed_three_file_plan()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-fishing-game-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy);
            var proposal = builder.Propose(new SimpleAppProposalRequest("Автономная игра Рыбалка", "fishing-game", "fishing-game"));

            Assert.Equal("fishing-game", proposal.AppType);
            Assert.Equal(["fishing-game/app.js", "fishing-game/index.html", "fishing-game/styles.css"], proposal.Files.Select(file => file.Path).Order());
            Assert.False(Directory.Exists(Path.Combine(workspace, "fishing-game")));

            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var applied = await builder.ApplyAsync(new SimpleAppApplyRequest(proposal.ProposalId, true), CancellationToken.None);
            var html = await File.ReadAllTextAsync(Path.Combine(workspace, "fishing-game", "index.html"));
            var styles = await File.ReadAllTextAsync(Path.Combine(workspace, "fishing-game", "styles.css"));
            var script = await File.ReadAllTextAsync(Path.Combine(workspace, "fishing-game", "app.js"));

            Assert.Equal(3, applied.Manifest.CreatedCount);
            Assert.Contains("<svg", html, StringComparison.Ordinal);
            Assert.Contains("id=\"cast-button\"", html, StringComparison.Ordinal);
            Assert.Contains("localStorage", script, StringComparison.Ordinal);
            Assert.Contains("try { localStorage.setItem", script, StringComparison.Ordinal);
            Assert.Contains("state !== \"bite\"", script, StringComparison.Ordinal);
            Assert.DoesNotContain("fetch(", script, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("prefers-reduced-motion", styles, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Expired_simple_app_plan_never_writes_files()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-simple-app-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var clock = new MutableTimeProvider(DateTimeOffset.Parse("2026-08-08T12:00:00+00:00"));
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy, clock);
            var proposal = builder.Propose(new SimpleAppProposalRequest("Заметки", "quick-notes", "notes"));
            clock.Advance(TimeSpan.FromMinutes(16));

            await Assert.ThrowsAsync<InvalidOperationException>(() => builder.ApplyAsync(
                new SimpleAppApplyRequest(proposal.ProposalId, true), CancellationToken.None));

            Assert.False(Directory.Exists(Path.Combine(workspace, "quick-notes")));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Background_queue_returns_a_completed_task_by_id()
    {
        var queue = new LocalModelTaskQueue(Options());
        await queue.StartAsync(CancellationToken.None);
        try
        {
            var queued = queue.EnqueueSummary(_ => Task.FromResult(new SummaryResult("готово", new Usage(null, null, null))));

            Assert.True(SpinWait.SpinUntil(() => queue.Get(queued.Id).Status == "completed", TimeSpan.FromSeconds(1)));
            Assert.Equal("готово", queue.Get(queued.Id).Summary);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
            queue.Dispose();
        }
    }

    [Fact]
    public async Task Interaction_history_is_read_back_from_persistent_storage()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-history-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var store = new InteractionHistoryStore(options);

            await store.AppendAsync("summary", "input", "output", CancellationToken.None);

            var reloadedStore = new InteractionHistoryStore(options);
            var history = await reloadedStore.ReadRecentAsync(10, CancellationToken.None);
            Assert.Single(history);
            Assert.Equal("output", history[0].Output);
            Assert.False(history[0].OutputTruncated);
            Assert.Equal(6, history[0].OutputCharacters);
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Interaction_history_marks_storage_and_model_truncation_explicitly()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-history-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var store = new InteractionHistoryStore(options);

            await store.AppendAsync("chat", "input", new string('x', 48_001), CancellationToken.None, outputMayBeTruncated: true);

            var entry = (await store.ReadRecentAsync(1, CancellationToken.None)).Single();
            Assert.Equal("chat", entry.Operation);
            Assert.True(entry.OutputTruncated);
            Assert.Equal(48_001, entry.OutputCharacters);
            Assert.EndsWith("…", entry.Output, StringComparison.Ordinal);
            Assert.Equal(ResponseTruncation.HistoryStorageLimit, entry.OutputTruncation!.Kind);
            Assert.Contains("полный текст не сохранён", entry.OutputTruncation.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Normal_chat_deletion_removes_only_the_selected_chat_transcript()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-delete-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var history = new InteractionHistoryStore(options);
            await history.AppendAsync("chat", "delete me", "answer", CancellationToken.None, chatId: "chat-a");
            await history.AppendAsync("chat", "keep me", "answer", CancellationToken.None, chatId: "chat-b");
            await history.AppendAsync("project-chat", "project", "answer", CancellationToken.None, chatId: "chat-a");
            await history.AppendAsync("summary", "summary", "answer", CancellationToken.None);

            var removed = await history.DeleteChatAsync("chat-a", CancellationToken.None);
            var remaining = await history.ReadRecentAsync(10, CancellationToken.None);

            Assert.Equal(1, removed);
            Assert.DoesNotContain(remaining, entry => entry.Operation == "chat" && entry.ChatId == "chat-a");
            Assert.Contains(remaining, entry => entry.Operation == "chat" && entry.ChatId == "chat-b");
            Assert.Contains(remaining, entry => entry.Operation == "project-chat" && entry.ChatId == "chat-a");
            Assert.Contains(remaining, entry => entry.Operation == "summary");
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Normal_chat_sessions_are_durable_and_title_the_first_message()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-sessions-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var sessions = new ChatSessionStore(options);
            var created = await sessions.CreateAsync(null, CancellationToken.None);
            var touched = await sessions.TouchAsync(created.Id, "Сделай короткую заметку", CancellationToken.None);
            var reloaded = new ChatSessionStore(options);

            Assert.Equal("Новый чат", created.Title);
            Assert.NotNull(touched);
            Assert.Equal("Сделай короткую заметку", touched!.Title);
            Assert.Equal(touched, (await reloaded.ListAsync(CancellationToken.None)).Single());
            Assert.True(await reloaded.DeleteAsync(created.Id, CancellationToken.None));
            Assert.Empty(await new ChatSessionStore(options).ListAsync(CancellationToken.None));
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Context_budget_is_explicitly_estimated_and_does_not_replay_chat_history()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-context-budget-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16, 4_096);
            var history = new InteractionHistoryStore(options);
            await history.AppendAsync("chat", new string('x', 600), new string('y', 900), CancellationToken.None, chatId: "chat-a");
            var rules = new GlobalBehaviorRulesStore(options);
            var snapshot = await rules.GetAsync(CancellationToken.None);
            await rules.SaveAsync(snapshot.Revision, ["Отвечай кратко"], CancellationToken.None);
            var estimator = new ChatContextBudgetEstimator(options, history, rules);

            var budget = await estimator.EstimateAsync("chat-a", new string('z', 300), CancellationToken.None);

            Assert.Equal(4_096, budget.ContextWindowTokens);
            Assert.Equal(512, budget.ReservedCompletionTokens);
            Assert.Equal(3_584, budget.AvailableInputTokens);
            Assert.Equal(1_500, budget.StoredSessionCharacters);
            Assert.False(budget.HistoryIsAutomaticallySentToModel);
            Assert.Contains("ceil(characters / 3)", budget.EstimationMethod, StringComparison.Ordinal);
            Assert.Contains("не добавляется автоматически", budget.Notice, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Workspace_attachment_uses_an_opaque_signed_token_and_rechecks_file_policy()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-attachment-{Guid.NewGuid():N}");
        var workspace = Path.Combine(root, "workspace");
        var data = Path.Combine(root, "data");
        Directory.CreateDirectory(workspace);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(workspace, "guide.md"), "# Local guide");
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", data, "test", 30, workspace, 16);
            var policy = new LocalPolicyStore(options);
            var attachments = new WorkspaceAttachmentService(options, new LocalFileReader(options, policy), policy);

            var issued = await attachments.CreateForFileMapAsync("chat-a", [new WorkspaceFileCandidate("guide.md", ".md", 13, 1)], CancellationToken.None);
            var attachment = Assert.Single(issued);
            var preview = await attachments.ReadPreviewAsync(attachment.Token, CancellationToken.None);

            Assert.Equal("guide.md", attachment.Name);
            Assert.Equal(".md", attachment.Kind);
            Assert.DoesNotContain("guide.md", attachment.Token, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("# Local guide", preview.Content);
            var changedCharacter = attachment.Token[^1] == 'A' ? "B" : "A";
            await Assert.ThrowsAsync<FileNotFoundException>(() => attachments.ReadPreviewAsync(attachment.Token[..^1] + changedCharacter, CancellationToken.None));

            await policy.SaveAsync(LocalPolicy.Default with { FileReadEnabled = false }, CancellationToken.None);
            await Assert.ThrowsAsync<InvalidOperationException>(() => attachments.ReadPreviewAsync(attachment.Token, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Workspace_attachment_persists_with_normal_chat_history_and_is_revoked_with_its_chat()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-attachment-history-{Guid.NewGuid():N}");
        var workspace = Path.Combine(root, "workspace");
        var data = Path.Combine(root, "data");
        Directory.CreateDirectory(workspace);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(workspace, "page.html"), "<h1>Local</h1>");
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", data, "test", 30, workspace, 16);
            var policy = new LocalPolicyStore(options);
            var service = new WorkspaceAttachmentService(options, new LocalFileReader(options, policy), policy);
            var attachments = await service.CreateForFileMapAsync("chat-a", [new WorkspaceFileCandidate("page.html", ".html", 14, 1)], CancellationToken.None);
            var history = new InteractionHistoryStore(options);

            await history.AppendAsync("chat", "show page", "answer", CancellationToken.None, chatId: "chat-a", attachments: attachments);
            var stored = Assert.Single(await new InteractionHistoryStore(options).ReadChatAsync("chat-a", 1, CancellationToken.None));
            var storedAttachment = Assert.Single(stored.Attachments!);

            Assert.Equal(attachments[0].Token, storedAttachment.Token);
            Assert.Equal("<h1>Local</h1>", (await new WorkspaceAttachmentService(options, new LocalFileReader(options, policy), policy)
                .ReadPreviewAsync(storedAttachment.Token, CancellationToken.None)).Content);
            await service.RevokeChatAsync("chat-a", CancellationToken.None);
            await Assert.ThrowsAsync<FileNotFoundException>(() => service.ReadPreviewAsync(storedAttachment.Token, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Workspace_attachment_rejects_disallowed_or_oversized_map_candidates()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-attachment-filter-{Guid.NewGuid():N}");
        var workspace = Path.Combine(root, "workspace");
        var data = Path.Combine(root, "data");
        Directory.CreateDirectory(workspace);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(workspace, "notes.txt"), "not previewable");
            await File.WriteAllTextAsync(Path.Combine(workspace, "large.js"), new string('x', TextLimits.FileReadMaximumBytes + 1));
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", data, "test", 30, workspace, 16);
            var policy = new LocalPolicyStore(options);
            var service = new WorkspaceAttachmentService(options, new LocalFileReader(options, policy), policy);

            var attachments = await service.CreateForFileMapAsync("chat-a", [
                new WorkspaceFileCandidate("notes.txt", ".txt", 15, 1),
                new WorkspaceFileCandidate("large.js", ".js", TextLimits.FileReadMaximumBytes + 1, 1)
            ], CancellationToken.None);

            Assert.Empty(attachments);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Safe_configuration_reader_omits_mcp_commands_and_environment_values()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test-model", dataPath, "project", 30, Directory.GetCurrentDirectory(), 16);
            var policy = new LocalPolicyStore(options);
            var manager = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            await manager.SaveConfigurationAsync(new McpClientConfiguration([
                new ApprovedMcpServer("safe-server", "/bin/echo", ["ignored"], null, ["safe.tool"], new Dictionary<string, string> { ["USER"] = "local-user" })
            ]), CancellationToken.None);
            var behaviorRules = new GlobalBehaviorRulesStore(options);
            var rules = await behaviorRules.GetAsync(CancellationToken.None);
            await behaviorRules.SaveAsync(rules.Revision, ["Отвечай кратко"], CancellationToken.None);
            var reader = new LocalYukiConfigurationReader(options, policy, manager, behaviorRules);

            var snapshot = await reader.ReadAsync(CancellationToken.None);
            var serialized = await reader.ReadForModelAsync(CancellationToken.None);

            Assert.True(reader.IsConfigurationQuestion("Покажи настройки модели"));
            Assert.Equal("test-model", snapshot.Model);
            Assert.Equal("safe-server", snapshot.McpServers.Single().Id);
            Assert.Equal(["safe.tool"], snapshot.McpServers.Single().AllowedTools);
            Assert.Equal(["Отвечай кратко"], snapshot.GlobalBehaviorRules);
            Assert.DoesNotContain("/bin/echo", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("local-user", serialized, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    private static YukiOptions Options(string? workspaceRoot = null, int queueLimit = 16) =>
        new("http://127.0.0.1:8081/v1/", "test", Path.Combine(Path.GetTempPath(), $"small-yuki-data-{Guid.NewGuid():N}"), "test", 30, workspaceRoot ?? Directory.GetCurrentDirectory(), queueLimit);

    private static HttpResponseMessage JsonResponse(string content = "ok", string? finishReason = null) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $"{{\"choices\":[{{\"message\":{{\"content\":\"{content}\"}}{(finishReason is null ? string.Empty : $",\"finish_reason\":\"{finishReason}\"")}}}],\"usage\":{{}}}}",
            Encoding.UTF8,
            "application/json")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request);
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan value) => _now = _now.Add(value);
    }
}

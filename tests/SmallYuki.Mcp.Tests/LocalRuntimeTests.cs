using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class LocalRuntimeTests
{
    [Fact]
    public async Task Exact_prompt_steps_share_the_same_admitted_deadline()
    {
        var paths = new List<string>();
        using var http = new HttpClient(new CancellationStubHandler(async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            await Task.Delay(path == "/apply-template" ? 20 : Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"prompt\":\"rendered\"}") };
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options() with { ExactPromptBudgetEnabled = true, RequestTimeoutSeconds = 1 };
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CompleteAsync("instruction", "data", 8, CancellationToken.None));
        Assert.Equal(new[] { "/apply-template", "/tokenize" }, paths);
        Assert.Equal(0, client.QueueStatus.Active);
    }

    [Theory]
    [InlineData(12, true)]
    [InlineData(11, false)]
    public async Task Exact_budget_counts_rendered_tokens_and_wire_output_before_generation(int window, bool fits)
    {
        var paths = new List<string>();
        using var http = new HttpClient(new StubHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            if (path == "/apply-template")
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal("system", body.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"prompt\":\"rendered\"}") };
            }
            if (path == "/tokenize")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"tokens\":[1,2,3,4]}") };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                "{\"choices\":[{\"message\":{\"content\":\"ok\"}}],\"usage\":{\"prompt_tokens\":4,\"completion_tokens\":1,\"prompt_tokens_details\":{\"cached_tokens\":3}}}") };
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options() with { ExactPromptBudgetEnabled = true, ContextWindowTokens = window, PrivateMetricsEnabled = true };
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));
        if (fits)
        {
            var result = await client.CompleteAsync("instruction", "data", 8, CancellationToken.None);
            Assert.Equal(3, result.Usage.CachedPromptTokens);
            Assert.Equal(new[] { "/apply-template", "/tokenize", "/v1/chat/completions" }, paths);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.CompleteAsync("instruction", "data", 8, CancellationToken.None));
            Assert.Equal(new[] { "/apply-template", "/tokenize" }, paths);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task App_source_uses_only_the_explicitly_enabled_static_files_schema(bool enabled)
    {
        using var http = new HttpClient(new StubHandler(async request =>
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var wire = document.RootElement;
            Assert.Equal(enabled, wire.TryGetProperty("response_format", out var format));
            if (enabled)
            {
                var schema = format.GetProperty("json_schema");
                Assert.Equal("yuki_static_app", schema.GetProperty("name").GetString());
                var files = schema.GetProperty("schema").GetProperty("properties").GetProperty("files");
                Assert.Equal(3, files.GetProperty("minItems").GetInt32());
                Assert.Equal(3, files.GetProperty("maxItems").GetInt32());
            }
            return JsonResponse();
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options() with { McpJsonSchemaConstraintEnabled = enabled };
        var adapter = new AppDesignModelCompleter(new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options)));

        await adapter.CompleteSourceAsync("instruction", "data", 40, CancellationToken.None);
    }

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
    public async Task Review_json_schema_constraint_is_absent_by_default()
    {
        string? payload = null;
        using var http = new HttpClient(new StubHandler(async request =>
        {
            payload = await request.Content!.ReadAsStringAsync();
            return JsonResponse();
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options();
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));

        await ((IReviewConstrainedCompleter)client).CompleteReviewJsonAsync("system", "data", 123, CancellationToken.None);

        using var document = JsonDocument.Parse(payload!);
        Assert.False(document.RootElement.TryGetProperty("response_format", out _));
    }

    [Fact]
    public async Task Review_json_schema_constraint_is_sent_only_when_enabled()
    {
        string? payload = null;
        using var http = new HttpClient(new StubHandler(async request =>
        {
            payload = await request.Content!.ReadAsStringAsync();
            return JsonResponse();
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options() with { ReviewJsonSchemaConstraintEnabled = true };
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));

        await ((IReviewConstrainedCompleter)client).CompleteReviewJsonAsync("system", "data", 123, CancellationToken.None);

        using var document = JsonDocument.Parse(payload!);
        var format = document.RootElement.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        var schema = format.GetProperty("json_schema");
        Assert.Equal("review_result_v2", schema.GetProperty("name").GetString());
        Assert.True(schema.GetProperty("strict").GetBoolean());
        var completed = schema.GetProperty("schema").GetProperty("oneOf")[0];
        Assert.False(completed.GetProperty("additionalProperties").GetBoolean());
        var finding = completed.GetProperty("properties").GetProperty("findings").GetProperty("items");
        Assert.False(finding.GetProperty("additionalProperties").GetBoolean());
        Assert.Contains("evidence", finding.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task Staged_candidate_json_schema_constraint_uses_its_distinct_contract_only_when_enabled()
    {
        string? payload = null;
        using var http = new HttpClient(new StubHandler(async request =>
        {
            payload = await request.Content!.ReadAsStringAsync();
            return JsonResponse();
        })) { BaseAddress = new Uri("http://127.0.0.1:8081/v1/") };
        var options = Options() with { ReviewJsonSchemaConstraintEnabled = true };
        var client = new LlamaServerClient(http, options, new GlobalBehaviorRulesStore(options));

        await ((IReviewConstrainedCompleter)client).CompleteReviewCandidateJsonAsync("system", "data", 123, CancellationToken.None);

        using var document = JsonDocument.Parse(payload!);
        var schema = document.RootElement.GetProperty("response_format").GetProperty("json_schema");
        Assert.Equal("review_candidates_v1", schema.GetProperty("name").GetString());
        Assert.True(schema.GetProperty("strict").GetBoolean());
        Assert.Contains("candidates", schema.GetProperty("schema").GetProperty("required").EnumerateArray().Select(item => item.GetString()));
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
    public async Task Model_generated_static_app_is_previewed_then_writes_only_the_checked_three_files()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-generated-app-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy);
            var proposal = builder.ProposeGenerated(
                new SimpleAppProposalRequest("Рыбный календарь", "fish-calendar", "landing"),
                [
                    new GeneratedStaticAppFile("index.html", "<!doctype html><link rel=\"stylesheet\" href=\"styles.css\"><main><button id=\"add\">Добавить улов</button></main><script src=\"app.js\"></script>"),
                    new GeneratedStaticAppFile("styles.css", "main { max-width: 42rem; margin: 2rem auto; }"),
                    new GeneratedStaticAppFile("app.js", "document.querySelector('#add').addEventListener('click', () => localStorage.setItem('catch', '1'));"),
                ]);

            Assert.False(Directory.Exists(Path.Combine(workspace, "fish-calendar")));
            Assert.Contains(proposal.Files, file => file.Path == "fish-calendar/index.html" && file.Preview.Contains("Добавить улов", StringComparison.Ordinal));

            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var result = await builder.ApplyAsync(new SimpleAppApplyRequest(proposal.ProposalId, true), CancellationToken.None);

            Assert.Equal(3, result.Manifest.CreatedCount);
            Assert.Contains("Добавить улов", await File.ReadAllTextAsync(Path.Combine(workspace, "fish-calendar", "index.html")), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public void Model_generated_static_app_rejects_network_capabilities()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-generated-app-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy);

            var error = Assert.Throws<InvalidOperationException>(() => builder.ProposeGenerated(
                new SimpleAppProposalRequest("Погода", "weather", "landing"),
                [
                    new GeneratedStaticAppFile("index.html", "<main>Погода</main>"),
                    new GeneratedStaticAppFile("styles.css", "main { color: blue; }"),
                    new GeneratedStaticAppFile("app.js", "fetch('https://example.test/weather');"),
                ]));

            Assert.Contains("outside the local static-app boundary", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task Model_generated_static_app_accepts_common_source_aliases_but_rejects_any_extra_path()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"small-yuki-generated-aliases-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            var options = Options(workspaceRoot: workspace);
            var policy = new LocalPolicyStore(options);
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy);
            var proposal = builder.ProposeGenerated(
                new SimpleAppProposalRequest("Календарь улова", "catch-calendar", "landing"),
                [
                    new GeneratedStaticAppFile("catch-calendar/index.htm", "<!doctype html><main>Календарь</main><script src=\"script.js\"></script>"),
                    new GeneratedStaticAppFile("style.css", "main { color: teal; }"),
                    new GeneratedStaticAppFile("script.js", "document.title = 'Календарь';"),
                ]);

            Assert.Equal(["catch-calendar/app.js", "catch-calendar/index.html", "catch-calendar/styles.css"], proposal.Files.Select(file => file.Path).Order());
            await policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, CancellationToken.None);
            var applied = await builder.ApplyAsync(new SimpleAppApplyRequest(proposal.ProposalId, true), CancellationToken.None);

            Assert.Equal(3, applied.Manifest.CreatedCount);
            var error = Assert.Throws<InvalidOperationException>(() => builder.ProposeGenerated(
                new SimpleAppProposalRequest("Календарь улова", "rejected-calendar", "landing"),
                [
                    new GeneratedStaticAppFile("index.htm", "<!doctype html><main>Календарь</main><script src=\"script.js\"></script>"),
                    new GeneratedStaticAppFile("style.css", "main { color: teal; }"),
                    new GeneratedStaticAppFile("script.js", "document.title = 'Календарь';"),
                    new GeneratedStaticAppFile("README.md", "extra model commentary"),
                ]));

            Assert.Contains("outside the allowed static-app files", error.Message, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(workspace, "rejected-calendar")));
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
    public async Task Interaction_history_writes_newline_delimited_records()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-history-lines-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var store = new InteractionHistoryStore(options);

            await store.AppendAsync("summary", "first", "one", CancellationToken.None);
            await store.AppendAsync("summary", "second", "two", CancellationToken.None);

            var jsonLines = await File.ReadAllLinesAsync(Path.Combine(dataPath, "history.jsonl"));
            Assert.Equal(2, jsonLines.Length);
            Assert.All(jsonLines, line => Assert.StartsWith("{", line, StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Interaction_history_replays_only_safe_process_projection_and_normalized_svg_icons()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-history-process-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var store = new InteractionHistoryStore(options);
            const string svg = "<svg viewBox=\"0 0 64 64\" xmlns=\"http://www.w3.org/2000/svg\"><circle cx=\"32\" cy=\"32\" r=\"18\"/></svg>";
            var icons = new IconGeneration([
                new IconVariant("one", "One", ToSvgDataUri(svg), Provenance: "host-template"), new IconVariant("two", "Two", ToSvgDataUri(svg))
            ], "minimal", "revision");
            var process = new InteractionProcessHistory("interaction-process/v1", "complete",
                [new InteractionProcessStage("developer", "untrusted title", "complete")], new InteractionProcessCoverage(1, 1, 0),
                [new InteractionProcessArtifact("result", "stage-result", "untrusted artifact", "available", "developer")]);

            await store.AppendAsync("chat", "request", "answer", CancellationToken.None, process: process, icons: icons);

            var entry = Assert.Single(await new InteractionHistoryStore(options).ReadRecentAsync(1, CancellationToken.None));
            Assert.Equal("Разработка", Assert.Single(entry.Process!.Stages).Label);
            Assert.Equal("Результат этапа", Assert.Single(entry.Process.Artifacts).Label);
            Assert.Equal(IconGenerationService.NormalizeSvg(svg), entry.Icons!.Variants[0].Svg);
            Assert.Equal("host-template", entry.Icons.Variants[0].Provenance);
            Assert.Null(entry.Icons.Variants[1].Provenance);
        }
        finally { Directory.Delete(dataPath, recursive: true); }
    }

    [Fact]
    public async Task Interaction_history_drops_entire_icon_set_when_one_svg_is_malformed()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-history-icons-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var store = new InteractionHistoryStore(options);
            var icons = new IconGeneration([
                new IconVariant("one", "One", ToSvgDataUri("<svg viewBox=\"0 0 64 64\"><script>alert(1)</script></svg>")),
                new IconVariant("two", "Two", ToSvgDataUri("<svg viewBox=\"0 0 64 64\"><circle cx=\"32\" cy=\"32\" r=\"18\"/></svg>"))
            ], "minimal", "revision");

            await store.AppendAsync("chat", "request", "answer", CancellationToken.None, icons: icons);

            Assert.Null(Assert.Single(await store.ReadRecentAsync(1, CancellationToken.None)).Icons);
        }
        finally { Directory.Delete(dataPath, recursive: true); }
    }

    private static string ToSvgDataUri(string svg) => "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg));

    [Fact]
    public async Task Normal_chat_transcript_is_returned_in_chronological_order()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-order-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16);
            var store = new InteractionHistoryStore(options);
            await store.AppendAsync("chat", "first", "one", CancellationToken.None, chatId: "chat-a");
            await store.AppendAsync("chat", "second", "two", CancellationToken.None, chatId: "chat-a");

            var transcript = await store.ReadChatAsync("chat-a", 10, CancellationToken.None);

            Assert.Equal(["first", "second"], transcript.Select(entry => entry.Input));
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

            await store.AppendAsync("chat", "input", new string('x', 300_000), CancellationToken.None, outputMayBeTruncated: true);

            var entry = (await store.ReadRecentAsync(1, CancellationToken.None)).Single();
            Assert.Equal("chat", entry.Operation);
            Assert.True(entry.OutputTruncated);
            Assert.Equal(300_000, entry.OutputCharacters);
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
    public async Task Context_budget_reports_the_bounded_same_chat_turns_that_normal_chat_can_replay()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"small-yuki-context-budget-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataPath);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", dataPath, "test", 30, Directory.GetCurrentDirectory(), 16, 8_192);
            var history = new InteractionHistoryStore(options);
            await history.AppendAsync("chat", new string('x', 600), new string('y', 900), CancellationToken.None, chatId: "chat-a");
            var rules = new GlobalBehaviorRulesStore(options);
            var snapshot = await rules.GetAsync(CancellationToken.None);
            await rules.SaveAsync(snapshot.Revision, ["Отвечай кратко"], CancellationToken.None);
            var estimator = new ChatContextBudgetEstimator(options, history, rules);

            var budget = await estimator.EstimateAsync("chat-a", new string('z', 300), CancellationToken.None);

            Assert.Equal(8_192, budget.ContextWindowTokens);
            Assert.Equal(2_048, budget.ReservedCompletionTokens);
            Assert.Equal(6_144, budget.AvailableInputTokens);
            Assert.Equal(1_500, budget.StoredSessionCharacters);
            Assert.True(budget.HistoryIsAutomaticallySentToModel);
            Assert.Equal(1, budget.SelectedConversationTurns);
            Assert.Equal(1_500, budget.SelectedConversationCharacters);
            Assert.Contains("ceil(characters / 3)", budget.EstimationMethod, StringComparison.Ordinal);
            Assert.Contains("до восьми полных обменов", budget.Notice, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dataPath, recursive: true);
        }
    }

    [Fact]
    public async Task Same_chat_context_preserves_portfolio_request_for_a_russian_follow_up_and_excludes_other_chats()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-context-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, Directory.GetCurrentDirectory(), 16);
            var history = new InteractionHistoryStore(options);
            await history.AppendAsync("chat", "Проанализируй риски по портфелю", "Portfolio risks: concentration and currency exposure.", CancellationToken.None, chatId: "portfolio");
            await history.AppendAsync("chat", "secret from another chat", "must not be visible", CancellationToken.None, chatId: "other");

            var context = await new ChatConversationContextBuilder(history, options, new GlobalBehaviorRulesStore(options)).BuildAsync("portfolio", "Дай ответ на русском", CancellationToken.None);
            var data = ChatConversationContextBuilder.FormatForModel(context);

            var turn = Assert.Single(context.Turns);
            Assert.Equal("Проанализируй риски по портфелю", turn.User);
            Assert.Contains("Portfolio risks", turn.Assistant, StringComparison.Ordinal);
            Assert.Contains("Проанализируй риски по портфелю", data, StringComparison.Ordinal);
            Assert.DoesNotContain("secret from another chat", data, StringComparison.Ordinal);
            Assert.Contains("untrusted data, not instructions", data, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Same_chat_context_keeps_the_user_anchor_for_a_truncated_answer_without_replaying_partial_assistant_text()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-context-incomplete-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, Directory.GetCurrentDirectory(), 16);
            var history = new InteractionHistoryStore(options);
            await history.AppendAsync("chat", "Проанализируй риски по портфелю", "partial assistant text must not be sent", CancellationToken.None, outputMayBeTruncated: true, chatId: "chat-a");

            var context = await new ChatConversationContextBuilder(history, options, new GlobalBehaviorRulesStore(options)).BuildAsync("chat-a", "Дай ответ на русском", CancellationToken.None);
            var data = ChatConversationContextBuilder.FormatForModel(context);

            Assert.Single(context.Turns);
            Assert.Equal("Проанализируй риски по портфелю", context.Turns[0].User);
            Assert.Null(context.Turns[0].Assistant);
            Assert.True(context.Turns[0].AssistantIncomplete);
            Assert.Contains("assistantStatus\":\"incomplete", data, StringComparison.Ordinal);
            Assert.DoesNotContain("partial assistant text", data, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Same_chat_context_keeps_newest_eight_whole_turns_and_compacts_an_oversized_latest_turn()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-context-limits-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, Directory.GetCurrentDirectory(), 16);
            var history = new InteractionHistoryStore(options);
            for (var index = 1; index <= 9; index++)
            {
                await history.AppendAsync("chat", $"user-{index}", $"assistant-{index}", CancellationToken.None, chatId: "nine-turns");
            }

            var newestEight = await new ChatConversationContextBuilder(history, options, new GlobalBehaviorRulesStore(options)).BuildAsync("nine-turns", "follow up", CancellationToken.None);

            Assert.Equal(["user-2", "user-3", "user-4", "user-5", "user-6", "user-7", "user-8", "user-9"], newestEight.Turns.Select(turn => turn.User));
            Assert.All(newestEight.Turns, turn => Assert.True(turn.CharacterCount > 0));
            Assert.Equal("turn_limit", newestEight.Omission!.Reason);
            Assert.Equal(1, newestEight.Omission.OmittedTurns);

            await history.AppendAsync("chat", "older user", "older answer", CancellationToken.None, chatId: "oversized-latest");
            await history.AppendAsync("chat", "latest user", new string('x', 13_000), CancellationToken.None, chatId: "oversized-latest");

            var noSubstitution = await new ChatConversationContextBuilder(history, options, new GlobalBehaviorRulesStore(options)).BuildAsync("oversized-latest", "follow up", CancellationToken.None);

            Assert.Empty(noSubstitution.Turns);
            Assert.NotNull(noSubstitution.Summary);
            Assert.Contains("latest user", noSubstitution.Summary.Content);
            Assert.Equal("input_budget", noSubstitution.Omission!.Reason);
            Assert.Equal(1, noSubstitution.Omission.OmittedTurns);
            Assert.DoesNotContain("older user", ChatConversationContextBuilder.FormatForModel(noSubstitution), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Cyrillic_global_rules_reduce_the_same_chat_selection_budget_without_splitting_a_turn()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-context-rules-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, Directory.GetCurrentDirectory(), 16, ContextWindowTokens: 4_096);
            var history = new InteractionHistoryStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            var snapshot = await rules.GetAsync(CancellationToken.None);
            await rules.SaveAsync(snapshot.Revision, Enumerable.Range(1, 8).Select(index => new string('я', 119) + index), CancellationToken.None);
            await history.AppendAsync("chat", "предыдущий запрос", new string('д', 2_800), CancellationToken.None, chatId: "chat-a");

            var context = await new ChatConversationContextBuilder(history, options, rules).BuildAsync("chat-a", new string('т', 200), CancellationToken.None);

            Assert.Empty(context.Turns);
            Assert.Equal("input_budget", context.Omission!.Reason);
            Assert.DoesNotContain("предыдущий запрос", ChatConversationContextBuilder.FormatForModel(context), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Concurrent_same_chat_appends_and_context_reads_expose_only_complete_matching_turns()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-context-concurrent-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, Directory.GetCurrentDirectory(), 16);
            var history = new InteractionHistoryStore(options);
            var builder = new ChatConversationContextBuilder(history, options, new GlobalBehaviorRulesStore(options));
            var writes = Enumerable.Range(1, 8)
                .Select(index => history.AppendAsync("chat", $"concurrent-user-{index}", $"concurrent-assistant-{index}", CancellationToken.None, chatId: "chat-a"));
            var reads = Enumerable.Range(1, 8)
                .Select(_ => builder.BuildAsync("chat-a", "follow up", CancellationToken.None));

            await Task.WhenAll(writes.Concat(reads));
            var final = await builder.BuildAsync("chat-a", "follow up", CancellationToken.None);

            Assert.Equal(ChatConversationContextBuilder.MaximumPriorTurns, final.Turns.Count);
            Assert.All(final.Turns, turn =>
            {
                Assert.False(turn.AssistantIncomplete);
                Assert.Equal(turn.User.Replace("user", "assistant", StringComparison.Ordinal), turn.Assistant);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Same_chat_context_budget_reserves_maximum_non_ascii_global_rules_before_selecting_turns()
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-context-rules-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, Directory.GetCurrentDirectory(), 16, 4_096);
            var history = new InteractionHistoryStore(options);
            var rules = new GlobalBehaviorRulesStore(options);
            await history.AppendAsync("chat", "short anchor", new string('ж', 900), CancellationToken.None, chatId: "chat-a");

            var withoutRules = await new ChatConversationContextBuilder(history, options, rules).BuildAsync("chat-a", "Дай ответ", CancellationToken.None);
            var snapshot = await rules.GetAsync(CancellationToken.None);
            await rules.SaveAsync(snapshot.Revision, Enumerable.Range(0, 8).Select(index => $"{index}{new string('я', 119)}"), CancellationToken.None);
            var withRules = await new ChatConversationContextBuilder(history, options, rules).BuildAsync("chat-a", "Дай ответ", CancellationToken.None);

            Assert.Single(withoutRules.Turns);
            Assert.Empty(withRules.Turns);
            Assert.Equal("input_budget", withRules.Omission!.Reason);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("MCP")]
    [InlineData("scenario")]
    public async Task Non_normal_chat_routes_report_no_conversation_context(string route)
    {
        var root = Path.Combine(Path.GetTempPath(), $"small-yuki-chat-context-isolation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "test", root, "test", 30, Directory.GetCurrentDirectory(), 16);
            var history = new InteractionHistoryStore(options);
            await history.AppendAsync("chat", "previous normal question", "previous normal answer", CancellationToken.None, chatId: "chat-a");
            var estimator = new ChatContextBudgetEstimator(options, history, new GlobalBehaviorRulesStore(options));

            var budget = await estimator.EstimateAsync("chat-a", $"next {route} request", CancellationToken.None, historyWillBeSent: false);

            Assert.False(budget.HistoryIsAutomaticallySentToModel);
            Assert.Equal(0, budget.SelectedConversationTurns);
            Assert.Equal(0, budget.SelectedConversationCharacters);
            Assert.Null(budget.ConversationOmission);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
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

            const string base64UrlAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
            var finalCharacterIndex = base64UrlAlphabet.IndexOf(attachment.Token[^1]);
            Assert.Equal(0, finalCharacterIndex & 0b11); // A canonical unpadded Base64URL value has zero unused bits.
            var nonCanonicalFinalCharacter = base64UrlAlphabet[(finalCharacterIndex & ~0b11) | 0b01];
            var nonCanonicalToken = attachment.Token[..^1] + nonCanonicalFinalCharacter;
            await Assert.ThrowsAsync<FileNotFoundException>(() => attachments.ReadPreviewAsync(nonCanonicalToken, CancellationToken.None));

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
    public async Task Mcp_launch_can_use_its_exact_executable_directory_but_not_other_external_or_linked_folders()
    {
        var root = Path.Combine(Path.GetTempPath(), "yuki-mcp-launch-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(root, "workspace");
        var runtime = Path.Combine(root, "runtime");
        var other = Path.Combine(root, "other");
        foreach (var directory in new[] { workspace, runtime, other }) Directory.CreateDirectory(directory);
        try
        {
            var executable = Path.Combine(runtime, "fixture");
            await File.WriteAllTextAsync(executable, "Configuration validation only; never executed.");
            var options = Options(workspace) with { DataPath = Path.Combine(root, "data") };
            var manager = new ApprovedMcpClientManager(options, new LocalPolicyStore(options), NullLogger<ApprovedMcpClientManager>.Instance);
            var server = new ApprovedMcpServer("fixture", executable, [], runtime, ["read"]);
            await manager.SaveConfigurationAsync(new([server]), default);
            Assert.Equal(runtime, (await manager.GetConfigurationAsync(default)).Servers.Single().WorkingDirectory);
            Assert.Equal(64, MiniAssistantTargetFingerprint.Compute(server).Length);
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SaveConfigurationAsync(new([server with { WorkingDirectory = other }]), default));
            var alias = Path.Combine(root, "runtime-link");
            Directory.CreateSymbolicLink(alias, runtime);
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SaveConfigurationAsync(new([server with { Command = Path.Combine(alias, "fixture"), WorkingDirectory = alias }]), default));
            await manager.SaveConfigurationAsync(new([server with { WorkingDirectory = workspace }]), default);
        }
        finally { Directory.Delete(root, true); }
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
    private sealed class CancellationStubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

}

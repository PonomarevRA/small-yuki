using SmallYuki.Control.Features.Chats;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace SmallYuki.Mcp.Tests;

/// <summary>Project contracts use isolated folders and captured model HTTP, with no live model or user repository access.</summary>
public sealed class WorkspaceProjectTests
{
    [Fact]
    public async Task Catalog_and_multiple_chat_owners_survive_restart_without_migrating_legacy_chats()
    {
        using var fixture = new Fixture();
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha, "Русские инструкции"), default);
        var first = await fixture.Chats.CreateAsync(null, default, project.Id);
        var second = await fixture.Chats.CreateAsync("Second", default, project.Id);
        var legacy = await fixture.Chats.CreateAsync("No project", default);
        var restored = new WorkspaceProjectCatalog(fixture.Options);
        Assert.Equal(project, Assert.Single(await restored.ListAsync(default)));
        var chats = await new ChatSessionStore(fixture.Options).ListAsync(default);
        Assert.Equal(2, chats.Count(item => item.ProjectId == project.Id));
        Assert.Null(chats.Single(item => item.Id == legacy.Id).ProjectId);
        Assert.NotEqual(first.Id, second.Id);
        var duplicate = await restored.AttachAsync(new("Different title", fixture.Alpha, "Do not overwrite preferences"), default);
        Assert.Equal(project, duplicate);
    }

    [Fact]
    public async Task Legacy_chat_json_without_project_field_is_still_readable()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.Options.DataPath);
        await File.WriteAllTextAsync(Path.Combine(fixture.Options.DataPath, "normal-chats.json"),
            """{"sessions":[{"id":"old-chat","title":"Old","createdAt":"2026-08-08T00:00:00Z","updatedAt":"2026-08-08T00:00:00Z"}]}""");
        Assert.Null(Assert.Single(await fixture.Chats.ListAsync(default)).ProjectId);
    }

    [Fact]
    public async Task Scoped_request_contains_only_its_root_preferences_agents_and_same_chat_history()
    {
        using var fixture = new Fixture();
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha, "ALPHA_PREFERENCE"), default);
        var other = await fixture.Catalog.AttachAsync(new("Bravo", fixture.Bravo), default);
        var chat = await fixture.Chats.CreateAsync(null, default, project.Id);
        var siblingChat = await fixture.Chats.CreateAsync(null, default, project.Id);
        var foreignChat = await fixture.Chats.CreateAsync(null, default, other.Id);
        await fixture.History.AppendAsync("chat", "OWN_TURN", "OWN_ANSWER", default, chatId: chat.Id);
        await fixture.History.AppendAsync("chat", "SIBLING_TURN", "SIBLING_ANSWER", default, chatId: siblingChat.Id);
        await fixture.History.AppendAsync("chat", "BRAVO_TURN", "BRAVO_ANSWER", default, chatId: foreignChat.Id);
        var turn = await fixture.Service.RunAsync(chat.Id, "Привет, что написано в README?", default);
        var prompt = Assert.Single(fixture.Handler.Prompts);
        Assert.Contains("ALPHA_SOURCE", prompt);
        Assert.Contains("ALPHA_PREFERENCE", prompt);
        Assert.Contains("ALPHA_AGENTS", prompt);
        Assert.Contains("OWN_TURN", prompt);
        Assert.DoesNotContain("SIBLING_TURN", prompt);
        Assert.DoesNotContain("BRAVO_SOURCE", prompt);
        Assert.DoesNotContain("BRAVO_TURN", prompt);
        Assert.DoesNotContain("GLOBAL_SOURCE", prompt);
        Assert.Equal(project.RootPath, turn.Project.RootPath);
        Assert.Contains("AGENTS.md", turn.Project.Files);
        Assert.Equal(chat.Id, (await fixture.History.ReadChatAsync(chat.Id, 10, default)).Last().ChatId);
    }

    [Fact]
    public async Task File_read_disabled_sends_preferences_but_neither_source_nor_agents()
    {
        using var fixture = new Fixture();
        await fixture.Policy.SaveAsync(LocalPolicy.Default with { FileReadEnabled = false }, default);
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha, "STYLE_PREFERENCE"), default);
        var snapshot = await fixture.Context.BuildAsync(project.Id, "Explain README", default);
        Assert.Empty(snapshot.Files);
        Assert.Contains("STYLE_PREFERENCE", snapshot.Data);
        Assert.DoesNotContain("ALPHA_SOURCE", snapshot.Data);
        Assert.DoesNotContain("ALPHA_AGENTS", snapshot.Data);
    }

    [SkippableFact]
    public async Task Symlink_files_cannot_pull_a_sibling_project_into_context()
    {
        Skip.If(OperatingSystem.IsWindows(), "POSIX fixture");
        using var fixture = new Fixture();
        File.CreateSymbolicLink(Path.Combine(fixture.Alpha, "foreign.md"), Path.Combine(fixture.Bravo, "README.md"));
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha), default);
        var context = await fixture.Context.BuildAsync(project.Id, "foreign README code", default);
        Assert.DoesNotContain("BRAVO_SOURCE", context.Data);
        Assert.DoesNotContain("foreign.md", context.Files);
    }

    [SkippableFact]
    public async Task Symlink_or_replaced_roots_are_rejected_before_model_work()
    {
        Skip.If(OperatingSystem.IsWindows(), "POSIX fixture");
        using var fixture = new Fixture();
        var alias = Path.Combine(fixture.Root, "alias");
        Directory.CreateSymbolicLink(alias, fixture.Alpha);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Catalog.AttachAsync(new("Alias", alias), default));
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha), default);
        var chat = await fixture.Chats.CreateAsync(null, default, project.Id);
        Directory.Move(fixture.Alpha, fixture.Alpha + "-moved");
        Directory.CreateSymbolicLink(fixture.Alpha, fixture.Bravo);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.RunAsync(chat.Id, "Привет", default));
        Assert.Empty(fixture.Handler.Prompts);
    }

    [Fact]
    public async Task Archive_blocks_new_requests_and_restore_preserves_folder_and_chat_history()
    {
        using var fixture = new Fixture();
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha), default);
        var chat = await fixture.Chats.CreateAsync(null, default, project.Id);
        await fixture.History.AppendAsync("chat", "saved", "answer", default, chatId: chat.Id);
        await fixture.Catalog.UpdateAsync(project.Id, new("Renamed", "NEW_INSTRUCTIONS", Archived: true), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.RunAsync(chat.Id, "Привет", default));
        Assert.Empty(fixture.Handler.Prompts);
        Assert.True(File.Exists(Path.Combine(fixture.Alpha, "README.md")));
        await fixture.Catalog.UpdateAsync(project.Id, new("Renamed", "NEW_INSTRUCTIONS"), default);
        var turn = await fixture.Service.RunAsync(chat.Id, "Привет", default);
        Assert.Equal("Renamed", turn.Project.Name);
        Assert.Contains("NEW_INSTRUCTIONS", Assert.Single(fixture.Handler.Prompts));
        Assert.Equal(2, (await fixture.History.ReadChatAsync(chat.Id, 10, default)).Count);
    }

    [Fact]
    public async Task A_long_answer_is_returned_and_persisted_without_the_legacy_eight_thousand_character_limit()
    {
        using var fixture = new Fixture();
        fixture.Handler.Output = new string('я', 60_000) + " END";
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha), default);
        var chat = await fixture.Chats.CreateAsync(null, default, project.Id);
        var turn = await fixture.Service.RunAsync(chat.Id, "Привет", default);
        Assert.Equal(fixture.Handler.Output, turn.Result.FinalAnswer);
        var entry = Assert.Single(await fixture.History.ReadChatAsync(chat.Id, 10, default));
        Assert.Equal(fixture.Handler.Output, entry.Output);
        Assert.False(entry.OutputTruncated);
    }

    [Fact]
    public async Task Missing_project_task_binding_does_not_fall_back_to_the_hosts_global_task_space()
    {
        using var fixture = new Fixture();
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha), default);
        var chat = await fixture.Chats.CreateAsync(null, default, project.Id);
        var result = await fixture.Service.RunAsync(chat.Id, "/tasks | Какие задачи?", default);
        Assert.Equal("needs_context", result.McpWorkflow!.Status);
        Assert.Equal("tasks_space_required", result.McpWorkflow.Error);
        Assert.Empty(fixture.Handler.Prompts);
    }

    [Fact]
    public async Task Site_plans_apply_only_inside_the_registered_root_after_explicit_confirmation()
    {
        using var fixture = new Fixture();
        await fixture.Policy.SaveAsync(LocalPolicy.Default with { FileWriteEnabled = true }, default);
        var alpha = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha), default);
        var bravo = await fixture.Catalog.AttachAsync(new("Bravo", fixture.Bravo), default);
        var plan = fixture.Plans.Propose(alpha, new("Simple page", "site", "landing"),
            [new("index.html", "<!doctype html><main>Alpha</main>"), new("styles.css", "main{color:black}"), new("app.js", "document.title='Alpha';")]);
        Assert.Equal(alpha.Id, plan.WorkspaceProjectId);
        Assert.False(Directory.Exists(Path.Combine(fixture.Alpha, "site")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Plans.ApplyAsync(bravo.Id, new(plan.ProposalId, true), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Plans.ApplyAsync(alpha.Id, new(plan.ProposalId, false), default));
        await fixture.Plans.ApplyAsync(alpha.Id, new(plan.ProposalId, true), default);
        Assert.True(File.Exists(Path.Combine(fixture.Alpha, "site/index.html")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Bravo, "site")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Global, "site")));
    }

    [Fact]
    public async Task Project_context_and_configured_answer_reserve_reduce_history_selection()
    {
        using var fixture = new Fixture();
        var chat = await fixture.Chats.CreateAsync(null, default);
        await fixture.History.AppendAsync("chat", "prior", new string('а', 4_000), default, chatId: chat.Id);
        var options = fixture.Options with { FinalResponseTokens = 4_096 };
        var builder = new ChatConversationContextBuilder(fixture.History, options, fixture.Rules);
        var ordinary = await builder.BuildAsync(chat.Id, "next", default);
        var scoped = await builder.BuildAsync(chat.Id, "next", default, new string('я', 3_000));
        Assert.Single(ordinary.Turns);
        Assert.Empty(scoped.Turns);
        Assert.Equal(4_096, scoped.ReservedCompletionTokens);
        var estimate = await new ChatContextBudgetEstimator(options, fixture.History, fixture.Rules, builder)
            .EstimateAsync(chat.Id, "next", default, selectedConversation: scoped, additionalContext: new string('я', 3_000));
        Assert.Equal(4_096, estimate.ReservedCompletionTokens);
        Assert.True(estimate.EstimatedInputTokens > 2_000);
    }

    [Fact]
    public async Task An_admitted_project_run_survives_caller_disconnect_and_persists_one_scoped_result()
    {
        using var fixture = new Fixture();
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha), default);
        var chat = await fixture.Chats.CreateAsync(null, default, project.Id);
        var runs = new TaskRunRegistry();
        var plan = NormalOrchestrationTaskRunExecutor.PendingPlan();
        Assert.True(runs.TryStart(plan, new(plan.Count, 0, plan.Count, true), out var admission));
        var context = new ChatConversationContextBuilder(fixture.History, fixture.Options, fixture.Rules);
        using var worker = new NormalOrchestrationTaskRunExecutor(runs, fixture.Orchestration, context, fixture.Chats,
            new ChatContextBudgetEstimator(fixture.Options, fixture.History, fixture.Rules, context), fixture.History,
            fixture.Policy, fixture.Options, fixture.Service);
        using var caller = new CancellationTokenSource();
        var lease = await new ChatRequestSequencer().EnterAsync(chat.Id, caller.Token);
        fixture.Handler.HoldFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await worker.StartAsync(default);
        try
        {
            Assert.True(worker.TryReserve());
            Assert.True(worker.TryEnqueue(admission.Run.Id, chat.Id, "Объясни код README, найди ошибку и предложи исправление с тестами и проверкой результата.", lease));
            await fixture.Handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            caller.Cancel();
            fixture.Handler.HoldFirst.SetResult();
            TaskRunChatArtifact? result = null;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (!runs.TryGetResult(admission.Run.Id, admission.CapabilityKey, out result)) await Task.Delay(10, deadline.Token);
            Assert.Equal(project.Id, result.WorkspaceProject!.ProjectId);
            Assert.Equal(fixture.Options.FinalResponseTokens, result.Context!.ReservedCompletionTokens);
            Assert.All(fixture.Handler.Prompts, prompt => Assert.DoesNotContain("GLOBAL_SOURCE", prompt));
            Assert.Contains(fixture.Handler.Prompts, prompt => prompt.Contains("ALPHA_SOURCE", StringComparison.Ordinal));
            Assert.Single(await fixture.History.ReadChatAsync(chat.Id, 10, default));
        }
        finally { await worker.StopAsync(default); }
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("missing")]
    [InlineData("disk-root")]
    public async Task Invalid_folder_registration_never_creates_a_directory(string kind)
    {
        using var fixture = new Fixture();
        var path = kind == "relative" ? "relative-folder" : kind == "missing" ? Path.Combine(fixture.Root, "absent") : Path.GetPathRoot(fixture.Root)!;
        if (kind == "disk-root") await Assert.ThrowsAsync<ArgumentException>(() => fixture.Catalog.AttachAsync(new("Invalid", path), default));
        else await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Catalog.AttachAsync(new("Invalid", path), default));
        Assert.Empty(await fixture.Catalog.ListAsync(default));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "absent")));
    }

    [Fact]
    public async Task Stale_preferences_cannot_overwrite_a_newer_project_update()
    {
        using var fixture = new Fixture();
        var project = await fixture.Catalog.AttachAsync(new("Alpha", fixture.Alpha, "first"), default);
        var updated = await fixture.Catalog.UpdateAsync(project.Id, new("Alpha", "newer", ExpectedUpdatedAt: project.UpdatedAt), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Catalog.UpdateAsync(project.Id,
            new("Old title", "stale", Archived:true, ExpectedUpdatedAt: project.UpdatedAt), default));
        var actual = await fixture.Catalog.OpenAsync(project.Id, default);
        Assert.Equal(updated, actual);
        Assert.Equal("newer", actual.Instructions);
    }

    [SkippableFact]
    [Trait("LiveModel", "true")]
    public async Task Local_model_answers_different_project_readmes_without_cross_project_carryover()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("SMALL_YUKI_PROJECTS_LIVE") == "true", "Explicit loopback model opt-in required.");
        using var fixture = new Fixture(live: true);
        await File.WriteAllTextAsync(Path.Combine(fixture.Alpha, "README.md"), "Контрольное число: 137.");
        await File.WriteAllTextAsync(Path.Combine(fixture.Bravo, "README.md"), "Контрольное число: 246.");
        var answers = new Dictionary<string, string>();
        foreach (var item in new[] { (Name:"Alpha", Root:fixture.Alpha, Expected:"137"), (Name:"Bravo", Root:fixture.Bravo, Expected:"246") })
        {
            var project = await fixture.Catalog.AttachAsync(new(item.Name, item.Root), default);
            var chat = await fixture.Chats.CreateAsync(null, default, project.Id);
            var turn = await fixture.Service.RunAsync(chat.Id, "Какое контрольное число указано в README? Ответь только числом.", default);
            answers[item.Name] = turn.Result.FinalAnswer.Trim();
        }
        var output = Environment.GetEnvironmentVariable("SMALL_YUKI_PROJECTS_ARTIFACTS_DIR");
        if (!string.IsNullOrWhiteSpace(output))
        {
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "project-live-model.json"), JsonSerializer.Serialize(answers));
        }
        Assert.Equal("137", answers["Alpha"]);
        Assert.Equal("246", answers["Bravo"]);
    }

    [Fact]
    public void Stage_budget_keeps_project_facts_and_whole_recent_turns_while_limiting_intermediate_artifacts()
    {
        using var fixture = new Fixture();
        var project = new WorkspaceProject(new string('a',32), "Alpha", fixture.Alpha, "", null, null, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var source = new WorkspaceProjectContext(project, "ALPHA_FACT " + new string('я', 4_500), [], [], false);
        var conversation = new ChatConversationContext([new("OLD_USER", new string('x', 6_000)),new("RECENT_USER","RECENT_ANSWER")], null, 6_000, 2_048);
        var options = fixture.Options with { WorkspaceRoot = fixture.Alpha };
        var data = WorkspaceProjectPromptBudget.Compose(new(source,conversation), options, "CURRENT_QUESTION", new string('z', 30_000), 2_048, null);
        Assert.Contains("ALPHA_FACT",data); Assert.Contains("CURRENT_QUESTION",data);
        Assert.Contains("RECENT_USER",data); Assert.Contains("RECENT_ANSWER",data);
        Assert.DoesNotContain("OLD_USER",data);
        Assert.Contains("stage-text limit",data);
        Assert.True(data.Length <= (options.ContextWindowTokens-2_048-1_200)*2);
    }

    [Fact]
    public void Stage_budget_drops_older_excerpts_before_the_latest_whole_conversation_pair()
    {
        using var fixture = new Fixture();
        var project = new WorkspaceProject(new string('a',32), "Alpha", fixture.Alpha, "", null, null, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var source = new WorkspaceProjectContext(project, new string('x', 4_000), [], [], false);
        var summary = new ChatConversationSummary("extractive/v1", "OLDER_DIGEST" + new string('d', 1_180), 3, 10_000, 0);
        var conversation = new ChatConversationContext([new("RECENT_USER", "RECENT_ANSWER" + new string('r', 4_800))], null, 6_000, 2_048, Summary: summary);
        var options = fixture.Options with { WorkspaceRoot = fixture.Alpha };
        var data = WorkspaceProjectPromptBudget.Compose(new(source,conversation), options, "CURRENT_QUESTION", "", 2_048, null);
        Assert.Contains("RECENT_USER", data);
        Assert.Contains("RECENT_ANSWER", data);
        Assert.DoesNotContain("OLDER_DIGEST", data);
        Assert.True(data.Length <= (options.ContextWindowTokens - 2_048 - 1_200) * 2);
    }

    [Fact]
    public void A_project_snapshot_cannot_be_attached_to_another_root_runtime()
    {
        using var fixture = new Fixture();
        var project = new WorkspaceProject(new string('a',32), "Alpha", fixture.Alpha, "", null, null, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var source = new WorkspaceProjectContext(project,"source",[],[],false);
        Assert.Throws<InvalidOperationException>(() => WorkspaceProjectPromptBudget.Compose(new(source,new([],null,0,2048)),
            fixture.Options, "question", "data", 512, null));
    }

    /// <summary>Owns three sibling roots, Yuki metadata and all adapter instances used by these contracts.</summary>
    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "yuki-project-" + Guid.NewGuid().ToString("N"));
        internal string Alpha => Path.Combine(Root, "alpha");
        internal string Bravo => Path.Combine(Root, "bravo");
        internal string Global => Path.Combine(Root, "global");
        internal YukiOptions Options { get; }
        internal LocalPolicyStore Policy { get; }
        internal WorkspaceProjectCatalog Catalog { get; }
        internal WorkspaceProjectContextBuilder Context { get; }
        internal WorkspaceProjectAppPlans Plans { get; }
        internal ChatSessionStore Chats { get; }
        internal InteractionHistoryStore History { get; }
        internal GlobalBehaviorRulesStore Rules { get; }
        internal CaptureHandler Handler { get; } = new();
        internal WorkspaceProjectChatService Service { get; }
        internal TaskOrchestrationService Orchestration { get; }
        private readonly HttpClient _http;

        internal Fixture(bool live = false)
        {
            foreach (var folder in new[] { Alpha, Bravo, Global }) Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(Alpha, "README.md"), "ALPHA_SOURCE");
            File.WriteAllText(Path.Combine(Alpha, "AGENTS.md"), "ALPHA_AGENTS. Do not use sibling roots.");
            File.WriteAllText(Path.Combine(Bravo, "README.md"), "BRAVO_SOURCE");
            File.WriteAllText(Path.Combine(Global, "README.md"), "GLOBAL_SOURCE");
            Options = new("http://127.0.0.1:8081/v1/", "fixture", Path.Combine(Root, "data"), "host", live ? 45 : 3, Global, 4, FinalResponseTokens: live ? 512 : 2048);
            Policy = new(Options); Catalog = new(Options); Context = new(Catalog, Options, Policy); Plans = new(Catalog, Options, Policy);
            Chats = new(Options); History = new(Options); Rules = new(Options);
            _http = live ? new HttpClient() : new HttpClient(Handler);
            _http.BaseAddress = new Uri(Options.LlamaBaseUrl);
            var llama = new LlamaServerClient(_http, Options, Rules);
            var mcp = new ApprovedMcpClientManager(Options, Policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var orchestration = new TaskOrchestrationService(llama, new WorkspaceScout(Options, new LocalFileReader(Options, Policy), Policy),
                Policy, History, new LocalYukiConfigurationReader(Options, Policy, mcp, Rules), runtimeOptions: Options);
            Orchestration = orchestration;
            var sites = new SimpleAppBuilder(new WorkspaceFileWriter(Options, Policy), Policy);
            var workflows = new McpWorkflowService(mcp, new MiniAssistantReadGrantStore(Path.Combine(Root, "grants.json")), llama, orchestration, sites, Policy, Options);
            var scenarios = new TaskScenarioChatService(new TaskScenarioRunner(llama, new TaskScenarioCatalog(Options), Options), Policy, History);
            Service = new(Catalog, Context, Plans, Options, Policy, Chats, History, Rules, llama, mcp, workflows,
                new McpWorkflowRouting(TasksSpace: "GLOBAL_SPACE_DO_NOT_USE"), scenarios);
        }

        public void Dispose() { _http.Dispose(); Directory.Delete(Root, true); }
    }

    /// <summary>Captures model-visible messages without a listening socket; output size is controlled by the test.</summary>
    private sealed class CaptureHandler : HttpMessageHandler
    {
        internal string Output { get; set; } = "Ответ по текущему проекту.";
        internal List<string> Prompts { get; } = [];
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource? HoldFirst { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var messages = payload.RootElement.EnumerateObject().Single(item => item.Name.Equals("messages", StringComparison.OrdinalIgnoreCase)).Value;
            Prompts.Add(string.Join("\n", messages.EnumerateArray().Select(item => item.GetProperty("content").GetString())));
            Started.TrySetResult();
            if (Prompts.Count == 1 && HoldFirst is not null) await HoldFirst.Task.WaitAsync(token);
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
                { choices = new[] { new { message = new { role = "assistant", content = Output }, finish_reason = "stop" } } }), Encoding.UTF8, "application/json") };
        }
    }
}

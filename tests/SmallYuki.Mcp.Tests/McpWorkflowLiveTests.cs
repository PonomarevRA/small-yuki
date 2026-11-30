using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace SmallYuki.Mcp.Tests;

[CollectionDefinition("McpWorkflowLive", DisableParallelization = true)]
public sealed class McpWorkflowLiveCollection;

/// <summary>Opt-in real local model and MCP qualification with isolated Yuki policy, config, grants and artifacts.</summary>
[Collection("McpWorkflowLive")]
[Trait("LiveModel", "true")]
public sealed class McpWorkflowLiveTests(ITestOutputHelper output)
{
    [SkippableTheory]
    [InlineData("atlas")]
    [InlineData("tasks")]
    [InlineData("design")]
    public async Task Configured_real_server_and_local_model_complete_a_bounded_workflow(string kind)
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_LIVE") == "true", "Explicit local MCP/model opt-in required.");
        Skip.If(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_CONFIG_PATH")), "Fixture refuses an inherited operator config path.");
        var root = Path.Combine(Path.GetTempPath(), "yuki-mcp-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var options = new YukiOptions("http://127.0.0.1:8081/v1/", "small-yuki-local", root, "mcp-fixture", 30, root, 16,
                FinalResponseTokens: 768, McpJsonSchemaConstraintEnabled: true);
            var policy = new LocalPolicyStore(options);
            await policy.SaveAsync(LocalPolicy.Default with { McpClientEnabled = true }, CancellationToken.None);
            var manager = new ApprovedMcpClientManager(options, policy, NullLogger<ApprovedMcpClientManager>.Instance);
            var server = Server(kind, root, home);
            Skip.IfNot(File.Exists(server.Command), "The selected local app is not installed.");
            await manager.SaveConfigurationAsync(new([server]), CancellationToken.None);
            var grantsPath = Path.Combine(root, "grants.json");
            var fingerprint = MiniAssistantTargetFingerprint.Compute(server);
            await File.WriteAllTextAsync(grantsPath, JsonSerializer.Serialize(new
            {
                schemaVersion = MiniAssistantReadGrantStore.SchemaVersion,
                grants = server.SafeAllowedTools.Select(name => new { serverId = server.Id, toolName = name, targetFingerprint = fingerprint })
            }));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(grantsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var grants = new MiniAssistantReadGrantStore(grantsPath);
            using var http = new HttpClient { BaseAddress = new Uri(options.LlamaBaseUrl), Timeout = TimeSpan.FromSeconds(40) };
            var rules = new GlobalBehaviorRulesStore(options);
            var llama = new LlamaServerClient(http, options, rules);
            var orchestration = new TaskOrchestrationService(llama,
                new WorkspaceScout(options, new LocalFileReader(options, policy), policy), policy,
                new InteractionHistoryStore(options), new LocalYukiConfigurationReader(options, policy, manager, rules), runtimeOptions: options);
            var builder = new SimpleAppBuilder(new WorkspaceFileWriter(options, policy), policy);
            IReadOnlyList<GeneratedStaticAppFile>? generated = null;
            var runner = new McpWorkflowRunner(llama, orchestration.AnswerSuppliedEvidenceAsync,
                (request, files) => { generated = files; return builder.ProposeGenerated(request, files); }, 3_200);
            var request = kind switch
            {
                "atlas" => new McpWorkflowRequest("atlas", server.Id, "Как считается MWR в PifMwrFormula? Объясни формулу и границы дат по коду.", "7ef52f52a0c7c20c", "PifMwrFormula"),
                "tasks" => new McpWorkflowRequest("tasks", server.Id, "Какой статус и цель у YUKI-4?", SpaceId: "445a0eebfecc4fef978b04613ba832c0"),
                _ => new McpWorkflowRequest("design", server.Id, "Создай простой сайт кофейни «Тихий двор»: короткое описание и кнопка Подробнее.", ProjectName: "coffee-preview")
            };
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(95));
            await using var session = new McpWorkflowReadSession(manager, grants, server.Id);
            McpWorkflowResult result;
            if (kind == "atlas")
            {
                var routing = new McpWorkflowRouting(AtlasProject: request.ProjectId);
                var lookup = McpWorkflowSelector.Select("Найди MWR в Code Atlas", routing);
                Assert.NotNull(lookup);
                Assert.Equal("MWR", lookup.Query);
                Assert.Equal("", lookup.ServerId);
                var workflow = new McpWorkflowService(manager, grants, llama, orchestration, builder, policy, options);
                result = await workflow.RunAsync(lookup, deadline.Token);
                Assert.Contains(result.Calls, call => call.ServerId == server.Id && call.ToolName == "search_nodes");
                Assert.Null(McpWorkflowSelector.Select("Что такое MWR?", routing, result.Scope));
                var ordinary = await orchestration.RunAsync("Что такое MWR?", deadline.Token);
                Assert.NotEmpty(ordinary.FinalAnswer);
                output.WriteLine(ordinary.FinalAnswer);
            }
            else
            {
                result = await runner.RunAsync(request, new TraceSession(session, kind), deadline.Token);
            }
            output.WriteLine(JsonSerializer.Serialize(result));
            var artifacts = Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_TEST_ARTIFACTS_DIR");
            if (!string.IsNullOrWhiteSpace(artifacts))
            {
                Directory.CreateDirectory(artifacts);
                await File.WriteAllTextAsync(Path.Combine(artifacts, kind + "-result.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                if (generated is not null)
                {
                    var folder = Path.Combine(artifacts, "site"); Directory.CreateDirectory(folder);
                    foreach (var file in generated) await File.WriteAllTextAsync(Path.Combine(folder, file.Path), file.Content);
                }
            }
            Assert.Equal("completed", result.Status);
            Assert.NotEmpty(result.Sources);
            Assert.All(result.Calls, call => Assert.Equal("completed", call.Status));
            Assert.InRange(result.Calls.Count, 1, 6);
            if (kind == "atlas") Assert.Contains(result.Sources, source => source.ServerId == server.Id && source.File is not null);
            if (kind == "tasks") Assert.Contains("YUKI-4", result.Answer);
            if (kind == "design")
            {
                Assert.NotNull(result.Proposal);
                Assert.Equal(3, result.Proposal.Files.Count);
                Assert.False(Directory.Exists(Path.Combine(root, "coffee-preview")));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>Captures only normalized tool evidence for opt-in local test diagnosis, never model reasoning.</summary>
    private sealed class TraceSession(IMcpWorkflowReadSession inner, string kind) : IMcpWorkflowReadSession
    {
        public Task<IReadOnlyList<ApprovedMcpTool>> ListAsync(CancellationToken token) => inner.ListAsync(token);
        public async Task<ApprovedMcpToolResult> CallAsync(string name, JsonElement arguments, CancellationToken token)
        {
            var result = await inner.CallAsync(name, arguments, token);
            var folder = Environment.GetEnvironmentVariable("SMALL_YUKI_MCP_TEST_ARTIFACTS_DIR");
            if (!string.IsNullOrWhiteSpace(folder))
            {
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, kind + "-" + name + (arguments.TryGetProperty("nodeId", out var node) ? "-" + node.GetString()!.Split('_').Last() : "") + "-evidence.json"),
                    JsonSerializer.Serialize(new { arguments, result.Content, result.Reason, result.IsTruncated }, new JsonSerializerOptions { WriteIndented = true }), token);
            }
            return result;
        }
    }

    /// <summary>Builds explicit local app profiles; no credentials or unrelated environment variables are inherited.</summary>
    private static ApprovedMcpServer Server(string kind, string root, string home)
    {
        var environment = new Dictionary<string, string> { ["HOME"] = home };
        return kind switch
        {
            "atlas" => new("configured-code-search", Path.Combine(home, "Applications/Code Atlas.app/Contents/MacOS/CodeAtlas"),
                ["-m", "atlas.agent_mcp", "--port", "8765"], root, ["search_nodes", "describe_node"],
                new Dictionary<string, string>(environment) { ["PYTHONPATH"] = Path.Combine(home, "Applications/Code Atlas.app/Contents/Frameworks") }),
            "tasks" => new("ag-tasks", Path.Combine(home, "Applications/Ag Tasks.app/Contents/MacOS/AgTasks"),
                ["--mcp"], root, ["tasks_list", "tasks_get"], environment),
            _ => new("ag-design", Path.Combine(home, "Applications/Ag Design.app/Contents/MacOS/AgDesign"),
                ["--mcp"], root, ["design_brief", "design_rule_section"], environment)
        };
    }
}

using System.Text.Json;
using static SmallYuki.Mcp.Tests.MiniAssistantFixtures;

namespace SmallYuki.Mcp.Tests;

/// <summary>Project names are resolved by catalog evidence, never by model-generated ids or prefix matching.</summary>
public sealed class AtlasProjectWorkflowTests
{
    [Theory]
    [InlineData("найди информацию про historic-portfolio. в code-atlas")]
    [InlineData("Покажи информацию о historic-portfolio в Code Atlas")]
    [InlineData("find information about historic-portfolio in code-atlas")]
    public void Natural_project_request_retains_name_and_defers_identity_resolution(string message)
    {
        var route = McpWorkflowSelector.Select(message, new());
        Assert.NotNull(route);
        Assert.Equal("atlas-project", route.Kind);
        Assert.Equal("historic-portfolio", route.ProjectName);
        Assert.Null(route.ProjectId);
    }

    [Fact]
    public void Mentioning_atlas_in_a_discussion_does_not_dispatch()
    {
        Assert.Null(McpWorkflowSelector.Select("Почему фраза найди информацию про hp в code-atlas не работает?", new()));
    }

    [Fact]
    public async Task Exact_name_resolves_before_search_and_pins_every_search_to_returned_snapshot()
    {
        var session = SessionFor("""{"projects":[{"id":"wrong","name":"historic-portfolio-calculation","snapshotId":"wrong-snapshot"},{"id":"hp-id","name":"historic-portfolio","snapshotId":"snap-hp","nodeCount":100}],"truncated":false}""");
        session.Replies.Enqueue("""{"snapshotId":"snap-hp","nodes":[{"id":"memory:note","label":"DOC_MARKER","file":"docs/agent-memory/note.a2a.yaml","line":1},{"id":"controller","label":"PortfolioController","file":"src/PortfolioController.cs","line":4}]}""");
        session.Replies.Enqueue("""{"snapshotId":"snap-hp","nodes":[{"id":"formula","label":"MwrFormula","file":"src/MwrFormula.cs","line":null}]}""");
        var result = await Runner().RunAsync(Request(), session, default);
        Assert.Equal("completed", result.Status);
        Assert.Equal(new[] { "list_projects", "search_nodes", "search_nodes" }, session.Calls.Select(c => c.Name));
        foreach (var call in session.Calls.Skip(1))
        {
            Assert.Equal("hp-id", call.Arguments.GetProperty("projectId").GetString());
            Assert.Equal("snap-hp", call.Arguments.GetProperty("snapshotId").GetString());
        }
        Assert.Contains(result.Sources, s => s.File == "src/MwrFormula.cs" && s.SnapshotId == "snap-hp");
        Assert.Contains("historic-portfolio", result.Answer);
        Assert.DoesNotContain("DOC_MARKER", result.Answer);
    }

    [Theory]
    [InlineData("{\"projects\":[],\"truncated\":false}", "atlas_project_not_found")]
    [InlineData("{\"projects\":[{\"id\":\"a\",\"name\":\"historic-portfolio\"},{\"id\":\"b\",\"name\":\"historic-portfolio\"}]}", "atlas_project_ambiguous")]
    [InlineData("{\"projects\":[{\"id\":\"a\",\"name\":\"historic-portfolio\",\"snapshotId\":\"s\"}],\"truncated\":true}", "atlas_project_catalog_incomplete")]
    [InlineData("{\"projects\":[{\"id\":\"a\",\"name\":\"historic-portfolio\",\"snapshotId\":null}]}", "atlas_project_snapshot_missing")]
    public async Task Unresolved_catalog_never_searches_or_produces_model_only_success(string catalog, string code)
    {
        var session = SessionFor(catalog);
        var result = await Runner().RunAsync(Request(), session, default);
        Assert.Equal(code, result.Error);
        Assert.NotEqual("completed", result.Status);
        Assert.Single(session.Calls);
    }

    [Fact]
    public async Task Snapshot_replacement_is_rejected()
    {
        var session = SessionFor("""{"projects":[{"id":"p","name":"historic-portfolio","snapshotId":"s"}]}""");
        session.Replies.Enqueue("""{"snapshotId":"replaced","nodes":[]}""");
        var result = await Runner().RunAsync(Request(), session, default);
        Assert.Equal("atlas_identity_mismatch", result.Error);
        Assert.Equal(2, session.Calls.Count);
    }

    [Fact]
    public async Task Unknown_project_scope_requests_clarification_without_discovery()
    {
        var session = SessionFor("{}");
        var result = await Runner().RunAsync(new("atlas-project", "atlas", "Find in Atlas"), session, default);
        Assert.Equal("needs_context", result.Status);
        Assert.Empty(session.Calls);
    }

    private static McpWorkflowRequest Request() => new("atlas-project", "atlas", "Find historic-portfolio", ProjectName: "historic-portfolio");
    private static Session SessionFor(string catalog)
    {
        var session = new Session([Tool("list_projects"), Tool("search_nodes")]);
        session.Replies.Enqueue(catalog);
        return session;
    }
    private static McpWorkflowRunner Runner() => new(new Model(), (question, evidence, _) => Task.FromResult(
        new OrchestrationResult("answer", false, [], [], evidence)));

    private static ApprovedMcpTool Tool(string name) => new("atlas", name, null, "fixture read")
        { InputSchema = JsonSerializer.SerializeToElement(new { type = "object" }) };

    /// <summary>Records only synthetic granted reads; final-answer tests receive exactly this evidence.</summary>
    private sealed class Session(IReadOnlyList<ApprovedMcpTool> tools) : IMcpWorkflowReadSession
    {
        internal Queue<string> Replies { get; } = new();
        internal List<(string Name, JsonElement Arguments)> Calls { get; } = [];
        public Task<IReadOnlyList<ApprovedMcpTool>> ListAsync(CancellationToken token) => Task.FromResult(tools);
        public Task<ApprovedMcpToolResult> CallAsync(string name, JsonElement arguments, CancellationToken token)
        {
            Calls.Add((name, arguments.Clone()));
            return Task.FromResult(new ApprovedMcpToolResult("atlas", name, false, "", false)
            {
                Reason = "completed", Content = JsonSerializer.SerializeToElement(new[] { new { type = "text", text = Replies.Dequeue() } })
            });
        }
    }
}

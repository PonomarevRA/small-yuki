using System.Text.Json;
using static SmallYuki.Mcp.Tests.MiniAssistantFixtures;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Keeps current caller intent separate from prior formula history and renders only actual source/graph identities.
/// </summary>
public sealed class AtlasCallerWorkflowTests
{
    [Fact]
    public void Exact_user_phrase_routes_to_a_new_caller_query_despite_prior_mwr_scope()
    {
        var scope = new McpWorkflowScope("code-atlas-agent", "hp", "historic-portfolio", "old", "atlas", "MWR");
        var request = McpWorkflowSelector.Select("Найди используя атлас где в historic-potfolio вызывается калькулятор", new(), scope);
        Assert.Equal("atlas-callers", request!.Kind);
        Assert.Null(request.Query);
        Assert.Equal("historic-potfolio", request.ProjectName);
        Assert.Equal("atlas-callers", McpWorkflowSelector.Select("/callers hp SomeClient", new())!.Kind);
        Assert.Null(McpWorkflowSelector.Select("Почему фраза где вызывается калькулятор в атласе неверна?", new()));
    }

    [Fact]
    public async Task Unique_typo_reads_current_http_call_sites_and_incoming_interface_callers_without_a_model_answer()
    {
        var session = new Session();
        session.Replies.Enqueue("""{"projects":[{"id":"hp","name":"historic-portfolio","snapshotId":"snap"},{"id":"other","name":"historic-portfolio-calculation","snapshotId":"other"}]}""");
        session.Replies.Enqueue("""{"snapshotId":"snap","nodes":[{"id":"proxy","label":"CalculateAsync()","file":"src/CostChangeCalculationProxy.cs","line":14,"memberFacts":{"kind":"method"}}]}""");
        session.Replies.Enqueue("""{"nodeId":"proxy","snapshotId":"snap","file":"src/CostChangeCalculationProxy.cs","line":14,"sourceProvenance":{"status":"match"},"methodFlow":{"steps":[{"kind":"call","line":17,"sourceStatement":"await client.PostAsJsonAsync(\"api/calc/v1/cost-change/prepared/calculate\", request);"}]},"calls":{"incoming":[{"relation":"dispatches_to","source":"interface","target":"proxy"}]}}""");
        session.Replies.Enqueue("""{"nodeId":"interface","snapshotId":"snap","nodes":[{"id":"caller","label":"CalculateAsync()","file":"src/CostChangePipeline.cs","line":28}],"edges":[{"source":"caller","target":"interface","relation":"calls","source_location":"L58","confidence":"INFERRED"}],"truncated":false}""");
        var result = await Runner().RunAsync(new("atlas-callers", "atlas", "where", Query: "Calculator", ProjectName: "historic-potfolio"), session, default);
        Assert.Equal("completed", result.Status);
        Assert.Contains("api/calc/v1/cost-change/prepared/calculate", result.Answer);
        Assert.Contains("CostChangePipeline.cs:58", result.Answer);
        Assert.Contains("historic-potfolio", result.Answer);
        Assert.DoesNotContain("MWR", result.Answer);
        Assert.Equal("historic-portfolio", result.Scope!.ProjectName);
        Assert.Equal(new[] { "list_projects", "search_nodes", "describe_node", "get_neighbors" }, session.Calls.Select(c => c.Name));
        Assert.All(session.Calls.Skip(1), c => Assert.Equal("snap", c.Arguments.GetProperty("snapshotId").GetString()));
        Assert.Equal("incoming", session.Calls[^1].Arguments.GetProperty("direction").GetString());
    }

    [Fact]
    public async Task Ambiguous_typo_stops_after_catalog_and_never_uses_saved_old_scope()
    {
        var session = new Session();
        session.Replies.Enqueue("""{"projects":[{"id":"a","name":"historic-portfolio","snapshotId":"a"},{"id":"b","name":"historic-potfalio","snapshotId":"b"}]}""");
        // Both names are one edit away from historic-potfolio.
        var result = await Runner().RunAsync(new("atlas-callers", "atlas", "where", "old-id", "Calculator", ProjectName: "historic-potfolio"), session, default);
        Assert.Equal("atlas_project_ambiguous", result.Error);
        Assert.Single(session.Calls);
        Assert.Empty(result.Sources);
    }

    [Fact]
    public async Task A_late_graph_failure_retains_confirmed_source_text_in_a_visible_partial_answer()
    {
        var session = new Session();
        session.Replies.Enqueue("""{"projects":[{"id":"hp","name":"historic-portfolio","snapshotId":"s"}]}""");
        session.Replies.Enqueue("""{"snapshotId":"s","nodes":[{"id":"n","label":"Calculate()","file":"src/LatestCalculator.cs","memberFacts":{"kind":"method"}}]}""");
        session.Replies.Enqueue("""{"nodeId":"n","snapshotId":"s","file":"src/LatestCalculator.cs","line":null,"methodFlow":{"steps":[{"kind":"call","line":7,"sourceStatement":"await client.SendAsync(request);"}]},"calls":{"incoming":[{"relation":"dispatches_to","source":"i"}]}}""");
        session.Replies.Enqueue("""{"nodeId":"i","snapshotId":"wrong","nodes":[],"edges":[]}""");
        var result = await Runner().RunAsync(new("atlas-callers", "atlas", "where", Query:"Calculator", ProjectName:"historic-portfolio"), session, default);
        Assert.Equal("partial", result.Status);
        Assert.Equal("atlas_identity_mismatch", result.Error);
        Assert.Contains("client.SendAsync(request)", result.Answer);
        Assert.Single(result.Sources);
    }

    private static McpWorkflowRunner Runner() => new(new Model(), (_, _, _) => throw new InvalidOperationException("Caller facts must not be replaced by a model summary."));

    /// <summary>
    /// Advertises synthetic read schemas and records dispatches; no network or external process is opened.
    /// </summary>
    private sealed class Session : IMcpWorkflowReadSession
    {
        internal Queue<string> Replies { get; } = new();
        internal List<(string Name, JsonElement Arguments)> Calls { get; } = [];
        public Task<IReadOnlyList<ApprovedMcpTool>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<ApprovedMcpTool>>(
            new[] { "list_projects", "search_nodes", "describe_node", "get_neighbors" }.Select(name => new ApprovedMcpTool("atlas", name, null, "read")
                { InputSchema = JsonSerializer.SerializeToElement(new { type = "object" }) }).ToArray());
        public Task<ApprovedMcpToolResult> CallAsync(string name, JsonElement args, CancellationToken token)
        {
            Calls.Add((name, args.Clone()));
            return Task.FromResult(new ApprovedMcpToolResult("atlas", name, false, "", false)
                { Reason = "completed", Content = JsonSerializer.SerializeToElement(new[] { new { type = "text", text = Replies.Dequeue() } }) });
        }
    }
}

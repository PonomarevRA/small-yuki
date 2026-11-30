using System.Text.Json;

namespace SmallYuki.Mcp.Tests;

public sealed class MiniAssistantSourceSelectionTests
{
    [Theory]
    [InlineData("{\"ids\":[\"S2\"]}", "stop", "completed")]
    [InlineData("{\"ids\":[\"S2\"]}", "length", "invalid_output")]
    [InlineData("{\"ids\":[\"S2\"]}", "tool_calls", "invalid_output")]
    [InlineData("{\"ids\":[\"S9\"]}", "stop", "invalid_output")]
    [InlineData("{\"ids\":[\"S2\",\"S2\"]}", "stop", "invalid_output")]
    [InlineData("{\"ids\":[\"S2\"],\"explanation\":\"extra\"}", "stop", "invalid_output")]
    [InlineData("```json\n{\"ids\":[\"S2\"]}\n```", "stop", "invalid_output")]
    public async Task AcceptsOnlyFinalInScopeIds(string text, string finish, string status)
    {
        var executor = new MiniAssistantExecutor(new Selector(text, finish));
        var result = await executor.ExecuteAsync(new("select_source_ids", "Choose the referenced record.", CandidateIds: ["S1", "S2"]), default);
        Assert.Equal(status, result.Status);
        Assert.Equal(1, result.ModelCalls);
        Assert.Equal(status == "completed" ? text : null, result.Content);
        Assert.Equal(0, result.Provenance.ConfirmedToolCalls);
    }

    [Fact]
    public async Task RejectsInvalidAllowlistAndNeverFallsBackToGeneralCompletion()
    {
        var executor = new MiniAssistantExecutor(new Selector("{\"ids\":[\"S2\"]}", "stop"));
        var duplicate = await executor.ExecuteAsync(new("select_source_ids", "packet", CandidateIds: ["S2", "S2"]), default);
        var unsupported = await new MiniAssistantExecutor(new MiniAssistantFixtures.Model())
            .ExecuteAsync(new("select_source_ids", "packet", CandidateIds: ["S2"]), default);
        Assert.Equal("invalid_candidate_ids", duplicate.Provenance.Error);
        Assert.Equal("source_selection_unavailable", unsupported.Provenance.Error);
        Assert.Equal(0, duplicate.ModelCalls);
        Assert.Equal(0, unsupported.ModelCalls);
    }

    [Fact]
    public void WireMatchesTheQualifiedRuntimeProfile()
    {
        var payload = LlamaCompletionRequest.CreateSourceSelection("alias", "packet", 192,
            MiniAssistantSourceSelection.Constraint(["S1", "S2"]));
        var json = JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.False(json.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.Equal(0, json.GetProperty("temperature").GetDouble());
        Assert.Equal(42, json.GetProperty("seed").GetInt32());
        Assert.Equal(192, json.GetProperty("max_tokens").GetInt32());
        Assert.False(json.TryGetProperty("thinking_budget_tokens", out _));
        Assert.Equal("packet", json.GetProperty("messages").EnumerateArray().Single().GetProperty("content").GetString());
        var items = json.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema")
            .GetProperty("properties").GetProperty("ids").GetProperty("items");
        Assert.Equal("S2", items.GetProperty("enum")[1].GetString());
    }

    /// <summary>Separates selection from general generation so a fallback causes an explicit test failure.</summary>
    private sealed class Selector(string content, string finish) : ILocalModelCompleter, ISourceSelectionCompleter
    {
        public Task<LlamaResult> CompleteAsync(string instruction, string data, int maxTokens, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected general generation.");

        public Task<LlamaResult> SelectSourceIdsAsync(string input, string[] candidates, int maxTokens, CancellationToken cancellationToken) =>
            Task.FromResult(new LlamaResult(content, new Usage(null, null, null), FinishReason: finish));
    }
}

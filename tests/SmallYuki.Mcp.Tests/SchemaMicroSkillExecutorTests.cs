using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Contract tests for the closed, one-call schema micro-skill path.</summary>
public sealed class SchemaMicroSkillExecutorTests
{
    public static TheoryData<string, string> ValidResponses => new()
    {
        { "summary", "{\"summary\":\"Bounded factual summary\"}" },
        { "extract", "[{\"value\":\"Save document\",\"evidence\":\"Save is mentioned in supplied evidence\",\"confidence\":\"high\"}]" },
        { "classify_issue", "{\"category\":\"bug\",\"severity\":\"high\",\"summary\":\"Save fails\",\"nextAction\":\"Inspect validation\"}" },
        { "extract_acceptance_criteria", "{\"criteria\":[{\"id\":\"AC-1\",\"text\":\"Save is available\",\"verification\":\"Click Save\"}]}" },
        { "make_test_matrix", "{\"tests\":[{\"id\":\"T-1\",\"scenario\":\"Save document\",\"given\":\"A draft\",\"when\":\"Save is clicked\",\"then\":\"The draft persists\",\"priority\":\"P0\"}]}" },
        { "normalize_changelog", "{\"entries\":[{\"type\":\"fixed\",\"text\":\"Corrected Save validation\"}]}" },
        { "review_diff_checklist", "{\"status\":\"completed\",\"findings\":[{\"severity\":\"minor\",\"file\":\"caller-owned evidence\",\"lineStart\":10,\"lineEnd\":12,\"title\":\"Bounded input is visible\",\"mechanism\":\"The supplied evidence is the bounded review input.\",\"reproduction\":[\"Supply the evidence\",\"Run review\",\"Inspect the cited fragment\"],\"evidence\":[\"Only this evidence is available.\"],\"confidence\":0.8}]}" }
    };

    [Theory]
    [MemberData(nameof(ValidResponses))]
    public async Task Valid_closed_schema_completes_after_exactly_one_model_call(string kind, string response)
    {
        var model = new StubCompleter(response);
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(Request(kind), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.NotNull(result.Output);
        Assert.Equal("schema-micro-skill/v1", result.Provenance);
        Assert.Equal(1, model.CallCount);
        Assert.Equal(kind, result.Kind);
        Assert.Single(result.Evidence);
        Assert.Contains("caller-owned evidence", model.LastData!);
        Assert.True(model.LastMaxTokens > 0);
    }

    [Fact]
    public async Task Invalid_or_extra_json_is_a_machine_readable_escalation_without_a_retry()
    {
        var model = new StubCompleter("{\"category\":\"bug\",\"severity\":\"high\",\"summary\":\"x\",\"nextAction\":\"y\",\"surprise\":true}");
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(Request("classify_issue"), CancellationToken.None);

        Assert.False(result.IsCompleted);
        Assert.Null(result.Output);
        Assert.Equal(DelegationEscalationCode.SchemaInvalid, result.EscalationCode);
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Preflight_rejection_never_calls_the_local_model()
    {
        var model = new StubCompleter("{}");
        var executor = new SchemaMicroSkillExecutor(model);
        var request = Request("deploy");

        var result = await executor.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(DelegationEscalationCode.UnsupportedKind, result.EscalationCode);
        Assert.Equal(0, model.CallCount);
    }

    [Fact]
    public async Task Truncated_model_output_is_not_parsed_or_retried()
    {
        var model = new StubCompleter("{\"category\":\"bug\"}", truncated: true);
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(Request("classify_issue"), CancellationToken.None);

        Assert.Equal(DelegationEscalationCode.SchemaInvalid, result.EscalationCode);
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Unavailable_local_model_returns_safe_structured_result_without_a_retry()
    {
        var model = new ThrowingCompleter(new HttpRequestException("PRIVATE_MODEL_ENDPOINT_FAILURE"));
        var executor = new SchemaMicroSkillExecutor(model);
        var request = new SchemaMicroSkillRequest(
            new DelegationTaskCard("summary", "Produce summary", "CALLER_PROMPT_SENTINEL", "JSON"),
            [new DelegationSnippet("private-source", 1, 1, "CALLER_SOURCE_SENTINEL")]);

        var result = await executor.ExecuteAsync(request, CancellationToken.None);

        Assert.False(result.IsCompleted);
        Assert.Null(result.Output);
        Assert.Empty(result.Evidence);
        Assert.Equal(DelegationEscalationCode.ModelUnavailable, result.EscalationCode);
        Assert.Equal("Локальная модель недоступна или не ответила в установленный срок.", result.EscalationReason);
        Assert.Equal(1, model.CallCount);
        var wire = System.Text.Json.JsonSerializer.Serialize(result);
        Assert.DoesNotContain("PRIVATE_MODEL_ENDPOINT_FAILURE", wire, StringComparison.Ordinal);
        Assert.DoesNotContain("CALLER_PROMPT_SENTINEL", wire, StringComparison.Ordinal);
        Assert.DoesNotContain("CALLER_SOURCE_SENTINEL", wire, StringComparison.Ordinal);
    }

    private static SchemaMicroSkillRequest Request(string kind) => new(
        new DelegationTaskCard(kind, "Produce a bounded result", "A supplied issue description", "The fixed JSON schema"),
        [new DelegationSnippet("caller-owned evidence", 10, 12, "Only this evidence is available.")]);

    private sealed class StubCompleter(string content, bool truncated = false) : ILocalModelCompleter
    {
        public int CallCount { get; private set; }
        public string? LastData { get; private set; }
        public int LastMaxTokens { get; private set; }

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            CallCount++;
            LastData = userData;
            LastMaxTokens = maxTokens;
            return Task.FromResult(new LlamaResult(content, new Usage(null, null, null), truncated, truncated ? "length" : "stop"));
        }
    }

    private sealed class ThrowingCompleter(Exception exception) : ILocalModelCompleter
    {
        public int CallCount { get; private set; }

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromException<LlamaResult>(exception);
        }
    }
}

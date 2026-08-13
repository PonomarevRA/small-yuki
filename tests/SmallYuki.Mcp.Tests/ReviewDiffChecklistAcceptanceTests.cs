using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Fixture acceptance tests for the evidence-only review contract. The completer is deliberately scripted: these
/// tests prove the deterministic host validation rather than relying on a live local model.
/// </summary>
public sealed class ReviewDiffChecklistAcceptanceTests
{
    [Fact]
    public async Task Concurrency_fixture_reports_a_critical_bounded_channel_deadlock_through_the_mcp_tool()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"critical","file":"Worker.cs","lineStart":24,"lineEnd":26,"title":"Producer waits before consumer starts","mechanism":"The producer awaits the 21st write into a bounded channel before Process is started, so it waits forever for a reader that cannot start.","reproduction":["Channel capacity is 20","Enqueue 21 commands before starting Process","The 21st await never completes and Process is never reached"],"evidence":["Channel.CreateBounded<Command>(20)","await Enqueue(commands[20])","await Process(channel.Reader)"],"confidence":0.98}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await YukiMcpTools.RunSchemaMicroSkill(executor, Card("concurrency"), ConcurrencySnippets(), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        var finding = Findings(result).Single();
        Assert.Equal("critical", finding.GetProperty("severity").GetString());
        Assert.Contains("21st write", finding.GetProperty("mechanism").GetString());
        Assert.Equal("Worker.cs", finding.GetProperty("file").GetString());
        Assert.Contains(finding.GetProperty("evidence").EnumerateArray().Select(item => item.GetString()), item => item == "Channel.CreateBounded<Command>(20)");
    }

    [Fact]
    public async Task Error_path_fixture_reports_claim_left_in_progress_when_deserialization_fails_before_persisting_ids()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"major","file":"ClaimProcessor.cs","lineStart":42,"lineEnd":45,"title":"Claim remains InProgress after deserialization failure","mechanism":"ClaimAsync persists InProgress, then deserialization can throw before claimed IDs are saved or a terminal status is written.","reproduction":["ClaimAsync returns a command persisted as InProgress","Payload contains invalid JSON","Deserialize throws and the command remains InProgress"],"evidence":["command.Status = Status.InProgress;","Deserialize<Payload>(command.Payload)","await SaveClaimedIdsAsync(claimedIds)"],"confidence":0.94}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card("error-paths"),
        [
            Snippet("ClaimProcessor.cs", 40, 46, "claim", "command.Status = Status.InProgress;\nawait db.SaveChangesAsync();\nvar payload = Deserialize<Payload>(command.Payload);\nawait SaveClaimedIdsAsync(claimedIds);"),
            Snippet("ClaimProcessor.cs", 60, 63, "deserialize", "static Payload Deserialize<T>(string text) => JsonSerializer.Deserialize<Payload>(text)!;"),
            Snippet("ClaimProcessor.cs", 70, 73, "claimed-id-persistence", "await claimedStore.SaveClaimedIdsAsync(claimedIds);")
        ]), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.Equal("ClaimProcessor.cs", Findings(result).Single().GetProperty("file").GetString());
        Assert.Contains("InProgress", Findings(result).Single().GetProperty("title").GetString());
    }

    [Fact]
    public async Task Counterfactual_failed_is_not_reclaimed_is_schema_invalid_without_evidence_for_a_failed_to_created_path()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"major","file":"ClaimRepository.cs","lineStart":12,"lineEnd":12,"title":"Failed is reclaimed","mechanism":"ClaimAsync can select a Failed command again.","reproduction":["A command is Failed","Run ClaimAsync","The Failed command is claimed again"],"evidence":["Where(x => x.Status == Status.Created)"],"confidence":0.76}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);
        var card = Card("data-flow") with
        {
            Review = new ReviewDiffOptions(Invariants:
            ["ClaimAsync выбирает только Status == Created", "Failed не может быть обработан повторно без явного перевода в Created"])
        };

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(card,
        [Snippet("ClaimRepository.cs", 10, 13, "claim", "return commands.Where(x => x.Status == Status.Created).ToListAsync();")]), CancellationToken.None);

        AssertSchemaInvalid(result, "invalid_invariant");
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Failed_status_literal_without_a_created_then_claim_path_is_schema_invalid_against_the_invariant()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"major","file":"ClaimRepository.cs","lineStart":12,"lineEnd":12,"title":"Failed is reclaimed","mechanism":"A Failed command can be claimed again.","reproduction":["Command is Failed","Run ClaimAsync","Command is claimed"],"evidence":["command.Status = Status.Failed;"],"confidence":0.8}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);
        var card = Card("data-flow") with { Review = new ReviewDiffOptions(Invariants: ["Failed не может быть обработан повторно без явного перевода в Created"]) };

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(card,
            [Snippet("ClaimRepository.cs", 12, 12, "claim", "command.Status = Status.Failed;")]), CancellationToken.None);

        AssertSchemaInvalid(result, "invalid_invariant");
    }

    [Fact]
    public async Task Separate_mentions_of_failed_and_created_are_schema_invalid_without_a_transition()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"major","file":"ClaimRepository.cs","lineStart":10,"lineEnd":13,"title":"Failed is reclaimed","mechanism":"A Failed command is returned to Created and ClaimAsync selects it again.","reproduction":["A command is Failed","Run ClaimAsync","The command is claimed again"],"evidence":["command.Status = Status.Failed;","Where(x => x.Status == Status.Created)"],"confidence":0.76}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);
        var card = Card("data-flow") with
        {
            Review = new ReviewDiffOptions(Invariants:
            ["ClaimAsync выбирает только Status == Created", "Failed не может быть обработан повторно без явного перевода в Created"])
        };

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(card,
        [Snippet("ClaimRepository.cs", 10, 13, "claim", "command.Status = Status.Failed;\nreturn commands.Where(x => x.Status == Status.Created).ToListAsync();")]), CancellationToken.None);

        AssertSchemaInvalid(result, "invalid_invariant");
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Ordered_failed_created_and_claim_words_are_schema_invalid_without_an_explicit_transition()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"major","file":"ClaimRepository.cs","lineStart":10,"lineEnd":14,"title":"Failed is reclaimed","mechanism":"A Failed command is returned to Created and ClaimAsync selects it again.","reproduction":["A command is Failed","Run ClaimAsync","The command is claimed again"],"evidence":["Status.Failed","Status.Created","ClaimAsync"],"confidence":0.76}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);
        var card = Card("data-flow") with
        {
            Review = new ReviewDiffOptions(Invariants:
            ["ClaimAsync выбирает только Status == Created", "Failed не может быть обработан повторно без явного перевода в Created"])
        };

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(card,
        [Snippet("ClaimRepository.cs", 10, 14, "claim", "if (command.Status == Status.Failed) return;\nvar created = commands.Where(x => x.Status == Status.Created);\nreturn await ClaimAsync(created);")]), CancellationToken.None);

        AssertSchemaInvalid(result, "invalid_invariant");
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Explicit_failed_to_created_assignment_followed_by_claim_is_retained_as_invariant_proof()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"major","file":"ClaimRepository.cs","lineStart":10,"lineEnd":13,"title":"Failed is reclaimed","mechanism":"The code explicitly returns a Failed command to Created and then ClaimAsync can select it.","reproduction":["Command is Failed","Transition returns it to Created","Run ClaimAsync"],"evidence":["command.Status = Status.Failed;","command.Status = Status.Created;","ClaimAsync(created)"],"confidence":0.9}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);
        var card = Card("data-flow") with
        {
            Review = new ReviewDiffOptions(Invariants:
            ["ClaimAsync выбирает только Status == Created", "Failed не может быть обработан повторно без явного перевода в Created"])
        };

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(card,
        [Snippet("ClaimRepository.cs", 10, 13, "claim", "command.Status = Status.Failed;\ncommand.Status = Status.Created;\nreturn await ClaimAsync(created);")]), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Single(Findings(result));
    }

    [Fact]
    public async Task Equivalent_findings_are_merged_by_file_and_mechanism_with_union_evidence_and_lowest_confidence()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"critical","file":"Worker.cs","lineStart":24,"lineEnd":24,"title":"Producer waits","mechanism":"The producer awaits the 21st write before Process starts.","reproduction":["Capacity 20","Write command 21 before Process","Writer blocks"],"evidence":["await Enqueue(commands[20])"],"confidence":0.91},{"severity":"critical","file":"Worker.cs","lineStart":25,"lineEnd":25,"title":"Consumer starts too late","mechanism":"The producer awaits the 21st write before Process starts.","reproduction":["Capacity 20","Write command 21 before Process","Writer blocks"],"evidence":["await Process(channel.Reader)"],"confidence":0.62}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card("concurrency"), ConcurrencySnippets()), CancellationToken.None);

        Assert.True(result.IsCompleted);
        var finding = Findings(result).Single();
        Assert.Equal(0.62, finding.GetProperty("confidence").GetDouble(), 2);
        Assert.Equal(2, finding.GetProperty("evidence").GetArrayLength());
    }

    [Theory]
    [InlineData("concurrency")]
    [InlineData("error-paths")]
    public async Task Required_related_context_returns_insufficient_context_without_a_model_call(string mode)
    {
        var model = new ScriptedCompleter(Completed("{" + "\"status\":\"completed\",\"findings\":[]}"));
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card(mode),
        [Snippet("Only.cs", 1, 1, "claim", "var command = await ClaimAsync();")]), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(0, model.CallCount);
        Assert.Equal("insufficient_context", result.Output!.Value.GetProperty("status").GetString());
        Assert.NotEmpty(result.Output!.Value.GetProperty("missingContext").EnumerateArray());
    }

    [Fact]
    public async Task Required_role_with_blank_content_or_invalid_range_is_insufficient_context_without_a_model_call()
    {
        var model = new ScriptedCompleter(Completed("{\"status\":\"completed\",\"findings\":[]}"));
        var executor = new SchemaMicroSkillExecutor(model);
        var snippets = ConcurrencySnippets();
        snippets[2] = Snippet("Worker.cs", 0, 0, "consumer-process", " ");

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card("concurrency"), snippets), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(0, model.CallCount);
        Assert.Equal("insufficient_context", result.Output!.Value.GetProperty("status").GetString());
        Assert.Contains("consumer Process", result.Output!.Value.GetProperty("missingContext").GetRawText());
    }

    [Fact]
    public async Task Truncated_review_context_is_insufficient_context_without_a_model_call()
    {
        var model = new ScriptedCompleter(Completed("{\"status\":\"completed\",\"findings\":[]}"));
        var executor = new SchemaMicroSkillExecutor(model);
        var snippets = ConcurrencySnippets();
        snippets[0] = Snippet("ChannelFactory.cs", 10, 10, "channel-configuration", new string('x', 12_000));
        Assert.True(DelegationContextPacker.Pack(snippets, 11_000).WasTruncated);

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card("concurrency"), snippets), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(0, model.CallCount);
        Assert.Equal("insufficient_context", result.Output!.Value.GetProperty("status").GetString());
        Assert.Contains(result.Output!.Value.GetProperty("missingContext").EnumerateArray().Select(item => item.GetString()), item => item!.Contains("без усечения", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_required_snippet_is_reported_as_insufficient_context_without_a_model_call()
    {
        var model = new ScriptedCompleter(Completed("{\"status\":\"completed\",\"findings\":[]}"));
        var executor = new SchemaMicroSkillExecutor(model);
        var snippets = ConcurrencySnippets();
        snippets[0] = new DelegationSnippet(null, 10, 10, snippets[0].Content, "channel-configuration");

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card("concurrency"), snippets), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(0, model.CallCount);
        Assert.Equal("insufficient_context", result.Output!.Value.GetProperty("status").GetString());
        Assert.Contains(result.Output!.Value.GetProperty("missingContext").EnumerateArray().Select(item => item.GetString()), item => item!.Contains("Channel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Forged_evidence_invalidates_the_whole_response_instead_of_silently_dropping_a_candidate()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"major","file":"Worker.cs","lineStart":24,"lineEnd":24,"title":"Real path","mechanism":"The producer awaits the 21st write before Process starts.","reproduction":["Capacity 20","Write 21 before Process","Writer blocks"],"evidence":["await Enqueue(commands[20])"],"confidence":0.82},{"severity":"major","file":"Worker.cs","lineStart":99,"lineEnd":99,"title":"Forged path","mechanism":"An unshown timer fails.","reproduction":["Any state","Wait","Timer fails"],"evidence":["await HiddenTimer()"],"confidence":0.77}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card("concurrency"), ConcurrencySnippets()), CancellationToken.None);

        AssertSchemaInvalid(result, "invalid_evidence");
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Evidence_from_an_unrelated_range_of_the_same_file_invalidates_the_whole_response()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"major","file":"Worker.cs","lineStart":24,"lineEnd":24,"title":"Real path","mechanism":"The producer awaits the 21st write before Process starts.","reproduction":["Capacity 20","Write 21 before Process","Writer blocks"],"evidence":["await Enqueue(commands[20])"],"confidence":0.82},{"severity":"major","file":"Worker.cs","lineStart":24,"lineEnd":24,"title":"Wrong-range citation","mechanism":"A timer fails before the writer runs.","reproduction":["Timer exists","Start writer","Timer fails"],"evidence":["await HiddenTimer()"],"confidence":0.77}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);
        var snippets = ConcurrencySnippets().Append(Snippet("Worker.cs", 90, 90, "auxiliary", "await HiddenTimer();")).ToArray();

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card("concurrency"), snippets), CancellationToken.None);

        AssertSchemaInvalid(result, "invalid_evidence");
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Cross_file_causal_evidence_is_retained_when_the_primary_source_range_is_cited()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"critical","file":"Worker.cs","lineStart":24,"lineEnd":26,"title":"Producer waits before consumer starts","mechanism":"The producer awaits the 21st write into a capacity-20 channel before Process starts.","reproduction":["Channel capacity is 20","Enqueue 21 commands before Process","The writer blocks before Process starts"],"evidence":["await Enqueue(commands[20])","Channel.CreateBounded<Command>(20)"],"confidence":0.98}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card("concurrency"), ConcurrencySnippets()), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.Equal("critical", Findings(result).Single().GetProperty("severity").GetString());
    }

    [Fact]
    public async Task Incomplete_finding_is_schema_invalid_instead_of_becoming_an_unproven_review_comment()
    {
        var model = new ScriptedCompleter(Completed("""
            {"status":"completed","findings":[{"severity":"major","file":"Worker.cs","lineStart":24,"lineEnd":24,"title":"No proof","mechanism":"The writer might block.","reproduction":["Capacity 20","Write 21","Writer blocks"],"confidence":0.5}]}
            """));
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(Card("concurrency"), ConcurrencySnippets()), CancellationToken.None);

        AssertSchemaInvalid(result, "missing_required_field");
        Assert.Equal(1, model.CallCount);
    }

    private static DelegationTaskCard Card(string mode) => new(
        "review_diff_checklist", "Review the supplied execution path", "Caller supplied snippets only", "strict review JSON", "qa",
        Review: new ReviewDiffOptions(Modes: [mode]));

    private static DelegationSnippet[] ConcurrencySnippets() =>
    [
        Snippet("ChannelFactory.cs", 10, 10, "channel-configuration", "var channel = Channel.CreateBounded<Command>(20);"),
        Snippet("Worker.cs", 20, 25, "producer-enqueue", "for (var i = 0; i < 21; i++)\n{\n    await Enqueue(commands[i]);\n}\nawait Enqueue(commands[20]);"),
        Snippet("Worker.cs", 26, 26, "consumer-process", "await Process(channel.Reader);"),
        Snippet("Worker.cs", 20, 26, "producer-consumer-wiring", "await Enqueue(commands[20]);\nawait Process(channel.Reader);")
    ];

    private static DelegationSnippet Snippet(string source, int start, int end, string role, string content) =>
        new(source, start, end, content, role);

    private static JsonElement[] Findings(SchemaMicroSkillResult result) =>
        result.Output!.Value.GetProperty("findings").EnumerateArray().Select(item => item.Clone()).ToArray();

    private static void AssertSchemaInvalid(SchemaMicroSkillResult result, string category)
    {
        Assert.False(result.IsCompleted);
        Assert.Null(result.Output);
        Assert.Equal(DelegationEscalationCode.SchemaInvalid, result.EscalationCode);
        Assert.Equal(category, result.SchemaDiagnostic!.Category);
    }

    private static string Completed(string json) => json;

    private sealed class ScriptedCompleter(string content) : ILocalModelCompleter
    {
        public int CallCount { get; private set; }

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new LlamaResult(content, new Usage(null, null, null)));
        }
    }
}

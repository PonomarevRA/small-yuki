using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Deterministic acceptance coverage for the opt-in minimal evidence-review protocol.</summary>
public sealed class MinimalEvidenceReviewAcceptanceTests
{
    [Fact]
    public async Task Missing_evidence_graph_control_is_inconclusive_without_a_model_call()
    {
        var model = new CapturingCompleter(_ => "{}");
        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(review: new ReviewDiffOptions()), CompleteConcurrencyPath()), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(0, model.CallCount);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task Missing_consumer_chunk_is_inconclusive_without_a_model_call()
    {
        var model = new CapturingCompleter(_ => "{}");
        var snippets = CompleteConcurrencyPath().Where(item => item.ContextRole != "consumer").ToArray();

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(), snippets), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(0, model.CallCount);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
        Assert.Contains(result.Output.Value.GetProperty("missingContext").EnumerateArray().Select(item => item.GetString()), item => item == "semantic chunk: consumer");
    }

    [Fact]
    public async Task More_than_twelve_atomic_chunks_uses_only_the_first_bounded_stage_without_continuation()
    {
        var model = new CapturingCompleter(_ => InconclusiveResponse());
        var snippets = StagedSnippets(13);

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(new[] { "general" }), snippets), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
        Assert.False(result.Output.Value.TryGetProperty("continuation", out _));
        Assert.Equal(12, SemanticChunkCount(model.Data.Single()));
        Assert.DoesNotContain("STAGE_13", model.Data.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Length_truncation_becomes_inconclusive_and_never_a_completed_verdict()
    {
        var model = new CapturingCompleter(_ => "not-used", truncated: true);

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(), CompleteConcurrencyPath()), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
        Assert.False(result.Output.Value.TryGetProperty("findings", out _));
    }

    [Fact]
    public async Task Model_payload_contains_the_semantic_chunk_ids_required_by_the_fact_contract()
    {
        var snippets = CompleteConcurrencyPath();
        var expectedChunkId = ChunkId(snippets[0]);
        var model = new CapturingCompleter(_ => InconclusiveResponse());

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(), snippets), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.NotNull(model.LastData);
        Assert.Contains(expectedChunkId, model.LastData!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Uncited_fact_or_graph_node_is_inconclusive_not_a_completed_no_findings_verdict()
    {
        var model = new CapturingCompleter(_ => """
            {"verdict":"no_findings","findings":[],"evidenceState":{"facts":[{"id":"F-1","chunkId":"C-does-not-exist","quote":"invented"}],"unknowns":[]},"graph":{"nodes":["F-1"],"edges":[]}}
            """);

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(), CompleteConcurrencyPath()), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
    }

    [Theory]
    [InlineData("concurrency", "consumer")]
    [InlineData("error-paths", "exception-handler")]
    [InlineData("data-flow", "mapper")]
    [InlineData("test", "mock")]
    public async Task Each_risk_gate_requires_its_complete_execution_path_without_a_model_call(string gate, string absentRole)
    {
        var model = new CapturingCompleter(_ => "{}");
        var snippets = GatePath(gate).Where(item => item.ContextRole != absentRole).ToArray();

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card([gate]), snippets), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(0, model.CallCount);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
        Assert.Contains(result.Output.Value.GetProperty("missingContext").EnumerateArray().Select(item => item.GetString()), item => item == $"semantic chunk: {absentRole}");
    }

    [Fact]
    public async Task One_atomic_method_is_transmitted_as_one_unsplit_semantic_chunk()
    {
        const string method = "async Task ProduceAsync()\n{\n  await channel.Writer.WriteAsync(command);\n  await channel.Writer.WriteAsync(next);\n}";
        var model = new CapturingCompleter(_ => InconclusiveResponse());
        var snippet = Snippet("Producer.cs", 10, 14, "producer", method);

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(["general"]), [snippet]), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        using var payload = JsonDocument.Parse(model.LastData!);
        var chunks = payload.RootElement.GetProperty("semanticChunks");
        var chunk = Assert.Single(chunks.EnumerateArray());
        Assert.Equal("Producer.cs", chunk.GetProperty("file").GetString());
        Assert.Equal(method, chunk.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Complete_concurrency_fact_graph_with_all_required_relations_is_accepted_as_no_findings()
    {
        var model = new CapturingCompleter(data => ValidNoFindings(data, "concurrency"));

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(), CompleteConcurrencyPath()), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.Equal("no_findings", result.Output!.Value.GetProperty("verdict").GetString());
        Assert.Equal(4, result.Output.Value.GetProperty("evidenceState").GetProperty("facts").GetArrayLength());
        Assert.Equal(3, result.Output.Value.GetProperty("graph").GetProperty("edges").GetArrayLength());
    }

    [Fact]
    public async Task Missing_graph_relation_or_test_gap_normalizes_to_inconclusive_instead_of_a_claim()
    {
        var incompleteGraph = new CapturingCompleter(data => ValidNoFindings(data, "concurrency", omitLastEdge: true));
        var concurrency = await new SchemaMicroSkillExecutor(incompleteGraph).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(), CompleteConcurrencyPath()), CancellationToken.None);

        var testGap = new CapturingCompleter(_ => InconclusiveResponse("test coverage for ProcessAsync"));
        var tests = await new SchemaMicroSkillExecutor(testGap).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(["test"]), GatePath("test")), CancellationToken.None);

        Assert.Equal("inconclusive", concurrency.Output!.Value.GetProperty("verdict").GetString());
        Assert.Equal("inconclusive", tests.Output!.Value.GetProperty("verdict").GetString());
        Assert.Contains("test coverage", tests.Output.Value.GetProperty("missingContext").GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("facts")]
    [InlineData("unknowns")]
    [InlineData("edges")]
    public async Task State_and_graph_limits_overflow_to_inconclusive(string overflow)
    {
        var model = new CapturingCompleter(data => OverflowResponse(data, overflow));
        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(), CompleteConcurrencyPath()), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task Equivalent_findings_are_merged_not_repeated()
    {
        var model = new CapturingCompleter(data => DuplicateFindingsResponse(data));
        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(), CompleteConcurrencyPath()), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal("findings", result.Output!.Value.GetProperty("verdict").GetString());
        Assert.Single(result.Output.Value.GetProperty("findings").EnumerateArray());
    }

    [Fact]
    public async Task No_findings_without_any_confirmed_facts_is_inconclusive()
    {
        var model = new CapturingCompleter(_ => """
            {"verdict":"no_findings","findings":[],"evidenceState":{"facts":[],"unknowns":[]},"graph":{"nodes":[],"edges":[]}}
            """);

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(["general"]), [Snippet("Only.cs", 1, 1, "producer", "await Enqueue(command);")]), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task Finding_with_fact_id_not_linked_to_the_graph_is_inconclusive()
    {
        var model = new CapturingCompleter(data => ValidFindings(data, factIds: ["F-not-in-graph"]));

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(), CompleteConcurrencyPath()), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task Arbitrary_counterfactual_without_proof_and_word_ordered_failed_created_claim_are_rejected()
    {
        const string invariant = "Failed command never returns to Created before ClaimAsync";
        var negative = new CapturingCompleter(data => ValidGeneralFinding(data, "if (command.Status == Status.Failed) return; var created = Status.Created; return ClaimAsync();"));
        var result = await new SchemaMicroSkillExecutor(negative).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(["general"], new ReviewDiffOptions(Invariants: [invariant], EvidenceGraph: new EvidenceGraphOptions(["general"]))),
                [Snippet("Claim.cs", 1, 1, "status-repository", "if (command.Status == Status.Failed) return; var created = Status.Created; return ClaimAsync();")]), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task Explicit_failed_to_created_transition_followed_by_claim_is_accepted_when_it_refutes_the_invariant()
    {
        const string source = "command.Status = Status.Failed; command.Status = Status.Created; return ClaimAsync();";
        const string invariant = "Failed command never returns to Created before ClaimAsync";
        var model = new CapturingCompleter(data => ValidGeneralFinding(data, source));
        var task = Card(["general"], new ReviewDiffOptions(Invariants: [invariant], EvidenceGraph: new EvidenceGraphOptions(["general"])));

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(task, [Snippet("Claim.cs", 1, 1, "status-repository", source)]), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal("findings", result.Output!.Value.GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task Continuation_is_opaque_bound_single_use_and_rejected_before_the_model_when_invalid()
    {
        const string source = "private source payload: await Enqueue(command);";
        var model = new CapturingCompleter(_ => InconclusiveResponse());
        var executor = new SchemaMicroSkillExecutor(model);
        var initial = Card(["general"], new ReviewDiffOptions(EvidenceGraph: new EvidenceGraphOptions(["general"], AllowContinuation: true)));
        var snippets = StagedSnippets(13, source);

        var first = await executor.ExecuteAsync(new SchemaMicroSkillRequest(initial, snippets), CancellationToken.None);
        var token = first.Output!.Value.GetProperty("continuation").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        Assert.DoesNotContain(source, token!, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret.cs", token!, StringComparison.Ordinal);

        var tampered = initial with { Review = initial.Review! with { EvidenceGraph = initial.Review.EvidenceGraph! with { Continuation = token + "x" } } };
        var tamperedResult = await executor.ExecuteAsync(new SchemaMicroSkillRequest(tampered, snippets), CancellationToken.None);
        Assert.Equal("inconclusive", tamperedResult.Output!.Value.GetProperty("verdict").GetString());
        Assert.Equal(1, model.CallCount);

        var mismatched = initial with { Input = "different closed input", Review = initial.Review! with { EvidenceGraph = initial.Review.EvidenceGraph! with { Continuation = token } } };
        var mismatchResult = await executor.ExecuteAsync(new SchemaMicroSkillRequest(mismatched, snippets), CancellationToken.None);
        Assert.Equal("inconclusive", mismatchResult.Output!.Value.GetProperty("verdict").GetString());
        Assert.Equal(1, model.CallCount);

        var secondInitial = await executor.ExecuteAsync(new SchemaMicroSkillRequest(initial, snippets), CancellationToken.None);
        var replayToken = secondInitial.Output!.Value.GetProperty("continuation").GetString();
        Assert.Equal(2, model.CallCount);
        var replay = initial with { Review = initial.Review! with { EvidenceGraph = initial.Review.EvidenceGraph! with { Continuation = replayToken } } };
        var accepted = await executor.ExecuteAsync(new SchemaMicroSkillRequest(replay, snippets), CancellationToken.None);
        Assert.Equal("inconclusive", accepted.Output!.Value.GetProperty("verdict").GetString());
        Assert.Equal(3, model.CallCount);
        Assert.False(accepted.Output.Value.TryGetProperty("continuation", out _));
        var replayed = await executor.ExecuteAsync(new SchemaMicroSkillRequest(replay, snippets), CancellationToken.None);
        Assert.Equal("inconclusive", replayed.Output!.Value.GetProperty("verdict").GetString());
        Assert.Equal(3, model.CallCount);
    }

    [Fact]
    public async Task Continuation_stages_never_exceed_four_320_token_model_calls()
    {
        var model = new CapturingCompleter(_ => InconclusiveResponse());
        var executor = new SchemaMicroSkillExecutor(model);
        var task = Card(["general"], new ReviewDiffOptions(EvidenceGraph: new EvidenceGraphOptions(["general"], AllowContinuation: true)));
        var snippets = StagedSnippets(48);
        JsonElement output = default;
        for (var call = 1; call <= 4; call++)
        {
            var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), CancellationToken.None);
            output = result.Output!.Value;
            if (call < 4)
            {
                var token = output.GetProperty("continuation").GetString();
                task = task with { Review = task.Review! with { EvidenceGraph = task.Review.EvidenceGraph! with { Continuation = token } } };
            }
        }

        Assert.Equal(4, model.CallCount);
        Assert.All(model.MaxTokens, value => Assert.Equal(320, value));
        Assert.False(output.TryGetProperty("continuation", out _));
        Assert.All(model.Data, payload => Assert.Equal(12, SemanticChunkCount(payload)));
    }

    [Fact]
    public async Task Expired_continuation_is_rejected_before_the_model()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.Parse("2026-08-13T00:00:00+00:00"));
        EvidenceReviewContinuation.ResetForTests(clock);
        try
        {
            var model = new CapturingCompleter(_ => InconclusiveResponse());
            var executor = new SchemaMicroSkillExecutor(model);
            var task = Card(["general"], new ReviewDiffOptions(EvidenceGraph: new EvidenceGraphOptions(["general"], AllowContinuation: true)));
            var snippets = StagedSnippets(13);
            var first = await executor.ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), CancellationToken.None);
            var token = first.Output!.Value.GetProperty("continuation").GetString();

            clock.Advance(TimeSpan.FromMinutes(5));
            task = task with { Review = task.Review! with { EvidenceGraph = task.Review.EvidenceGraph! with { Continuation = token } } };
            var expired = await executor.ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), CancellationToken.None);

            Assert.Equal("inconclusive", expired.Output!.Value.GetProperty("verdict").GetString());
            Assert.Equal(1, model.CallCount);
        }
        finally
        {
            EvidenceReviewContinuation.ResetForTests();
        }
    }

    [Fact]
    public async Task Evidence_metrics_are_content_free_aggregate_counts()
    {
        const string secret = "PRIVATE_SOURCE_VALUE /not/a/real/path";
        var before = EvidenceReviewMetrics.Snapshot();
        var model = new CapturingCompleter(_ => InconclusiveResponse());
        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(["general"]), [Snippet("Secret.cs", 1, 1, "producer", secret)]), CancellationToken.None);
        var after = EvidenceReviewMetrics.Snapshot();

        Assert.True(result.IsCompleted);
        Assert.Equal(before.ModelCalls + 1, after.ModelCalls);
        Assert.Equal(before.Inconclusive + 1, after.Inconclusive);
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Continuation_is_bound_to_invariants_and_rejects_an_invariant_mismatch_without_a_model_call()
    {
        var model = new CapturingCompleter(_ => InconclusiveResponse());
        var executor = new SchemaMicroSkillExecutor(model);
        var task = Card(["general"], new ReviewDiffOptions(Invariants: ["Initial invariant"], EvidenceGraph: new EvidenceGraphOptions(["general"], AllowContinuation: true)));
        var snippets = StagedSnippets(13);
        var first = await executor.ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), CancellationToken.None);
        var token = first.Output!.Value.GetProperty("continuation").GetString();

        var mismatch = task with { Review = task.Review! with { Invariants = ["Changed invariant"], EvidenceGraph = task.Review.EvidenceGraph! with { Continuation = token } } };
        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(mismatch, snippets), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal("inconclusive", result.Output!.Value.GetProperty("verdict").GetString());
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Duplicate_merge_never_returns_more_than_eight_revalidated_evidence_fragments()
    {
        var model = new CapturingCompleter(DuplicateFindingsWithTenCitationsResponse);
        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(
            new SchemaMicroSkillRequest(Card(["general"]), [Snippet("Producer.cs", 1, 1, "producer", CitationSource)]), CancellationToken.None);

        Assert.True(result.IsCompleted);
        if (result.Output!.Value.GetProperty("verdict").GetString() == "findings")
        {
            var finding = Assert.Single(result.Output.Value.GetProperty("findings").EnumerateArray());
            Assert.InRange(finding.GetProperty("evidence").GetArrayLength(), 1, 8);
        }
        else
        {
            Assert.Equal("inconclusive", result.Output.Value.GetProperty("verdict").GetString());
        }
    }

    [Fact]
    public async Task Thirteen_fragments_progress_in_two_isolated_stages_and_do_not_issue_a_terminal_token()
    {
        var model = new CapturingCompleter(_ => InconclusiveResponse());
        var task = Card(["general"], new ReviewDiffOptions(EvidenceGraph: new EvidenceGraphOptions(["general"], AllowContinuation: true)));
        var snippets = StagedSnippets(13);
        var executor = new SchemaMicroSkillExecutor(model);

        var first = await executor.ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), CancellationToken.None);
        var token = first.Output!.Value.GetProperty("continuation").GetString();
        task = task with { Review = task.Review! with { EvidenceGraph = task.Review.EvidenceGraph! with { Continuation = token } } };
        var second = await executor.ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), CancellationToken.None);

        Assert.True(first.IsCompleted);
        Assert.True(second.IsCompleted);
        Assert.Equal(2, model.CallCount);
        Assert.Equal(12, SemanticChunkCount(model.Data[0]));
        Assert.Equal(1, SemanticChunkCount(model.Data[1]));
        Assert.DoesNotContain("STAGE_13", model.Data[0], StringComparison.Ordinal);
        Assert.DoesNotContain("STAGE_1:", model.Data[1], StringComparison.Ordinal);
        Assert.False(second.Output!.Value.TryGetProperty("continuation", out _));
    }

    private static DelegationTaskCard Card(IReadOnlyList<string>? gates = null, ReviewDiffOptions? review = null) =>
        new("minimal_evidence_review", "Review bounded execution path", "Caller snippets only", "strict evidence union", "qa",
            review ?? new ReviewDiffOptions(EvidenceGraph: new EvidenceGraphOptions(RiskGates: gates ?? ["concurrency"])));

    private static DelegationSnippet[] CompleteConcurrencyPath() =>
    [
        Snippet("Entry.cs", 1, 2, "entrypoint", "await ProduceAsync();\nawait ConsumeAsync();"),
        Snippet("Producer.cs", 10, 10, "producer", "await channel.Writer.WriteAsync(command);"),
        Snippet("Consumer.cs", 20, 20, "consumer", "await ProcessAsync(channel.Reader);"),
        Snippet("Channel.cs", 5, 5, "resource", "Channel.CreateBounded<Command>(20);")
    ];

    private static DelegationSnippet Snippet(string source, int start, int end, string role, string content) =>
        new(source, start, end, content, role);

    private static DelegationSnippet[] StagedSnippets(int count, string? firstContent = null) =>
        Enumerable.Range(1, count)
            .Select(index => Snippet($"Stage{index}.cs", index, index, "producer", index == 1 && firstContent is not null ? firstContent : $"STAGE_{index}: await Enqueue({index});"))
            .ToArray();

    private static int SemanticChunkCount(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.GetProperty("semanticChunks").GetArrayLength();
    }

    private static string ChunkId(DelegationSnippet snippet)
    {
        var content = snippet.Content!.Replace("\r\n", "\n", StringComparison.Ordinal);
        var identity = $"{snippet.Source!.Trim()}|{snippet.StartLine}|{snippet.EndLine}|{content}";
        return "C-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant()[..12];
    }

    private static DelegationSnippet[] GatePath(string gate) => gate switch
    {
        "concurrency" => CompleteConcurrencyPath(),
        "error-paths" =>
        [
            Snippet("Entry.cs", 1, 1, "entrypoint", "await ProcessAsync();"),
            Snippet("Handler.cs", 2, 2, "exception-handler", "catch (Exception) { await UpdateFailedAsync(); }"),
            Snippet("Repository.cs", 3, 3, "status-repository", "await UpdateStatusAsync(command, Failed);")
        ],
        "data-flow" =>
        [
            Snippet("Producer.cs", 1, 1, "producer", "await queue.WriteAsync(value);"),
            Snippet("Consumer.cs", 2, 2, "consumer", "var value = await queue.ReadAsync();"),
            Snippet("Mapper.cs", 3, 3, "mapper", "var entity = Map(value);"),
            Snippet("Store.cs", 4, 4, "persistence", "await SaveAsync(entity);")
        ],
        "test" =>
        [
            Snippet("WorkerTests.cs", 1, 1, "test", "await worker.ProcessAsync();"),
            Snippet("WorkerTests.cs", 2, 2, "mock", "queue.Verify();")
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(gate))
    };

    private static string InconclusiveResponse(string requirement = "need a consumer") =>
        JsonSerializer.Serialize(new { verdict = "inconclusive", missingContext = new[] { requirement }, evidenceState = new { facts = Array.Empty<object>(), unknowns = new[] { new { id = "U-1", requirement } } } });

    private static string ValidNoFindings(string data, string gate, bool omitLastEdge = false)
    {
        var chunks = ChunksByRole(data);
        var facts = chunks.Select((item, index) => new { id = $"F-{index + 1}", chunkId = item.Id, quote = item.Content }).ToArray();
        var factForRole = facts.Zip(chunks, (fact, chunk) => (fact.id, chunk.Role)).ToDictionary(item => item.Role, item => item.id, StringComparer.Ordinal);
        var edges = gate == "concurrency"
            ? new[]
            {
                new { fromFactId = factForRole["entrypoint"], toFactId = factForRole["producer"], relation = "calls" },
                new { fromFactId = factForRole["producer"], toFactId = factForRole["consumer"], relation = "feeds" },
                new { fromFactId = factForRole["resource"], toFactId = factForRole["producer"], relation = "blocks" }
            }
            : Array.Empty<object>();
        return JsonSerializer.Serialize(new
        {
            verdict = "no_findings",
            findings = Array.Empty<object>(),
            evidenceState = new { facts, unknowns = Array.Empty<object>() },
            graph = new { nodes = facts.Select(item => item.id).ToArray(), edges = omitLastEdge ? edges.Take(edges.Length - 1).ToArray() : edges }
        });
    }

    private static string OverflowResponse(string data, string overflow)
    {
        var chunks = ChunksByRole(data);
        var primary = chunks[0];
        var facts = Enumerable.Range(1, overflow == "facts" ? 13 : 1).Select(index => new { id = $"F-{index}", chunkId = primary.Id, quote = primary.Content }).ToArray();
        var unknowns = Enumerable.Range(1, overflow == "unknowns" ? 4 : 0).Select(index => new { id = $"U-{index}", requirement = "unknown" }).ToArray();
        var edges = Enumerable.Range(1, overflow == "edges" ? 17 : 0).Select(_ => new { fromFactId = facts[0].id, toFactId = facts[0].id, relation = "calls" }).ToArray();
        return JsonSerializer.Serialize(new { verdict = "no_findings", findings = Array.Empty<object>(), evidenceState = new { facts, unknowns }, graph = new { nodes = facts.Select(item => item.id).ToArray(), edges } });
    }

    private static string DuplicateFindingsResponse(string data)
    {
        var chunks = ChunksByRole(data);
        var facts = chunks.Select((item, index) => new { id = $"F-{index + 1}", chunkId = item.Id, quote = item.Content }).ToArray();
        var producer = chunks.Single(item => item.Role == "producer");
        var producerFact = facts[Array.IndexOf(chunks, producer)];
        object Finding(string title, double confidence) => new
        {
            severity = "major", file = producer.File, lineStart = producer.StartLine, lineEnd = producer.EndLine, title,
            mechanism = "Producer writes before consumer is scheduled.", impact = "The producer can block.",
            reproduction = new[] { "Capacity is bounded", "Start producer", "Consumer has not started" },
            evidence = new[] { producer.Content }, factIds = new[] { producerFact.id }, confidence
        };
        return JsonSerializer.Serialize(new
        {
            verdict = "findings", findings = new[] { Finding("First", 0.9), Finding("Repeated", 0.5) },
            evidenceState = new { facts, unknowns = Array.Empty<object>() },
            graph = new { nodes = facts.Select(item => item.id).ToArray(), edges = new[]
            {
                new { fromFactId = facts[0].id, toFactId = facts[1].id, relation = "calls" },
                new { fromFactId = facts[1].id, toFactId = facts[2].id, relation = "feeds" },
                new { fromFactId = facts[3].id, toFactId = facts[1].id, relation = "blocks" }
            } }
        });
    }

    private static string ValidFindings(string data, IReadOnlyList<string>? factIds = null)
    {
        var chunks = ChunksByRole(data);
        var facts = chunks.Select((item, index) => new { id = $"F-{index + 1}", chunkId = item.Id, quote = item.Content }).ToArray();
        var producer = chunks.Single(item => item.Role == "producer");
        var producerFact = facts[Array.IndexOf(chunks, producer)];
        return JsonSerializer.Serialize(new
        {
            verdict = "findings",
            findings = new[]
            {
                new
                {
                    severity = "major", file = producer.File, lineStart = producer.StartLine, lineEnd = producer.EndLine,
                    title = "Producer can block", mechanism = "Producer writes before consumer is scheduled.", impact = "The producer can block.",
                    reproduction = new[] { "Capacity is bounded", "Start producer", "Consumer has not started" },
                    evidence = new[] { producer.Content }, factIds = factIds ?? new[] { producerFact.id }, confidence = 0.9
                }
            },
            evidenceState = new { facts, unknowns = Array.Empty<object>() },
            graph = new
            {
                nodes = facts.Select(item => item.id).ToArray(),
                edges = new[]
                {
                    new { fromFactId = facts[0].id, toFactId = facts[1].id, relation = "calls" },
                    new { fromFactId = facts[1].id, toFactId = facts[2].id, relation = "feeds" },
                    new { fromFactId = facts[3].id, toFactId = facts[1].id, relation = "blocks" }
                }
            }
        });
    }

    private const string CitationSource = "await Enqueue(command); alpha bravo charlie delta echo foxtrot golf hotel india juliet";

    private static string DuplicateFindingsWithTenCitationsResponse(string data)
    {
        var chunk = Assert.Single(ChunksByRole(data));
        object Finding(string title, string[] evidence, double confidence) => new
        {
            severity = "major", file = chunk.File, lineStart = chunk.StartLine, lineEnd = chunk.EndLine, title,
            mechanism = "Producer writes before consumer is scheduled.", impact = "The producer can block.",
            reproduction = new[] { "Capacity is bounded", "Start producer", "Consumer has not started" }, evidence, factIds = new[] { "F-1" }, confidence
        };
        return JsonSerializer.Serialize(new
        {
            verdict = "findings",
            findings = new[]
            {
                Finding("First", ["await", "Enqueue", "alpha", "bravo", "charlie"], 0.9),
                Finding("Repeated", ["delta", "echo", "foxtrot", "golf", "hotel"], 0.5)
            },
            evidenceState = new { facts = new[] { new { id = "F-1", chunkId = chunk.Id, quote = CitationSource } }, unknowns = Array.Empty<object>() },
            graph = new { nodes = new[] { "F-1" }, edges = new[] { new { fromFactId = "F-1", toFactId = "F-1", relation = "calls" } } }
        });
    }

    private static string ValidGeneralFinding(string data, string source)
    {
        var chunk = Assert.Single(ChunksByRole(data));
        return JsonSerializer.Serialize(new
        {
            verdict = "findings",
            findings = new[]
            {
                new
                {
                    severity = "major", file = chunk.File, lineStart = chunk.StartLine, lineEnd = chunk.EndLine,
                    title = "Failed command is reclaimed", mechanism = "Failed returns to Created before ClaimAsync.", impact = "A terminal command can be processed again.",
                    reproduction = new[] { "Command is Failed", "Run transition", "Run ClaimAsync" }, evidence = new[] { source }, factIds = new[] { "F-1" }, confidence = 0.9
                }
            },
            evidenceState = new { facts = new[] { new { id = "F-1", chunkId = chunk.Id, quote = source } }, unknowns = Array.Empty<object>() },
            graph = new { nodes = new[] { "F-1" }, edges = new[] { new { fromFactId = "F-1", toFactId = "F-1", relation = "transitions" } } }
        });
    }

    private static Chunk[] ChunksByRole(string data)
    {
        using var document = JsonDocument.Parse(data);
        return document.RootElement.GetProperty("semanticChunks").EnumerateArray()
            .Select(item => new Chunk(
                item.GetProperty("Id").GetString()!, item.GetProperty("file").GetString()!,
                item.GetProperty("StartLine").GetInt32(), item.GetProperty("EndLine").GetInt32(),
                item.GetProperty("Role").GetString()!, item.GetProperty("content").GetString()!))
            .ToArray();
    }

    private sealed record Chunk(string Id, string File, int StartLine, int EndLine, string Role, string Content);

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan value) => _now = _now.Add(value);
    }

    private sealed class CapturingCompleter(Func<string, string> respond, bool truncated = false) : ILocalModelCompleter
    {
        public int CallCount { get; private set; }
        public string? LastData { get; private set; }
        public List<int> MaxTokens { get; } = [];
        public List<string> Data { get; } = [];

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            CallCount++;
            LastData = userData;
            Data.Add(userData);
            MaxTokens.Add(maxTokens);
            return Task.FromResult(new LlamaResult(respond(userData), new Usage(null, null, null), truncated, truncated ? "length" : "stop"));
        }
    }
}

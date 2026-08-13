using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Deterministic acceptance coverage for the opt-in, two-stage large-diff review protocol. These vectors use only
/// caller-owned atomic snippets; no fixture represents MR !726, whose redacted source and raw response are absent.
/// </summary>
public sealed class ReviewDiffChecklistStagedAcceptanceTests
{
    [Fact]
    public async Task Atomic_chunks_keep_original_sources_and_ranges_across_bounded_candidate_batches()
    {
        var model = new SequencedCompleter(
            Candidates("C1", "Worker.cs", 10, 10, "await Enqueue(first);"),
            Candidates("C5", "Worker.cs", 50, 50, "await Enqueue(last);"),
            Completed("Worker.cs", 10, 10, "Candidate path", "The producer awaits the first shown operation.", "await Enqueue(first);"));
        var snippets = new[]
        {
            Snippet("Worker.cs", 10, "await Enqueue(first);"),
            Snippet("Worker.cs", 20, "await Enqueue(second);"),
            Snippet("Worker.cs", 30, "await Enqueue(third);"),
            Snippet("Worker.cs", 40, "await Enqueue(fourth);"),
            Snippet("Worker.cs", 50, "await Enqueue(last);")
        };

        var result = await ExecuteAsync(model, snippets);

        Assert.True(result.IsCompleted);
        Assert.Equal(3, model.CallCount);
        Assert.Equal("completed", result.Output!.Value.GetProperty("status").GetString());
        Assert.Equal(new[] { 4, 1 }, CandidateChunkCounts(model.Data));
        Assert.Contains("Worker.cs", model.Data[0], StringComparison.Ordinal);
        Assert.Contains("\"startLine\":10", model.Data[0], StringComparison.Ordinal);
        Assert.DoesNotContain("NOT_CALLER_OWNED", string.Concat(model.Data), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cross_batch_related_atomic_fragments_are_manifested_and_revalidated_before_verifier()
    {
        var candidate = """
            {"candidates":[{"chunkId":"C1","file":"Worker.cs","lineStart":10,"lineEnd":10,"title":"Cross batch path","mechanism":"The producer waits before its linked consumer path runs.","relatedChunkIds":["C2","C3","C4","C5"],"evidence":["await Enqueue(first);"]}]}
            """;
        var model = new SequencedCompleter(
            candidate,
            "{" + "\"candidates\":[]}",
            Completed("Worker.cs", 10, 10, "Cross batch path", "The producer waits before its linked consumer path runs.", "await Enqueue(first);"));
        var task = Card("concurrency");
        var snippets = new[]
        {
            new DelegationSnippet("Worker.cs", 10, 10, "await Enqueue(first);", "producer-enqueue"),
            new DelegationSnippet("Worker.cs", 20, 20, "var channel = Channel.CreateBounded<Command>(20);", "channel-configuration"),
            new DelegationSnippet("Worker.cs", 30, 30, "await Process(reader);", "consumer-process"),
            new DelegationSnippet("Worker.cs", 40, 40, "await Enqueue(first);", "producer-consumer-wiring"),
            new DelegationSnippet("Worker.cs", 50, 50, "await Process(reader);", "auxiliary")
        };

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(new SchemaMicroSkillRequest(task, snippets), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(3, model.CallCount);
        Assert.Contains("\"id\":\"C5\"", model.Data[^1], StringComparison.Ordinal);
        Assert.Contains("await Process(reader);", model.Data[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_required_execution_relation_is_insufficient_context_without_a_model_call()
    {
        var model = new SequencedCompleter(Array.Empty<string>());
        var task = Card("concurrency");

        var result = await new SchemaMicroSkillExecutor(model).ExecuteAsync(new SchemaMicroSkillRequest(task,
            [new DelegationSnippet("Producer.cs", 1, 1, "await channel.Writer.WriteAsync(command);", "producer-enqueue")]), CancellationToken.None);

        Assert.True(result.IsCompleted);
        Assert.Equal(0, model.CallCount);
        Assert.Equal("insufficient_context", result.Output!.Value.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Oversized_or_invalid_atomic_input_is_insufficient_context_without_a_model_call()
    {
        var tooMany = Enumerable.Range(1, 13).Select(index => Snippet("Worker.cs", index, $"await Enqueue({index});")).ToArray();
        var oversized = new[] { Snippet("Worker.cs", 1, new string('x', 2_401)) };

        foreach (var snippets in new[] { tooMany, oversized })
        {
            var model = new SequencedCompleter(Array.Empty<string>());
            var result = await ExecuteAsync(model, snippets);

            Assert.True(result.IsCompleted);
            Assert.Equal(0, model.CallCount);
            Assert.Equal("insufficient_context", result.Output!.Value.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task Candidate_literal_outside_its_own_atomic_chunk_is_schema_invalid_without_verifier_call()
    {
        var model = new SequencedCompleter(Candidates("C1", "Worker.cs", 10, 10, "await Enqueue(second);"));

        var result = await ExecuteAsync(model, [
            Snippet("Worker.cs", 10, "await Enqueue(first);"),
            Snippet("Worker.cs", 20, "await Enqueue(second);")]);

        AssertSchemaInvalid(result);
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Candidate_with_unknown_related_chunk_is_schema_invalid_without_verifier_call()
    {
        var model = new SequencedCompleter("""
            {"candidates":[{"chunkId":"C1","file":"Worker.cs","lineStart":10,"lineEnd":10,"title":"Candidate path","mechanism":"The producer awaits the shown operation.","relatedChunkIds":["C-not-present"],"evidence":["await Enqueue(first);"]}]}
            """);

        var result = await ExecuteAsync(model, [Snippet("Worker.cs", 10, "await Enqueue(first);")]);

        AssertSchemaInvalid(result);
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Verifier_finding_without_matching_candidate_is_not_returned_as_a_new_finding()
    {
        var model = new SequencedCompleter(
            Candidates("C1", "Worker.cs", 10, 10, "await Enqueue(first);"),
            Completed("Worker.cs", 10, 10, "Different candidate", "A distinct mechanism should never escape the candidate set.", "await Enqueue(first);"));

        var result = await ExecuteAsync(model, [Snippet("Worker.cs", 10, "await Enqueue(first);")]);

        Assert.True(result.IsCompleted);
        Assert.Empty(result.Output!.Value.GetProperty("findings").EnumerateArray());
        Assert.Equal(2, model.CallCount);
    }

    [Fact]
    public async Task Matching_duplicate_findings_are_deduplicated_by_file_and_normalized_mechanism()
    {
        var candidate = Candidates("C1", "Worker.cs", 10, 10, "await Enqueue(first);");
        var final = """
            {"status":"completed","findings":[
            {"severity":"major","file":"Worker.cs","lineStart":10,"lineEnd":10,"title":"Candidate path","mechanism":"The producer awaits the shown operation.","reproduction":["Prepare command","Run producer","Observe wait"],"evidence":["await Enqueue(first);"],"confidence":0.8},
            {"severity":"major","file":"Worker.cs","lineStart":10,"lineEnd":10,"title":"Duplicate","mechanism":"The  producer awaits the shown operation.","reproduction":["Prepare command","Run producer","Observe wait"],"evidence":["await Enqueue(first);"],"confidence":0.6}]}
            """;
        var model = new SequencedCompleter(candidate, final);

        var result = await ExecuteAsync(model, [Snippet("Worker.cs", 10, "await Enqueue(first);")]);

        Assert.True(result.IsCompleted);
        Assert.Single(result.Output!.Value.GetProperty("findings").EnumerateArray());
    }

    [Fact]
    public async Task Candidate_or_verifier_truncation_fails_closed_as_schema_invalid_without_retry()
    {
        var candidateTruncated = SequencedCompleter.WithResults(new LlamaResult("{\"candidates\":[]}", new Usage(null, null, null), true, "length"));
        var candidate = await ExecuteAsync(candidateTruncated, [Snippet("Worker.cs", 10, "await Enqueue(first);")]);
        AssertSchemaInvalid(candidate);
        Assert.Equal(1, candidateTruncated.CallCount);

        var verifierTruncated = SequencedCompleter.WithResults(
            new LlamaResult(Candidates("C1", "Worker.cs", 10, 10, "await Enqueue(first);"), new Usage(null, null, null)),
            new LlamaResult("{\"status\":\"completed\"}", new Usage(null, null, null), true, "length"));
        var verifier = await ExecuteAsync(verifierTruncated, [Snippet("Worker.cs", 10, "await Enqueue(first);")]);
        AssertSchemaInvalid(verifier);
        Assert.Equal(2, verifierTruncated.CallCount);
    }

    private static async Task<SchemaMicroSkillResult> ExecuteAsync(SequencedCompleter model, IReadOnlyList<DelegationSnippet> snippets) =>
        await new SchemaMicroSkillExecutor(model).ExecuteAsync(new SchemaMicroSkillRequest(Card("general"), snippets), CancellationToken.None);

    private static DelegationTaskCard Card(string mode) => new(
        "review_diff_checklist_staged", "Review the supplied atomic diff", "Caller supplied snippets only", "strict staged review JSON", "qa",
        new ReviewDiffOptions(Modes: [mode]));

    private static DelegationSnippet Snippet(string source, int line, string content) => new(source, line, line, content, "producer-enqueue");

    private static string Candidates(string chunkId, string file, int start, int end, string evidence) =>
        $$"""{"candidates":[{"chunkId":"{{chunkId}}","file":"{{file}}","lineStart":{{start}},"lineEnd":{{end}},"title":"Candidate path","mechanism":"The producer awaits the shown operation.","relatedChunkIds":[],"evidence":["{{evidence}}"]}]}""";

    private static string Completed(string file, int start, int end, string title, string mechanism, string evidence) =>
        $$"""{"status":"completed","findings":[{"severity":"major","file":"{{file}}","lineStart":{{start}},"lineEnd":{{end}},"title":"{{title}}","mechanism":"{{mechanism}}","reproduction":["Prepare command","Run producer","Observe wait"],"evidence":["{{evidence}}"],"confidence":0.8}]}""";

    private static int[] CandidateChunkCounts(IReadOnlyList<string> payloads) => payloads
        .Where(payload => payload.Contains("candidate", StringComparison.OrdinalIgnoreCase))
        .Select(payload =>
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.GetProperty("chunks").GetArrayLength();
        }).ToArray();

    private static void AssertSchemaInvalid(SchemaMicroSkillResult result)
    {
        Assert.False(result.IsCompleted);
        Assert.Null(result.Output);
        Assert.Equal(DelegationEscalationCode.SchemaInvalid, result.EscalationCode);
        Assert.NotNull(result.SchemaDiagnostic);
    }

    private sealed class SequencedCompleter : ILocalModelCompleter
    {
        private readonly Queue<LlamaResult> _responses;

        public SequencedCompleter(params string[] responses) => _responses = new(responses.Select(response => new LlamaResult(response, new Usage(null, null, null))));
        private SequencedCompleter(IEnumerable<LlamaResult> responses) => _responses = new(responses);
        public static SequencedCompleter WithResults(params LlamaResult[] responses) => new((IEnumerable<LlamaResult>)responses);

        public int CallCount { get; private set; }
        public List<string> Data { get; } = [];

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            CallCount++;
            Data.Add(userData);
            return Task.FromResult(_responses.Dequeue());
        }
    }
}

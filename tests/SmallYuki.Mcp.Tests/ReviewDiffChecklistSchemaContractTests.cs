using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>
/// Contract vectors for the short, one-pass review path.  The raw model responses are deliberately kept inside
/// scripted test doubles: production diagnostics may retain only a category, JSON pointer, format id and hash.
/// </summary>
public sealed class ReviewDiffChecklistSchemaContractTests
{
    [Fact]
    public async Task Valid_raw_json_completes_after_one_call_with_no_schema_diagnostic()
    {
        var model = new ScriptedCompleter(ValidResponse());

        var result = await ExecuteAsync(model);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.Equal("completed", result.Output!.Value.GetProperty("status").GetString());
        Assert.Null(result.SchemaDiagnostic);
    }

    [Fact]
    public async Task Single_json_fence_is_unwrapped_deterministically_without_a_retry()
    {
        var raw = "```json\n" + ValidResponse() + "\n```";
        var model = new ScriptedCompleter(raw);

        var result = await ExecuteAsync(model);

        Assert.True(result.IsCompleted);
        Assert.Equal(1, model.CallCount);
        Assert.Equal("completed", result.Output!.Value.GetProperty("status").GetString());
        Assert.Null(result.SchemaDiagnostic);
    }

    [Theory]
    [InlineData("Here is the JSON:\n```json\n{\"status\":\"completed\",\"findings\":[]}\n```")]
    [InlineData("```json\n{\"status\":\"completed\",\"findings\":[]}\n```\n```json\n{}\n```")]
    public async Task Prose_or_multiple_fences_are_schema_invalid_without_content_repair(string raw)
    {
        var model = new ScriptedCompleter(raw);

        var result = await ExecuteAsync(model);

        AssertSchemaInvalid(result, raw, "invalid_json", "$");
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Truncated_response_is_schema_invalid_without_a_retry()
    {
        const string raw = "{\"status\":\"completed\"}";
        var model = new ScriptedCompleter(raw, truncated: true);

        var result = await ExecuteAsync(model);

        AssertSchemaInvalid(result, raw, "truncated_response", "$");
        Assert.Equal(1, model.CallCount);
    }

    [Theory]
    [MemberData(nameof(InvalidVectors))]
    public async Task Schema_vectors_report_safe_category_path_and_hash(string raw, string category, string fieldPath)
    {
        var model = new ScriptedCompleter(raw);

        var result = await ExecuteAsync(model);

        AssertSchemaInvalid(result, raw, category, fieldPath);
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task Schema_diagnostic_never_exposes_raw_fixture_prompt_or_source()
    {
        const string source = "PRIVATE_SOURCE_PATH/ClaimProcessor.cs";
        const string prompt = "PRIVATE_PROMPT_MARKER_927";
        const string raw = "PRIVATE_RAW_MODEL_OUTPUT_165";
        var task = Card() with { Input = prompt };
        var model = new ScriptedCompleter(raw);
        var executor = new SchemaMicroSkillExecutor(model);

        var result = await executor.ExecuteAsync(new SchemaMicroSkillRequest(task,
            [new DelegationSnippet(source, 4, 4, "await ClaimAsync();", "claim")]), CancellationToken.None);

        AssertSchemaInvalid(result, raw, "invalid_json", "$");
        // Evidence references are part of the established review result; the new diagnostic itself must be safe.
        var serialized = JsonSerializer.Serialize(result.SchemaDiagnostic);
        Assert.DoesNotContain(source, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(prompt, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(raw, serialized, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, string> InvalidVectors => new()
    {
        { "{\"status\":", "invalid_json", "$" },
        { "[]", "unexpected_root", "$" },
        { "{\"status\":\"completed\",\"findings\":[{\"severity\":\"major\"}]}", "missing_required_field", "/findings/0/file" },
        { FindingJson(severity: "urgent"), "invalid_enum", "/findings/0/severity" },
        { FindingJson(lineStart: 0), "invalid_range", "/findings/0/lineStart" },
        { FindingJson(extra: "\"surprise\":true"), "unexpected_field", "/findings/0/surprise" },
        { FindingJson(evidence: "[\"not supplied\"]"), "invalid_evidence", "/findings/0/evidence" }
    };

    private static async Task<SchemaMicroSkillResult> ExecuteAsync(ScriptedCompleter model) =>
        await new SchemaMicroSkillExecutor(model).ExecuteAsync(new SchemaMicroSkillRequest(Card(), Snippets()), CancellationToken.None);

    private static DelegationTaskCard Card() => new(
        "review_diff_checklist", "Review the supplied path", "Explicit caller-owned snippets", "strict review JSON", "qa",
        new ReviewDiffOptions(Modes: ["general"]));

    private static DelegationSnippet[] Snippets() =>
    [new("Worker.cs", 10, 12, "await Enqueue(command);", "producer-enqueue")];

    private static string ValidResponse() => FindingJson();

    private static string FindingJson(string severity = "major", int lineStart = 10, string? evidence = null, string? extra = null) =>
        "{\"status\":\"completed\",\"findings\":[{" +
        $"\"severity\":\"{severity}\",\"file\":\"Worker.cs\",\"lineStart\":{lineStart},\"lineEnd\":12," +
        "\"title\":\"Producer path\",\"mechanism\":\"The caller-owned producer waits on the shown operation.\"," +
        "\"reproduction\":[\"Prepare command\",\"Run producer\",\"Observe operation\"]," +
        $"\"evidence\":{evidence ?? "[\"await Enqueue(command);\"]"},\"confidence\":0.8" +
        (extra is null ? string.Empty : "," + extra) + "}]}";

    private static void AssertSchemaInvalid(SchemaMicroSkillResult result, string raw, string category, string path)
    {
        Assert.False(result.IsCompleted);
        Assert.Null(result.Output);
        Assert.Equal(DelegationEscalationCode.SchemaInvalid, result.EscalationCode);
        var diagnostic = Assert.IsType<ReviewSchemaDiagnostic>(result.SchemaDiagnostic);
        Assert.Equal("schema_invalid", diagnostic.Status);
        Assert.Equal("review-result/v2", diagnostic.FormatId);
        Assert.Equal(category, diagnostic.Category);
        Assert.Equal(path, diagnostic.FieldPath);
        Assert.Equal(Sha256(raw), diagnostic.ResponseSha256);
        Assert.Matches("^[0-9a-f]{64}$", diagnostic.ResponseSha256);
    }

    private static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private sealed class ScriptedCompleter(string response, bool truncated = false) : ILocalModelCompleter
    {
        public int CallCount { get; private set; }

        public Task<LlamaResult> CompleteAsync(string systemInstruction, string userData, int maxTokens, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new LlamaResult(response, new Usage(null, null, null), truncated, truncated ? "length" : "stop"));
        }
    }
}

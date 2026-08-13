using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;

namespace SmallYuki.Mcp;

/// <summary>
/// Deterministic boundary for the evidence-only <c>review_diff_checklist</c> contract. It deliberately does not
/// infer repository context: a finding is retained only when the model supplied a complete, cited, local proof.
/// </summary>
internal static class ReviewDiffChecklist
{
    private static readonly HashSet<string> AllowedModes = new(StringComparer.Ordinal)
    {
        "data-flow", "concurrency", "error-paths", "general"
    };

    private static readonly IReadOnlyDictionary<string, string[]> RequiredRoles =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["concurrency"] = ["producer-enqueue", "consumer-process", "channel-configuration", "producer-consumer-wiring"],
            ["error-paths"] = ["claim", "deserialize", "claimed-id-persistence"]
        };

    public static ReviewPreflight Preflight(DelegationTaskCard task, IReadOnlyList<DelegationSnippet>? snippets)
    {
        var modes = task.Review?.Modes ?? ["general"];
        if (modes.Count == 0 || modes.Any(mode => string.IsNullOrWhiteSpace(mode) || !AllowedModes.Contains(mode.Trim())))
        {
            return new([], "Режим review_diff_checklist должен быть одним из: data-flow, concurrency, error-paths, general.");
        }

        var usableRoles = (snippets ?? [])
            .Where(IsUsableSnippet)
            .Select(item => item.ContextRole?.Trim())
            .Where(role => !string.IsNullOrWhiteSpace(role))
            .ToHashSet(StringComparer.Ordinal);
        var missing = modes.SelectMany(mode => RequiredRoles.TryGetValue(mode.Trim(), out var required) ? required : [])
            .Distinct(StringComparer.Ordinal)
            .Where(required => !usableRoles.Contains(required))
            .Select(MissingContextLabel)
            .ToArray();
        return new(missing, null);
    }

    public static JsonElement InsufficientContext(IReadOnlyList<string> missingContext) => JsonSerializer.SerializeToElement(new
    {
        status = "insufficient_context",
        missingContext
    });

    /// <summary>Creates the safe diagnostic for a model response explicitly marked as output-limited.</summary>
    public static ReviewSchemaDiagnostic TruncatedDiagnostic(string? response) =>
        CreateDiagnostic("truncated_response", "$", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(response ?? string.Empty))).ToLowerInvariant());

    /// <summary>Fail closed before model invocation when the declared review path cannot fit intact.</summary>
    public static bool HasContextOverflow(IReadOnlyList<DelegationSnippet>? snippets, int maximumCharacters)
    {
        if (maximumCharacters < 1) return true;
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var total = 0;
        foreach (var item in snippets ?? [])
        {
            var content = item.Content?.Replace("\r\n", "\n", StringComparison.Ordinal) ?? string.Empty;
            if (!unique.Add(content)) continue;
            total += content.Length + (total == 0 ? 0 : 2);
            if (total > maximumCharacters) return true;
        }

        return false;
    }

    public static bool TryValidateAndNormalize(
        DelegationTaskCard task,
        IReadOnlyList<DelegationSnippet>? snippets,
        string response,
        out JsonElement output,
        out ReviewSchemaDiagnostic diagnostic)
    {
        output = default;
        var rawHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(response ?? string.Empty))).ToLowerInvariant();
        diagnostic = CreateDiagnostic("invalid_json", "$", rawHash);
        try
        {
            if (!TryRemoveSingleOuterFence(response, out var json)) return false;
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                diagnostic = CreateDiagnostic("unexpected_root", "$", rawHash);
                return false;
            }

            if (!root.TryGetProperty("status", out var status))
            {
                diagnostic = CreateDiagnostic("missing_required_field", "/status", rawHash);
                return false;
            }
            if (status.ValueKind != JsonValueKind.String)
            {
                diagnostic = CreateDiagnostic("invalid_type", "/status", rawHash);
                return false;
            }

            if (string.Equals(status.GetString(), "insufficient_context", StringComparison.Ordinal))
            {
                if (!TryValidateExactRoot(root, ["status", "missingContext"], rawHash, out diagnostic)) return false;
                if (!StringArray(root.GetProperty("missingContext"), 1, 8))
                {
                    diagnostic = CreateDiagnostic("invalid_type", "/missingContext", rawHash);
                    return false;
                }
                output = root.Clone();
                return true;
            }

            if (!string.Equals(status.GetString(), "completed", StringComparison.Ordinal))
            {
                diagnostic = CreateDiagnostic("invalid_enum", "/status", rawHash);
                return false;
            }

            if (!TryValidateExactRoot(root, ["status", "findings"], rawHash, out diagnostic)) return false;
            if (root.GetProperty("findings").ValueKind != JsonValueKind.Array)
            {
                diagnostic = CreateDiagnostic("invalid_type", "/findings", rawHash);
                return false;
            }
            if (root.GetProperty("findings").GetArrayLength() > 6)
            {
                diagnostic = CreateDiagnostic("invalid_range", "/findings", rawHash);
                return false;
            }

            var usable = new List<ReviewFinding>();
            var index = 0;
            foreach (var candidate in root.GetProperty("findings").EnumerateArray())
            {
                var findingPath = "/findings/" + index;
                if (!TryReadFinding(candidate, findingPath, rawHash, out var finding, out diagnostic)) return false;
                if (!HasCitation(finding, snippets))
                {
                    diagnostic = CreateDiagnostic("invalid_evidence", findingPath + "/evidence", rawHash);
                    return false;
                }
                if (ViolatesInvariantWithoutProof(finding, task.Review?.Invariants, snippets))
                {
                    diagnostic = CreateDiagnostic("invalid_invariant", findingPath, rawHash);
                    return false;
                }
                usable.Add(finding);
                index++;
            }

            var merged = usable
                .GroupBy(item => (item.File, item.Mechanism), StringTupleComparer.OrdinalIgnoreCase)
                .Select(group => group.Aggregate(Merge))
                .Take(6)
                .Select(item => new
                {
                    severity = item.Severity,
                    file = item.File,
                    lineStart = item.LineStart,
                    lineEnd = item.LineEnd,
                    title = item.Title,
                    mechanism = item.Mechanism,
                    reproduction = item.Reproduction,
                    evidence = item.Evidence,
                    confidence = item.Confidence
                })
                .ToArray();
            output = JsonSerializer.SerializeToElement(new { status = "completed", findings = merged });
            return true;
        }
        catch (JsonException)
        {
            diagnostic = CreateDiagnostic("invalid_json", "$", rawHash);
            return false;
        }
    }

    private static bool TryReadFinding(JsonElement element, string path, string rawHash, out ReviewFinding finding, out ReviewSchemaDiagnostic diagnostic)
    {
        finding = default!;
        diagnostic = CreateDiagnostic("invalid_type", path, rawHash);
        var names = new[] { "severity", "file", "lineStart", "lineEnd", "title", "mechanism", "reproduction", "evidence", "confidence" };
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Contains(property.Name, StringComparer.Ordinal))
            {
                diagnostic = CreateDiagnostic("unexpected_field", path + "/" + EscapePointer(property.Name), rawHash);
                return false;
            }
        }
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out _))
            {
                diagnostic = CreateDiagnostic("missing_required_field", path + "/" + EscapePointer(name), rawHash);
                return false;
            }
        }
        if (!Text(element.GetProperty("severity"), 16))
        {
            diagnostic = CreateDiagnostic("invalid_type", path + "/severity", rawHash);
            return false;
        }
        if (!new[] { "blocker", "critical", "major", "minor" }.Contains(element.GetProperty("severity").GetString(), StringComparer.Ordinal))
        {
            diagnostic = CreateDiagnostic("invalid_enum", path + "/severity", rawHash);
            return false;
        }
        if (!Text(element.GetProperty("file"), 260) || !Text(element.GetProperty("title"), 180) || !Text(element.GetProperty("mechanism"), 1_000))
        {
            diagnostic = CreateDiagnostic("invalid_type", path, rawHash);
            return false;
        }
        if (!PositiveInt(element.GetProperty("lineStart")) || !PositiveInt(element.GetProperty("lineEnd")) || element.GetProperty("lineStart").GetInt32() > element.GetProperty("lineEnd").GetInt32())
        {
            diagnostic = CreateDiagnostic("invalid_range", path + "/lineStart", rawHash);
            return false;
        }
        if (!StringArray(element.GetProperty("reproduction"), 3, 3))
        {
            diagnostic = CreateDiagnostic("invalid_reproduction", path + "/reproduction", rawHash);
            return false;
        }
        if (!StringArray(element.GetProperty("evidence"), 1, 8))
        {
            diagnostic = CreateDiagnostic("invalid_evidence", path + "/evidence", rawHash);
            return false;
        }
        if (element.GetProperty("confidence").ValueKind != JsonValueKind.Number || !element.GetProperty("confidence").TryGetDouble(out var confidence) || double.IsNaN(confidence) || confidence is < 0 or > 1)
        {
            diagnostic = CreateDiagnostic("invalid_range", path + "/confidence", rawHash);
            return false;
        }

        finding = new(
            element.GetProperty("severity").GetString()!, element.GetProperty("file").GetString()!,
            element.GetProperty("lineStart").GetInt32(), element.GetProperty("lineEnd").GetInt32(),
            element.GetProperty("title").GetString()!, element.GetProperty("mechanism").GetString()!,
            element.GetProperty("reproduction").EnumerateArray().Select(value => value.GetString()!).ToArray(),
            element.GetProperty("evidence").EnumerateArray().Select(value => value.GetString()!).ToArray(), confidence);
        return true;
    }

    private static bool TryValidateExactRoot(JsonElement root, IReadOnlyList<string> names, string rawHash, out ReviewSchemaDiagnostic diagnostic)
    {
        diagnostic = CreateDiagnostic("unexpected_root", "$", rawHash);
        foreach (var property in root.EnumerateObject())
        {
            if (!names.Contains(property.Name, StringComparer.Ordinal))
            {
                diagnostic = CreateDiagnostic("unexpected_field", "/" + EscapePointer(property.Name), rawHash);
                return false;
            }
        }
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out _))
            {
                diagnostic = CreateDiagnostic("missing_required_field", "/" + EscapePointer(name), rawHash);
                return false;
            }
        }
        return true;
    }

    internal static bool TryRemoveSingleOuterFence(string? response, out string json)
    {
        var trimmed = (response ?? string.Empty).Trim();
        json = trimmed;
        if (!trimmed.StartsWith("```", StringComparison.Ordinal)) return true;

        var lineEnd = trimmed.IndexOf('\n');
        if (lineEnd < 0) return false;
        var opening = trimmed[..lineEnd].TrimEnd('\r');
        if (!string.Equals(opening, "```", StringComparison.Ordinal) && !string.Equals(opening, "```json", StringComparison.OrdinalIgnoreCase)) return false;
        if (!trimmed.EndsWith("```", StringComparison.Ordinal) || trimmed.Length <= lineEnd + 4) return false;
        var bodyEnd = trimmed.Length - 3;
        var body = trimmed[(lineEnd + 1)..bodyEnd];
        if (body.EndsWith("\r\n", StringComparison.Ordinal)) body = body[..^2];
        else if (body.EndsWith("\n", StringComparison.Ordinal)) body = body[..^1];
        json = body.Trim();
        return !string.IsNullOrWhiteSpace(json);
    }

    internal static ReviewSchemaDiagnostic SchemaDiagnostic(string rawResponse, string category, string fieldPath) =>
        CreateDiagnostic(category, fieldPath, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawResponse ?? string.Empty))).ToLowerInvariant());

    private static ReviewSchemaDiagnostic CreateDiagnostic(string category, string fieldPath, string rawHash) =>
        new("schema_invalid", "review-result/v2", category, fieldPath, rawHash);

    private static string EscapePointer(string value) => value.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    private static bool HasCitation(ReviewFinding finding, IReadOnlyList<DelegationSnippet>? snippets)
    {
        var candidates = (snippets ?? []).Where(item => string.Equals(item.Source?.Trim(), finding.File, StringComparison.Ordinal) &&
            item.StartLine is not null && item.EndLine is not null && item.StartLine <= finding.LineEnd && item.EndLine >= finding.LineStart).ToArray();
        if (candidates.Length == 0) return false;
        // At least one cited literal must prove the claimed source range; other cited literals may be on later
        // lines of the same supplied execution path (for example producer then consumer).
        if (!finding.Evidence.Any(evidence => candidates.Any(item => item.Content?.Contains(evidence, StringComparison.Ordinal) == true))) return false;
        return finding.Evidence.All(evidence => (snippets ?? []).Any(item =>
            item.Content?.Contains(evidence, StringComparison.Ordinal) == true));
    }

    private static bool ViolatesInvariantWithoutProof(ReviewFinding finding, IReadOnlyList<string>? invariants, IReadOnlyList<DelegationSnippet>? snippets)
    {
        var text = string.Join(' ', new[] { finding.Title, finding.Mechanism }.Concat(finding.Reproduction));
        foreach (var invariant in invariants ?? [])
        {
            if (ContainsStatusInvariant(invariant, "Failed", "Created") && ClaimsFailedReclaim(text) &&
                !HasFailedToCreatedToClaimProof(finding, snippets))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsStatusInvariant(string invariant, string first, string second) =>
        invariant.Contains(first, StringComparison.OrdinalIgnoreCase) && invariant.Contains(second, StringComparison.OrdinalIgnoreCase);

    private static bool ClaimsFailedReclaim(string text) =>
        text.Contains("Failed", StringComparison.OrdinalIgnoreCase) &&
        (text.Contains("reclaim", StringComparison.OrdinalIgnoreCase) || text.Contains("claim", StringComparison.OrdinalIgnoreCase));

    private static bool HasFailedToCreatedToClaimProof(ReviewFinding finding, IReadOnlyList<DelegationSnippet>? snippets)
    {
        // For a counterfactual that protects Failed from re-claim, tokens in order are not a transition proof.
        // Require either a semantic transition API or an explicit assignment from a known Failed state, then a
        // later claim operation in the caller-cited snippets. This intentionally rejects guards and independent
        // Created queries such as `if (Status.Failed) return; Where(Status.Created); ClaimAsync()`.
        var proof = snippets is null
            ? string.Join('\n', finding.Evidence)
            : string.Join('\n', snippets.Where(item => finding.Evidence.Any(evidence => item.Content?.Contains(evidence, StringComparison.Ordinal) == true)).Select(item => item.Content));
        var transition = ExplicitFailedToCreatedTransition.Match(proof);
        if (!transition.Success) return false;

        return ClaimOperation.IsMatch(proof[(transition.Index + transition.Length)..]);
    }

    private static readonly Regex ExplicitFailedToCreatedTransition = new(
        @"(?:\b(?:transition|setstatus|updatestatus)\w*\s*\([^)]*\b(?:Status\.)?Failed\b\s*,\s*\b(?:Status\.)?Created\b[^)]*\)|\b(?<entity>[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\.Status\s*=\s*(?:Status\.)?Failed\s*;\s*(?:await\s+)?(?:\k<entity>)\.Status\s*=\s*(?:Status\.)?Created\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex ClaimOperation = new(@"\bclaim\w*\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static ReviewFinding Merge(ReviewFinding first, ReviewFinding next) => first with
    {
        LineStart = Math.Min(first.LineStart, next.LineStart),
        LineEnd = Math.Max(first.LineEnd, next.LineEnd),
        Evidence = first.Evidence.Concat(next.Evidence).Distinct(StringComparer.Ordinal).ToArray(),
        Confidence = Math.Min(first.Confidence, next.Confidence)
    };

    private static bool ExactObject(JsonElement element, params string[] names) => element.ValueKind == JsonValueKind.Object &&
        element.EnumerateObject().Count() == names.Length && element.EnumerateObject().All(property => names.Contains(property.Name, StringComparer.Ordinal)) &&
        names.All(name => element.TryGetProperty(name, out _));

    private static bool Text(JsonElement value, int maximum) => value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) && value.GetString()!.Length <= maximum;
    private static bool PositiveInt(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number > 0;
    private static bool IsUsableSnippet(DelegationSnippet item) => !string.IsNullOrWhiteSpace(item.Source) && !string.IsNullOrWhiteSpace(item.Content) &&
        item.StartLine is > 0 && item.EndLine is > 0 && item.StartLine <= item.EndLine;
    private static bool StringArray(JsonElement value, int minimum, int maximum) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() >= minimum && value.GetArrayLength() <= maximum &&
        value.EnumerateArray().All(item => Text(item, 1_000));
    private static string MissingContextLabel(string role) => role switch
    {
        "consumer-process" => "реализация consumer Process",
        "channel-configuration" => "capacity и режим Channel",
        "producer-consumer-wiring" => "место вызова producer/consumer",
        "producer-enqueue" => "реализация producer Enqueue",
        "claim" => "реализация Claim",
        "deserialize" => "место десериализации",
        "claimed-id-persistence" => "место сохранения claimed IDs",
        _ => role
    };

    internal sealed record ReviewPreflight(IReadOnlyList<string> MissingContext, string? Error);
    private sealed record ReviewFinding(string Severity, string File, int LineStart, int LineEnd, string Title, string Mechanism, string[] Reproduction, string[] Evidence, double Confidence);
    private sealed class StringTupleComparer : IEqualityComparer<(string File, string Mechanism)>
    {
        public static readonly StringTupleComparer OrdinalIgnoreCase = new();
        public bool Equals((string File, string Mechanism) x, (string File, string Mechanism) y) => string.Equals(x.File, y.File, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Mechanism, y.Mechanism, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string File, string Mechanism) value) => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(value.File), StringComparer.OrdinalIgnoreCase.GetHashCode(value.Mechanism));
    }
}

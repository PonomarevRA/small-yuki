using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SmallYuki.Mcp;

/// <summary>
/// Host-owned admission for the opt-in minimal-evidence-review protocol. Every item comes from caller snippets;
/// semantic roles are labels only and never trigger repository discovery or a synthetic code bridge.
/// </summary>
internal static class MinimalEvidenceReview
{
    internal const int MaximumChunks = 12;
    internal const int MaximumFacts = 12;
    internal const int MaximumUnknowns = 3;
    internal const int MaximumNodes = 12;
    internal const int MaximumEdges = 16;
    internal const int MaximumCalls = 4;
    internal const int TokensPerCall = 320;
    internal const int MaximumContinuationChunks = MaximumChunks * MaximumCalls;

    private static readonly HashSet<string> AllowedRoles = new(StringComparer.Ordinal)
    {
        "entrypoint", "producer", "consumer", "resource", "status-repository", "mapper", "persistence",
        "exception-handler", "test", "mock", "configuration"
    };

    private static readonly HashSet<string> AllowedGates = new(StringComparer.Ordinal)
    {
        "general", "concurrency", "error-paths", "data-flow", "test"
    };

    private static readonly IReadOnlyDictionary<string, string[]> RoleAliases = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["producer-enqueue"] = ["producer"],
        ["consumer-process"] = ["consumer"],
        ["channel-configuration"] = ["resource"],
        ["producer-consumer-wiring"] = ["entrypoint"],
        ["claim"] = ["status-repository"],
        ["deserialize"] = ["mapper"],
        ["claimed-id-persistence"] = ["persistence"]
    };

    private static readonly IReadOnlyDictionary<string, string[]> GateRoles = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["general"] = [],
        ["concurrency"] = ["entrypoint", "producer", "consumer", "resource"],
        ["error-paths"] = ["entrypoint", "exception-handler", "status-repository"],
        ["data-flow"] = ["producer", "consumer", "mapper", "persistence"],
        ["test"] = ["test", "mock"]
    };

    public static EvidencePreflight Preflight(DelegationTaskCard task, IReadOnlyList<DelegationSnippet>? snippets, int maximumCharacters)
    {
        var options = task.Review?.EvidenceGraph;
        if (options is null)
        {
            return new([], [], "minimal_evidence_review требует task.review.evidenceGraph.");
        }

        var gates = (options.RiskGates ?? ["general"]).Select(gate => gate?.Trim().ToLowerInvariant() ?? string.Empty).ToArray();
        if (gates.Length == 0 || gates.Any(gate => !AllowedGates.Contains(gate)))
        {
            return new([], [], "RiskGates должен содержать только general, concurrency, error-paths, data-flow или test.");
        }

        var chunks = BuildChunks(snippets, out var chunkError);
        if (chunkError is not null) return new([], gates, chunkError);
        if (HasContextOverflow(snippets, maximumCharacters)) return new([], gates, null, ["полный набор evidence snippets без усечения"]);

        var available = chunks.Select(item => item.Role).ToHashSet(StringComparer.Ordinal);
        var missing = gates.SelectMany(gate => GateRoles[gate]).Distinct(StringComparer.Ordinal)
            .Where(role => !available.Contains(role)).Select(role => $"semantic chunk: {role}").ToArray();
        return new(chunks, gates, null, missing);
    }

    public static IReadOnlyList<SemanticChunk> BuildChunks(IReadOnlyList<DelegationSnippet>? snippets, out string? error)
    {
        error = null;
        var result = new List<SemanticChunk>();
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var snippet in snippets ?? [])
        {
            if (string.IsNullOrWhiteSpace(snippet.Source) || string.IsNullOrWhiteSpace(snippet.Content) ||
                snippet.StartLine is not > 0 || snippet.EndLine is not > 0 || snippet.StartLine > snippet.EndLine)
            {
                error = "Каждый evidence snippet требует непустые source/content и корректный положительный line range.";
                return [];
            }

            var roles = NormalizeRole(snippet.ContextRole);
            if (roles.Count != 1)
            {
                error = "Каждый evidence snippet minimal_evidence_review должен иметь ровно одну известную semantic contextRole.";
                return [];
            }

            var content = snippet.Content.Replace("\r\n", "\n", StringComparison.Ordinal);
            var identity = $"{snippet.Source.Trim()}|{snippet.StartLine}|{snippet.EndLine}|{content}";
            if (!identities.Add(identity)) continue;
            if (result.Count == MaximumContinuationChunks)
            {
                error = "minimal_evidence_review принимает не более 48 atomic snippets across four bounded stages.";
                return [];
            }

            var hash = Hash(identity);
            result.Add(new SemanticChunk("C-" + hash[..12], snippet.Source.Trim(), snippet.StartLine.Value, snippet.EndLine.Value, roles.Single(), Hash(content), content));
        }

        if (result.Count == 0) error = "Нужен хотя бы один evidence snippet.";
        return result;
    }

    public static JsonElement Inconclusive(IReadOnlyList<string> missingContext, IReadOnlyList<SemanticChunk>? chunks = null) =>
        JsonSerializer.SerializeToElement(new
        {
            verdict = "inconclusive",
            missingContext = missingContext.Take(8).ToArray(),
            evidenceState = new { facts = Array.Empty<object>(), unknowns = missingContext.Take(MaximumUnknowns).Select((item, index) => new { id = $"U{index + 1}", requirement = item }).ToArray(), chunks = chunks?.Select(ToChunk).ToArray() ?? [] }
        });

    /// <summary>Adds a host-issued opaque continuation only to a valid inconclusive union.</summary>
    public static JsonElement WithContinuation(JsonElement inconclusive, string continuation) =>
        JsonSerializer.SerializeToElement(new
        {
            verdict = "inconclusive",
            missingContext = inconclusive.GetProperty("missingContext").EnumerateArray().Select(item => item.GetString()).ToArray(),
            evidenceState = inconclusive.GetProperty("evidenceState").Clone(),
            continuation
        });

    public static bool TryValidateState(JsonElement state, IReadOnlyList<SemanticChunk> chunks, out EvidenceState normalized)
    {
        normalized = default!;
        if (!ExactObject(state, "facts", "unknowns") || state.GetProperty("facts").ValueKind != JsonValueKind.Array || state.GetProperty("unknowns").ValueKind != JsonValueKind.Array ||
            state.GetProperty("facts").GetArrayLength() > MaximumFacts || state.GetProperty("unknowns").GetArrayLength() > MaximumUnknowns) return false;

        var chunkById = chunks.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var facts = new List<EvidenceFact>();
        foreach (var item in state.GetProperty("facts").EnumerateArray())
        {
            if (!ExactObject(item, "id", "chunkId", "quote") || !Text(item.GetProperty("id"), 20) || !Text(item.GetProperty("chunkId"), 20) || !Text(item.GetProperty("quote"), 800)) return false;
            var chunkId = item.GetProperty("chunkId").GetString()!;
            var quote = item.GetProperty("quote").GetString()!;
            if (!chunkById.TryGetValue(chunkId, out var chunk) || !chunk.Content.Contains(quote, StringComparison.Ordinal)) return false;
            facts.Add(new(item.GetProperty("id").GetString()!, chunkId, quote));
        }

        var unknowns = new List<EvidenceUnknown>();
        foreach (var item in state.GetProperty("unknowns").EnumerateArray())
        {
            if (!ExactObject(item, "id", "requirement") || !Text(item.GetProperty("id"), 20) || !Text(item.GetProperty("requirement"), 160)) return false;
            unknowns.Add(new(item.GetProperty("id").GetString()!, item.GetProperty("requirement").GetString()!));
        }

        if (facts.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != facts.Count || unknowns.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != unknowns.Count) return false;
        normalized = new(facts, unknowns);
        return true;
    }

    public static bool TryValidateGraph(JsonElement graph, EvidenceState state, out EvidenceGraph normalized)
    {
        normalized = default!;
        if (!ExactObject(graph, "nodes", "edges") || graph.GetProperty("nodes").ValueKind != JsonValueKind.Array || graph.GetProperty("edges").ValueKind != JsonValueKind.Array ||
            graph.GetProperty("nodes").GetArrayLength() > MaximumNodes || graph.GetProperty("edges").GetArrayLength() > MaximumEdges) return false;
        var factIds = state.Facts.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var nodes = graph.GetProperty("nodes").EnumerateArray().Select(item => item.GetString()).ToArray();
        if (nodes.Any(item => string.IsNullOrWhiteSpace(item) || !factIds.Contains(item!)) || nodes.Distinct(StringComparer.Ordinal).Count() != nodes.Length) return false;
        var edges = new List<EvidenceEdge>();
        foreach (var item in graph.GetProperty("edges").EnumerateArray())
        {
            if (!ExactObject(item, "fromFactId", "toFactId", "relation") || !Text(item.GetProperty("fromFactId"), 20) || !Text(item.GetProperty("toFactId"), 20) || !Text(item.GetProperty("relation"), 20)) return false;
            var edge = new EvidenceEdge(item.GetProperty("fromFactId").GetString()!, item.GetProperty("toFactId").GetString()!, item.GetProperty("relation").GetString()!);
            if (!factIds.Contains(edge.FromFactId) || !factIds.Contains(edge.ToFactId) || !new[] { "feeds", "blocks", "transitions", "handles-error", "calls" }.Contains(edge.Relation, StringComparer.Ordinal)) return false;
            if (!edges.Contains(edge)) edges.Add(edge);
        }
        normalized = new(nodes!, edges);
        return true;
    }

    private static bool TryValidateFindings(
        JsonElement findings,
        EvidenceState state,
        EvidenceGraph graph,
        IReadOnlyList<string> gates,
        IReadOnlyList<SemanticChunk> chunks,
        IReadOnlyList<string>? invariants)
    {
        var factIds = state.Facts.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var factQuotes = state.Facts.ToDictionary(item => item.Id, item => item.Quote, StringComparer.Ordinal);
        foreach (var item in findings.EnumerateArray())
        {
            if (!ExactObject(item, "severity", "file", "lineStart", "lineEnd", "title", "mechanism", "impact", "reproduction", "evidence", "factIds", "confidence") ||
                !Text(item.GetProperty("severity"), 16) || !new[] { "blocker", "critical", "major", "minor" }.Contains(item.GetProperty("severity").GetString(), StringComparer.Ordinal) ||
                !Text(item.GetProperty("file"), 260) || !PositiveInt(item.GetProperty("lineStart")) || !PositiveInt(item.GetProperty("lineEnd")) ||
                item.GetProperty("lineStart").GetInt32() > item.GetProperty("lineEnd").GetInt32() ||
                !Text(item.GetProperty("title"), 180) || !Text(item.GetProperty("mechanism"), 1_000) || !Text(item.GetProperty("impact"), 1_000) ||
                !StringArray(item.GetProperty("reproduction"), 3, 3) || !StringArray(item.GetProperty("evidence"), 1, 8) ||
                !StringArray(item.GetProperty("factIds"), 1, MaximumFacts) || item.GetProperty("confidence").ValueKind != JsonValueKind.Number ||
                !item.GetProperty("confidence").TryGetDouble(out var confidence) || double.IsNaN(confidence) || confidence is < 0 or > 1)
            {
                return false;
            }

            var file = item.GetProperty("file").GetString()!;
            var start = item.GetProperty("lineStart").GetInt32();
            var end = item.GetProperty("lineEnd").GetInt32();
            var mechanism = item.GetProperty("mechanism").GetString()!;
            var citedFactIds = item.GetProperty("factIds").EnumerateArray().Select(value => value.GetString()!).ToArray();
            if (citedFactIds.Distinct(StringComparer.Ordinal).Count() != citedFactIds.Length || citedFactIds.Any(id => !factIds.Contains(id))) return false;
            if (citedFactIds.Any(id => !graph.Nodes.Contains(id, StringComparer.Ordinal)) || !FactsParticipateInGate(citedFactIds, graph, state, chunks, gates)) return false;

            var evidence = item.GetProperty("evidence").EnumerateArray().Select(value => value.GetString()!).ToArray();
            if (!evidence.All(fragment => chunks.Any(chunk => chunk.Content.Contains(fragment, StringComparison.Ordinal)))) return false;
            if (!evidence.Any(fragment => chunks.Any(chunk => string.Equals(chunk.Source, file, StringComparison.Ordinal) &&
                chunk.StartLine <= end && chunk.EndLine >= start && chunk.Content.Contains(fragment, StringComparison.Ordinal)))) return false;
            if (!citedFactIds.All(id => evidence.Any(fragment => fragment.Contains(factQuotes[id], StringComparison.Ordinal) || factQuotes[id].Contains(fragment, StringComparison.Ordinal)))) return false;
            if (ViolatesInvariantWithoutProof(item, invariants, chunks, evidence, graph, state)) return false;
        }

        return true;
    }

    private static IReadOnlyList<string> MissingCoverage(
        IReadOnlyList<string> gates,
        EvidenceState state,
        EvidenceGraph graph,
        IReadOnlyList<SemanticChunk> chunks)
    {
        if (state.Unknowns.Count > 0) return ["остались неизвестные evidence requirements"];
        var factRole = state.Facts.ToDictionary(
            fact => fact.Id,
            fact => chunks.Single(chunk => chunk.Id == fact.ChunkId).Role,
            StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var gate in gates)
        {
            var required = GateRoles[gate];
            foreach (var role in required.Where(role => !factRole.Values.Contains(role, StringComparer.Ordinal)))
            {
                missing.Add($"подтверждённый факт для роли {role}");
            }

            if (gate == "concurrency")
            {
                RequirePath("entrypoint", "producer", "entrypoint→producer");
                RequirePath("producer", "consumer", "producer→consumer");
                var resourceLinked = graph.Edges.Any(edge =>
                    (factRole[edge.FromFactId] == "resource" && (factRole[edge.ToFactId] == "producer" || factRole[edge.ToFactId] == "consumer")) ||
                    (factRole[edge.ToFactId] == "resource" && (factRole[edge.FromFactId] == "producer" || factRole[edge.FromFactId] == "consumer")));
                if (!resourceLinked) missing.Add("resource→producer/consumer");
            }
            else if (gate == "error-paths")
            {
                RequirePath("entrypoint", "exception-handler", "entrypoint→exception-handler");
                RequirePath("exception-handler", "status-repository", "exception-handler→status-repository");
            }
            else if (gate == "data-flow")
            {
                RequirePath("producer", "consumer", "producer→consumer");
                RequirePath("consumer", "mapper", "consumer→mapper");
                RequirePath("mapper", "persistence", "mapper→persistence");
            }
            else if (gate == "test")
            {
                RequirePath("test", "mock", "test→mock");
                if (!graph.Edges.Any(edge => factRole[edge.FromFactId] == "test" && factRole[edge.ToFactId] is not ("test" or "mock"))) missing.Add("test→production");
            }
        }
        return missing.Distinct(StringComparer.Ordinal).ToArray();

        void RequirePath(string fromRole, string toRole, string label)
        {
            if (!graph.Edges.Any(edge => factRole[edge.FromFactId] == fromRole && factRole[edge.ToFactId] == toRole)) missing.Add(label);
        }
    }

    private static bool FactsParticipateInGate(IReadOnlyList<string> factIds, EvidenceGraph graph, EvidenceState state, IReadOnlyList<SemanticChunk> chunks, IReadOnlyList<string> gates)
    {
        if (gates.Count == 0 || gates.All(gate => gate == "general"))
        {
            return factIds.Any(id => graph.Edges.Any(edge => edge.FromFactId == id || edge.ToFactId == id));
        }

        var roleByFact = state.Facts.ToDictionary(fact => fact.Id, fact => chunks.Single(chunk => chunk.Id == fact.ChunkId).Role, StringComparer.Ordinal);
        return factIds.All(id => graph.Edges.Any(edge => edge.FromFactId == id || edge.ToFactId == id)) && gates.All(gate =>
            GateRoles[gate].Length == 0 || factIds.Any(id => GateRoles[gate].Contains(roleByFact[id], StringComparer.Ordinal)));
    }

    private static bool ViolatesInvariantWithoutProof(JsonElement finding, IReadOnlyList<string>? invariants, IReadOnlyList<SemanticChunk> chunks, IReadOnlyList<string> evidence, EvidenceGraph graph, EvidenceState state)
    {
        var text = string.Join(' ', new[]
        {
            finding.GetProperty("title").GetString(), finding.GetProperty("mechanism").GetString(), finding.GetProperty("impact").GetString()
        }.Concat(finding.GetProperty("reproduction").EnumerateArray().Select(item => item.GetString())));
        var relevant = (invariants ?? []).Where(invariant => InvariantIsClaimed(invariant, text)).ToArray();
        if (relevant.Length == 0) return false;
        var proof = string.Join('\n', chunks.Where(chunk => evidence.Any(fragment => chunk.Content.Contains(fragment, StringComparison.Ordinal))).Select(chunk => chunk.Content));
        var linkedFactIds = finding.GetProperty("factIds").EnumerateArray().Select(item => item.GetString()!).ToArray();
        var linked = linkedFactIds.All(id => graph.Nodes.Contains(id, StringComparer.Ordinal)) && linkedFactIds.Any(id => graph.Edges.Any(edge => edge.FromFactId == id || edge.ToFactId == id));
        return !linked || !ExplicitFailedToCreatedTransition.IsMatch(proof) || !ClaimOperation.IsMatch(proof);
    }

    private static bool InvariantIsClaimed(string invariant, string findingText)
    {
        var tokens = invariant.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => token.Length > 3).Select(Normalize).Distinct(StringComparer.Ordinal).ToArray();
        return tokens.Length > 0 && tokens.Count(token => findingText.Contains(token, StringComparison.OrdinalIgnoreCase)) >= Math.Min(2, tokens.Length);
    }

    private static readonly System.Text.RegularExpressions.Regex ExplicitFailedToCreatedTransition = new(
        @"(?:\b(?:transition|setstatus|updatestatus)\w*\s*\([^)]*\b(?:Status\.)?Failed\b\s*,\s*\b(?:Status\.)?Created\b[^)]*\)|\b(?<entity>[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\.Status\s*=\s*(?:Status\.)?Failed\s*;\s*(?:await\s+)?(?:\k<entity>)\.Status\s*=\s*(?:Status\.)?Created\b)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Singleline);
    private static readonly System.Text.RegularExpressions.Regex ClaimOperation = new(@"\bclaim\w*\s*\(", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static bool TryValidateFinal(string response, IReadOnlyList<SemanticChunk> chunks, IReadOnlyList<string> gates, IReadOnlyList<string>? invariants, out JsonElement output, out string? missingContext, out bool malformed)
    {
        output = default;
        missingContext = null;
        malformed = false;
        try
        {
            using var document = JsonDocument.Parse(response, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("verdict", out var verdict) || verdict.ValueKind != JsonValueKind.String)
            {
                malformed = true;
                return false;
            }
            if (string.Equals(verdict.GetString(), "inconclusive", StringComparison.Ordinal))
            {
                if (!ExactObject(root, "verdict", "missingContext", "evidenceState") || !StringArray(root.GetProperty("missingContext"), 1, 8) || !TryValidateState(root.GetProperty("evidenceState"), chunks, out var state))
                {
                    malformed = true;
                    return false;
                }
                output = SerializeInconclusive(root.GetProperty("missingContext"), state, chunks);
                return true;
            }
            if ((!string.Equals(verdict.GetString(), "findings", StringComparison.Ordinal) && !string.Equals(verdict.GetString(), "no_findings", StringComparison.Ordinal)) ||
                !ExactObject(root, "verdict", "findings", "evidenceState", "graph") || root.GetProperty("findings").ValueKind != JsonValueKind.Array || root.GetProperty("findings").GetArrayLength() > 6)
            {
                malformed = true;
                return false;
            }
            if (!TryValidateState(root.GetProperty("evidenceState"), chunks, out var evidenceState) || !TryValidateGraph(root.GetProperty("graph"), evidenceState, out var graph))
            {
                missingContext = "модель не подтвердила facts или evidence graph только caller snippets";
                return false;
            }
            if (string.Equals(verdict.GetString(), "findings", StringComparison.Ordinal) && root.GetProperty("findings").GetArrayLength() == 0 ||
                string.Equals(verdict.GetString(), "no_findings", StringComparison.Ordinal) && root.GetProperty("findings").GetArrayLength() != 0)
            {
                missingContext = "model verdict conflicts with findings payload";
                return false;
            }
            if (string.Equals(verdict.GetString(), "findings", StringComparison.Ordinal) && !TryValidateFindings(root.GetProperty("findings"), evidenceState, graph, gates, chunks, invariants))
            {
                missingContext = "finding не имеет подтверждённого impact, facts или evidence path";
                return false;
            }
            var missingCoverage = MissingCoverage(gates, evidenceState, graph, chunks);
            if (string.Equals(verdict.GetString(), "no_findings", StringComparison.Ordinal) && evidenceState.Facts.Count == 0)
            {
                missingCoverage = ["no_findings требует хотя бы один подтверждённый evidence fact"];
            }
            if (missingCoverage.Count > 0)
            {
                missingContext = string.Join("; ", missingCoverage);
                return false;
            }
            output = JsonSerializer.SerializeToElement(new { verdict = verdict.GetString(), findings = MergeFindings(root.GetProperty("findings")), evidenceState = ToState(evidenceState, chunks), graph = ToGraph(graph) });
            return true;
        }
        catch (JsonException)
        {
            malformed = true;
            return false;
        }
    }

    public static object ToChunk(SemanticChunk item) => new { id = item.Id, file = item.Source, lineStart = item.StartLine, lineEnd = item.EndLine, role = item.Role, contentHash = item.ContentHash };

    private static JsonElement MergeFindings(JsonElement findings)
    {
        var merged = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var finding in findings.EnumerateArray())
        {
            var key = finding.GetProperty("file").GetString()!.Trim() + "\u001f" + Normalize(finding.GetProperty("mechanism").GetString()!);
            if (!merged.TryGetValue(key, out var current))
            {
                merged[key] = JsonNode.Parse(finding.GetRawText())!.AsObject();
                continue;
            }

            var evidence = current["evidence"]!.AsArray();
            foreach (var value in JsonNode.Parse(finding.GetProperty("evidence").GetRawText())!.AsArray())
            {
                if (evidence.Count < 8 && !evidence.Any(existing => string.Equals(existing!.GetValue<string>(), value!.GetValue<string>(), StringComparison.Ordinal))) evidence.Add(value!.DeepClone());
            }
            var factIds = current["factIds"]!.AsArray();
            foreach (var value in JsonNode.Parse(finding.GetProperty("factIds").GetRawText())!.AsArray())
            {
                if (factIds.Count < MaximumFacts && !factIds.Any(existing => string.Equals(existing!.GetValue<string>(), value!.GetValue<string>(), StringComparison.Ordinal))) factIds.Add(value!.DeepClone());
            }
            current["confidence"] = Math.Min(current["confidence"]!.GetValue<double>(), finding.GetProperty("confidence").GetDouble());
        }
        return JsonSerializer.SerializeToElement(merged.Values);
    }

    private static object ToState(EvidenceState state, IReadOnlyList<SemanticChunk> chunks) => new
    {
        facts = state.Facts.Select(item => new { id = item.Id, chunkId = item.ChunkId, quote = item.Quote }).ToArray(),
        unknowns = state.Unknowns.Select(item => new { id = item.Id, requirement = item.Requirement }).ToArray(),
        chunks = chunks.Select(ToChunk).ToArray()
    };
    private static object ToGraph(EvidenceGraph graph) => new { nodes = graph.Nodes, edges = graph.Edges.Select(item => new { fromFactId = item.FromFactId, toFactId = item.ToFactId, relation = item.Relation }).ToArray() };
    private static JsonElement SerializeInconclusive(JsonElement missing, EvidenceState state, IReadOnlyList<SemanticChunk> chunks) => JsonSerializer.SerializeToElement(new { verdict = "inconclusive", missingContext = missing.EnumerateArray().Select(item => item.GetString()).ToArray(), evidenceState = ToState(state, chunks) });

    private static IReadOnlyList<string> NormalizeRole(string? role)
    {
        var normalized = role?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalized)) return [];
        if (AllowedRoles.Contains(normalized)) return [normalized];
        return RoleAliases.TryGetValue(normalized, out var aliases) ? aliases : [];
    }

    private static bool HasContextOverflow(IReadOnlyList<DelegationSnippet>? snippets, int maximumCharacters)
    {
        var total = 0;
        foreach (var snippet in snippets ?? [])
        {
            total += (snippet.Content?.Replace("\r\n", "\n", StringComparison.Ordinal).Length ?? 0) + (total == 0 ? 0 : 2);
            if (total > maximumCharacters) return true;
        }
        return false;
    }

    private static string Hash(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    private static string Normalize(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
    private static bool ExactObject(JsonElement element, params string[] names) => element.ValueKind == JsonValueKind.Object && element.EnumerateObject().Count() == names.Length && element.EnumerateObject().All(item => names.Contains(item.Name, StringComparer.Ordinal)) && names.All(name => element.TryGetProperty(name, out _));
    private static bool Text(JsonElement element, int maximum) => element.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(element.GetString()) && element.GetString()!.Length <= maximum;
    private static bool PositiveInt(JsonElement element) => element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value) && value > 0;
    private static bool StringArray(JsonElement element, int minimum, int maximum) => element.ValueKind == JsonValueKind.Array && element.GetArrayLength() >= minimum && element.GetArrayLength() <= maximum && element.EnumerateArray().All(item => Text(item, 300));

    internal sealed record EvidencePreflight(IReadOnlyList<SemanticChunk> Chunks, IReadOnlyList<string> Gates, string? Error = null, IReadOnlyList<string>? MissingContext = null);
    internal sealed record SemanticChunk(string Id, string Source, int StartLine, int EndLine, string Role, string ContentHash, string Content);
    internal sealed record EvidenceFact(string Id, string ChunkId, string Quote);
    internal sealed record EvidenceUnknown(string Id, string Requirement);
    internal sealed record EvidenceState(IReadOnlyList<EvidenceFact> Facts, IReadOnlyList<EvidenceUnknown> Unknowns);
    internal sealed record EvidenceEdge(string FromFactId, string ToFactId, string Relation);
    internal sealed record EvidenceGraph(IReadOnlyList<string> Nodes, IReadOnlyList<EvidenceEdge> Edges);
}

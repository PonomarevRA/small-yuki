using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Host-owned Atlas traversal binds every node and snapshot to returned graph identities.</summary>
internal static class AtlasReadWorkflow
{
    /// <summary>Searches one explicit project and reads selected methods plus bounded direct callees from the same snapshot.</summary>
    internal static async Task<string> ReadAsync(McpWorkflowRequest request, McpWorkflowRun run, McpWorkflowModel model,
        int evidenceLimit, CancellationToken token)
    {
        var search = McpEvidenceProjection.Object(await run.ReadAsync("search_nodes", JsonSerializer.SerializeToElement(new
        {
            projectId = request.ProjectId, query = request.Query, limit = 40,
            excludeKinds = new[] { "field", "attribute" }
        }), token));
        var snapshot = search.GetProperty("snapshotId").GetString()
            ?? throw new InvalidOperationException("atlas_snapshot_missing");
        run.Scope = new(request.ServerId, request.ProjectId!, request.ProjectName, snapshot, request.Kind, request.Query);
        var nodes = new List<JsonElement>();
        foreach (var node in search.GetProperty("nodes").EnumerateArray())
        {
            var file = node.TryGetProperty("file", out var path) ? path.GetString() : null;
            var kind = node.TryGetProperty("memberFacts", out var member) && member.TryGetProperty("kind", out var memberKind)
                ? memberKind.GetString() : node.TryGetProperty("kind", out var type) ? type.GetString() : null;
            if (string.IsNullOrWhiteSpace(file) || file.Contains("test", StringComparison.OrdinalIgnoreCase) ||
                file.StartsWith("docs/", StringComparison.Ordinal) || kind is not ("method" or "function" or "constructor")) continue;
            nodes.Add(node.Clone());
            if (nodes.Count == 12) break;
        }
        if (nodes.Count == 0) throw new InvalidOperationException("atlas_no_relevant_method");
        var cards = nodes.Select(node => $"{node.GetProperty("label").GetString()} | {node.GetProperty("file").GetString()}").ToArray();
        // A small exact result set needs no model selection: read both methods rather than asking a weak model to guess.
        var entrypoints = FindCalculationEntrypoints(nodes, request.Query);
        IReadOnlyList<int> selected;
        if (nodes.Count <= 2) selected = Enumerable.Range(0, nodes.Count).ToArray();
        else if (entrypoints.Count > 0) selected = entrypoints;
        else selected = await model.SelectAsync(request.Question, cards, 2, token);
        if (selected.Count == 0) throw new InvalidOperationException("atlas_no_relevant_method");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var descriptions = new List<JsonElement>();
        foreach (var id in selected)
            await DescribeAsync(nodes[id].GetProperty("id").GetString()!);

        // Follow only actual returned graph IDs; a missing edge never licenses an invented dependency.
        var callees = new List<string>();
        foreach (var node in descriptions.ToArray())
        {
            if (!node.TryGetProperty("calls", out var calls) || !calls.TryGetProperty("outgoing", out var outgoing)) continue;
            foreach (var call in outgoing.EnumerateArray())
            {
                var id = call.GetProperty("target").GetString();
                if (id is not null && !seen.Contains(id) && !callees.Contains(id)) callees.Add(id);
                if (callees.Count == 2) break;
            }
            if (callees.Count == 2) break;
        }
        foreach (var id in callees) await DescribeAsync(id);
        var perNode = Math.Max(256, evidenceLimit / Math.Max(1, descriptions.Count));
        var blocks = new List<string>();
        for (var index = 0; index < descriptions.Count; index++)
            blocks.Add($"[{run.Sources[index].Id}] {run.Sources[index].File}:{run.Sources[index].Line}\n" +
                McpEvidenceProjection.Node(descriptions[index], perNode));
        // Short continuations still need their named subject. This is navigation data, not another tool permission.
        var subject = JsonSerializer.Serialize(new { atlasProject = request.ProjectName ?? request.ProjectId, query = request.Query });
        return "Current Atlas subject (data): " + subject + "\n\n" + string.Join("\n\n", blocks);

        async Task DescribeAsync(string nodeId)
        {
            if (!seen.Add(nodeId)) return;
            var node = McpEvidenceProjection.Object(await run.ReadAsync("describe_node", JsonSerializer.SerializeToElement(new
                { projectId = request.ProjectId, snapshotId = snapshot, nodeId }), token));
            if (node.TryGetProperty("nodeId", out var returnedId) && returnedId.GetString() != nodeId ||
                node.TryGetProperty("snapshotId", out var returnedSnapshot) && returnedSnapshot.GetString() != snapshot)
                throw new InvalidOperationException("atlas_identity_mismatch");
            if (node.TryGetProperty("truncated", out var truncated) && truncated.ValueKind == JsonValueKind.True)
                throw new InvalidOperationException("atlas_description_requires_sections");
            foreach (var name in new[] { "methodFlow", "controlFlow" })
                if (node.TryGetProperty(name, out var section) && section.TryGetProperty("truncated", out var omitted) && omitted.ValueKind == JsonValueKind.True)
                    throw new InvalidOperationException("atlas_description_requires_sections");
            if (node.TryGetProperty("sourceProvenance", out var provenance) && provenance.TryGetProperty("status", out var status) && status.GetString() == "mismatch")
                throw new InvalidOperationException("atlas_source_changed");
            var file = node.TryGetProperty("file", out var fileValue) ? fileValue.GetString() : null;
            int? line = node.TryGetProperty("line", out var lineValue) && lineValue.ValueKind == JsonValueKind.Number && lineValue.TryGetInt32(out var number) ? number : null;
            run.Source("describe_node", file, line, nodeId, snapshot);
            descriptions.Add(node);
        }
    }

    /// <summary>Prefers explicit Calculate entry points in query-named Formula/Calculator files; distinct implementations remain separate sources.</summary>
    private static IReadOnlyList<int> FindCalculationEntrypoints(IReadOnlyList<JsonElement> nodes, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var selected = new List<int>();
        var files = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < nodes.Count; index++)
        {
            var node = nodes[index];
            var file = node.GetProperty("file").GetString()!;
            var name = Path.GetFileNameWithoutExtension(file);
            if (!name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.Contains("Formula", StringComparison.OrdinalIgnoreCase) && !name.Contains("Calculator", StringComparison.OrdinalIgnoreCase)) continue;
            var label = node.GetProperty("label").GetString()?.TrimStart('.');
            if (label is not ("Calculate" or "Calculate()") || !files.Add(file)) continue;
            selected.Add(index);
            if (selected.Count == 2) break;
        }
        return selected;
    }
}

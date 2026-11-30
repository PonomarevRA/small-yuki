using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Builds a bounded project overview from returned catalog identity and representative captured code nodes.</summary>
internal static class AtlasProjectReadWorkflow
{
    /// <summary>Resolves one exact catalog name/id, then reads API and formula examples from its pinned snapshot.</summary>
    /// <param name="request">Explicit project name or configured id; model text never supplies an identity.</param>
    /// <param name="run">Read-granted session with bounded dispatch and host receipts.</param>
    /// <param name="token">Whole-workflow cancellation.</param>
    /// <returns>Bounded catalog and code-navigation evidence, not an exhaustive architecture inventory.</returns>
    internal static async Task<string> ReadAsync(McpWorkflowRequest request, McpWorkflowRun run, CancellationToken token)
    {
        var selected = await AtlasProjectResolver.ResolveAsync(request, run, token);
        var projectId = selected.GetProperty("id").GetString()!;
        var snapshot = selected.GetProperty("snapshotId").GetString()!;
        run.Scope = new(request.ServerId, projectId, selected.GetProperty("name").GetString(), snapshot, request.Kind);
        var source = run.Source("list_projects", snapshot: snapshot);
        var blocks = new List<string> { $"[{source.Id}] Atlas registration. Status=completed means only index-build completion, not project development or runtime status. Snapshot freshness/coverage is not verified:\n{selected.GetRawText()}" };
        var seenFiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var query in new[] { "Controller", "Formula" })
        {
            var search = McpEvidenceProjection.Object(await run.ReadAsync("search_nodes", JsonSerializer.SerializeToElement(new
            {
                projectId, snapshotId = snapshot, query, limit = 12,
                excludeKinds = new[] { "field", "attribute", "namespace" }
            }), token));
            if (search.GetProperty("snapshotId").GetString() != snapshot) throw new InvalidOperationException("atlas_identity_mismatch");
            var added = 0;
            foreach (var node in search.GetProperty("nodes").EnumerateArray())
            {
                var file = node.TryGetProperty("file", out var path) ? path.GetString() : null;
                if (string.IsNullOrWhiteSpace(file) || file.Contains("test", StringComparison.OrdinalIgnoreCase) ||
                    file.StartsWith("docs/", StringComparison.OrdinalIgnoreCase) || file.Contains("/agent-memory/", StringComparison.OrdinalIgnoreCase) ||
                    !seenFiles.Add(file)) continue;
                var id = node.GetProperty("id").GetString();
                int? line = node.TryGetProperty("line", out var coordinate) && coordinate.ValueKind == JsonValueKind.Number && coordinate.TryGetInt32(out var number) ? number : null;
                var citation = run.Source("search_nodes", file, line, id, snapshot);
                var comment = node.TryGetProperty("comment", out var note) && note.ValueKind == JsonValueKind.String ? note.GetString() ?? "" : "";
                blocks.Add($"[{citation.Id}] {file}:{line} | {node.GetProperty("label").GetString()}\n" + McpEvidenceProjection.Bounded(comment, 180));
                if (++added == 4) break;
            }
        }
        blocks.Add("These are representative search hits, not a complete source review. Explain the likely project purpose only from these names/comments; label inference and unknowns. Do not claim current runtime or full coverage.");
        return string.Join("\n\n", blocks);
    }
}

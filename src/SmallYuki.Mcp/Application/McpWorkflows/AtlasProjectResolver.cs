using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Resolves explicit Atlas names/ids from the actual catalog; a unique one-character typo is reported to the caller.
/// </summary>
internal static class AtlasProjectResolver
{
    /// <summary>
    /// Reads the catalog and requires one exact identity or one unique long-name typo candidate.
    /// </summary>
    /// <param name="request">Explicit name takes priority over saved/configured project id.</param>
    /// <param name="run">Read-granted workflow that records the actual catalog call.</param>
    /// <param name="token">Whole-workflow cancellation.</param>
    /// <returns>One captured project with a usable snapshot.</returns>
    /// <exception cref="InvalidOperationException">Catalog coverage, name uniqueness or snapshot is insufficient.</exception>
    internal static async Task<JsonElement> ResolveAsync(McpWorkflowRequest request, McpWorkflowRun run, CancellationToken token)
    {
        var catalog = McpEvidenceProjection.Object(await run.ReadAsync("list_projects", JsonSerializer.SerializeToElement(new { }), token));
        var partial = catalog.TryGetProperty("truncated", out var flag) && flag.ValueKind == JsonValueKind.True;
        if (partial && (request.ProjectName is not null || request.ProjectId is null)) throw new InvalidOperationException("atlas_project_catalog_incomplete");
        var exact = new List<JsonElement>();
        var nearby = new List<JsonElement>();
        foreach (var project in catalog.GetProperty("projects").EnumerateArray())
        {
            var id = project.GetProperty("id").GetString();
            var name = project.GetProperty("name").GetString();
            var matches = request.ProjectName is not null ? string.Equals(name, request.ProjectName, StringComparison.OrdinalIgnoreCase)
                : request.ProjectId is null || string.Equals(id, request.ProjectId, StringComparison.Ordinal);
            if (matches) exact.Add(project.Clone());
            else if (request.ProjectName?.Length >= 8 && name is not null && OneEditApart(request.ProjectName, name)) nearby.Add(project.Clone());
        }
        var candidates = exact.Count > 0 ? exact : nearby;
        if (candidates.Count > 1) throw new InvalidOperationException("atlas_project_ambiguous");
        if (candidates.Count == 0) throw new InvalidOperationException(partial ? "atlas_project_catalog_incomplete" : "atlas_project_not_found");
        var selected = candidates[0];
        if (!selected.TryGetProperty("snapshotId", out var snapshot) || snapshot.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(snapshot.GetString())) throw new InvalidOperationException("atlas_project_snapshot_missing");
        return selected;
    }

    /// <summary>
    /// Accepts one insertion, deletion or substitution; short names and prefix guessing are handled by the caller.
    /// </summary>
    /// <param name="left">Requested project name.</param>
    /// <param name="right">Actual catalog name.</param>
    /// <returns>True only within one ordinal case-insensitive character edit.</returns>
    private static bool OneEditApart(string left, string right)
    {
        if (Math.Abs(left.Length - right.Length) > 1) return false;
        var i = 0; var j = 0; var edits = 0;
        while (i < left.Length && j < right.Length)
        {
            if (char.ToUpperInvariant(left[i]) == char.ToUpperInvariant(right[j])) { i++; j++; continue; }
            if (++edits > 1) return false;
            if (left.Length >= right.Length) i++;
            if (right.Length >= left.Length) j++;
        }
        return edits + left.Length - i + right.Length - j <= 1;
    }
}

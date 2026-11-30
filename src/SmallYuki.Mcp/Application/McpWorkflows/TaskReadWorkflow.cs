using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>Reads project-scoped task data; this recipe cannot create tasks, submit results or impersonate a critic.</summary>
internal static class TaskReadWorkflow
{
    /// <summary>Lists a bounded page and reads up to two returned task identities selected by relevance.</summary>
    internal static async Task<string> ReadAsync(McpWorkflowRequest request, McpWorkflowRun run, McpWorkflowModel model,
        int evidenceLimit, CancellationToken token)
    {
        var arguments = new Dictionary<string, object?> { ["limit"] = 8 };
        if (!string.IsNullOrWhiteSpace(request.SpaceId)) arguments["space_id"] = request.SpaceId;
        var page = McpEvidenceProjection.Object(await run.ReadAsync("tasks_list", JsonSerializer.SerializeToElement(arguments), token));
        var items = page.GetProperty("items").EnumerateArray().Take(8).Select(item => item.Clone()).ToArray();
        var source = run.Source("tasks_list");
        var cards = items.Select(item => $"{item.GetProperty("key").GetString()} | {item.GetProperty("title").GetString()} | {item.GetProperty("status").GetString()}").ToArray();
        var chosen = items.Length == 0 ? [] : await model.SelectAsync(request.Question, cards, 2, token);
        var blocks = new List<string> { $"[{source.Id}] task page: " + McpEvidenceProjection.Bounded(page.GetRawText(), evidenceLimit / 2) };
        foreach (var id in chosen)
        {
            var task = items[id];
            var key = task.GetProperty("key").GetString();
            var detail = McpEvidenceProjection.Object(await run.ReadAsync("tasks_get", JsonSerializer.SerializeToElement(new { issue_id = key }), token));
            var detailSource = run.Source("tasks_get");
            var facts = new Dictionary<string, JsonElement>();
            foreach (var name in new[] { "key", "title", "status", "description", "lifecycle", "currentResult", "dod" })
                if (detail.TryGetProperty(name, out var value)) facts[name] = value.Clone();
            blocks.Add($"[{detailSource.Id}] " + McpEvidenceProjection.Bounded(JsonSerializer.Serialize(facts), evidenceLimit / 3));
        }
        return string.Join("\n\n", blocks);
    }
}

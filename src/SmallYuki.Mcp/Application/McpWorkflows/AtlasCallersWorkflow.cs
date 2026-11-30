using System.Text;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Answers caller/location questions with host-rendered Atlas coordinates and source expressions, without free-form model recollection.
/// </summary>
internal static class AtlasCallersWorkflow
{
    /// <summary>
    /// Reads at most four target methods and two incoming interface neighborhoods from one catalog-pinned snapshot.
    /// </summary>
    /// <param name="request">Explicit project/name and current symbol query.</param>
    /// <param name="run">Granted session with an eight-dispatch cap.</param>
    /// <param name="token">Cancellation for all catalog, search and source reads.</param>
    /// <returns>A complete rendered answer describing a bounded static source selection, not an executed trace.</returns>
    /// <exception cref="InvalidOperationException">Project identity, required sources or snapshot consistency cannot be established.</exception>
    internal static async Task<McpWorkflowResult> RunAsync(McpWorkflowRequest request, McpWorkflowRun run, CancellationToken token)
    {
        var project = await AtlasProjectResolver.ResolveAsync(request, run, token);
        var projectId = project.GetProperty("id").GetString()!;
        var projectName = project.GetProperty("name").GetString()!;
        var snapshot = project.GetProperty("snapshotId").GetString()!;
        var query = request.Query!;
        run.Scope = new(request.ServerId, projectId, projectName, snapshot, request.Kind, query);
        var targets = await SearchAsync(query);
        if (targets.Count == 0) throw new InvalidOperationException("atlas_no_relevant_method");
        var text = new StringBuilder($"Проект Atlas: `{projectName}`. Запрос: `{query}`.\n");
        if (request.ProjectName is not null && !string.Equals(request.ProjectName, projectName, StringComparison.OrdinalIgnoreCase))
            text.AppendLine($"Имя `{request.ProjectName}` сопоставлено с единственным близким именем `{projectName}` в каталоге.\n");
        text.AppendLine("Найденные точки в коде:");
        var dispatches = new List<string>();
        // Leave two dispatches for actual incoming neighborhoods. Broad searches remain explicitly bounded.
        var selected = targets.Take(Math.Min(4, 6 - run.Calls.Count)).ToArray();
        foreach (var target in selected)
        {
            var id = target.GetProperty("id").GetString()!;
            var node = McpEvidenceProjection.Object(await run.ReadAsync("describe_node", JsonSerializer.SerializeToElement(new
                { projectId, snapshotId = snapshot, nodeId = id }), token));
            RequireIdentity(node, id, snapshot);
            if (node.TryGetProperty("sourceProvenance", out var provenance) &&
                provenance.TryGetProperty("status", out var status) && status.GetString() == "mismatch")
                throw new InvalidOperationException("atlas_source_changed");
            var file = String(node, "file") ?? target.GetProperty("file").GetString()!;
            var line = Number(node, "line") ?? Number(target, "line");
            var source = run.Source("describe_node", file, line, id, snapshot);
            text.AppendLine($"\n[{source.Id}] `{file}:{line}` — `{String(target, "label")}`");
            var statements = CallStatements(node);
            if (statements.Count > 0)
                foreach (var statement in statements.Take(3))
                    text.AppendLine($"Строка {statement.Line}:\n```csharp\n{McpEvidenceProjection.Bounded(statement.Text, 750).Replace("```", "ˋˋˋ", StringComparison.Ordinal)}\n```");
            else text.AppendLine("Метод найден; точное выражение вызова в этой ограниченной проекции не подтверждено.");
            if (node.TryGetProperty("calls", out var calls) && calls.TryGetProperty("incoming", out var incoming))
                foreach (var edge in incoming.EnumerateArray())
                {
                    var relation = String(edge, "relation");
                    if (relation == "dispatches_to" && String(edge, "source") is { } declaration && !dispatches.Contains(declaration))
                        dispatches.Add(declaration);
                    else if (relation == "calls" && String(edge, "sourceFile") is { } callerFile && IsProduction(callerFile))
                        text.AppendLine($"Входящая статическая связь: `{callerFile}:{Number(edge, "sourceLine")}` — `{String(edge, "sourceLabel")}` (кандидат, не runtime-трасса).");
                }
            if (node.TryGetProperty("methodFlow", out var flow) && IsTrue(flow, "truncated"))
                text.AppendLine("Дерево метода усечено; показанные выражения не покрывают всё тело.");
            run.PartialAnswer = text.ToString();
        }
        if (run.Tools.Any(tool => tool.Name == "get_neighbors"))
        {
            foreach (var declaration in dispatches.Take(2))
            {
                if (run.Calls.Count >= 8) break;
                var neighbors = McpEvidenceProjection.Object(await run.ReadAsync("get_neighbors", JsonSerializer.SerializeToElement(new
                    { projectId, snapshotId = snapshot, nodeId = declaration, direction = "incoming", limit = 12 }), token));
                RequireIdentity(neighbors, declaration, snapshot);
                var nodes = neighbors.GetProperty("nodes").EnumerateArray().ToArray();
                foreach (var edge in neighbors.GetProperty("edges").EnumerateArray())
                {
                    if (String(edge, "relation") != "calls" || String(edge, "target") != declaration) continue;
                    var callerId = String(edge, "source");
                    var caller = nodes.FirstOrDefault(item => String(item, "id") == callerId);
                    if (caller.ValueKind != JsonValueKind.Object || String(caller, "file") is not { } file || !IsProduction(file)) continue;
                    var location = String(edge, "source_location");
                    int? line = location?.StartsWith('L') == true && int.TryParse(location.AsSpan(1), out var value) ? value : null;
                    var source = run.Source("get_neighbors", file, line, callerId, snapshot);
                    text.AppendLine($"\n[{source.Id}] Вызывающий метод через интерфейс: `{file}:{line}` — `{String(caller, "label")}`. Статическая связь `{String(edge, "confidence")}`; конкретная runtime-реализация не доказана.");
                }
                if (IsTrue(neighbors, "truncated") || IsTrue(neighbors, "pageHasMore"))
                    text.AppendLine("Входящие связи получены не полностью; отсутствие других вызовов не подтверждено.");
                run.PartialAnswer = text.ToString();
            }
        }
        else text.AppendLine("\nВходящие графовые связи недоступны: get_neighbors не разрешён для этого MCP-подключения.");
        text.AppendLine($"\nПоказано методов: {selected.Length} из {targets.Count} подходящих в ограниченном поиске. Снимок: `{snapshot}`. Статическая выборка не исключает других или динамических вызовов.");
        return new("completed", text.ToString(), run.Sources.ToArray(), run.Calls.ToArray(), Scope: run.Scope, Pattern: run.Pattern);

        // Search stays in the resolved project; returned candidates are filtered without rejecting names such as LatestCalculator.
        async Task<List<JsonElement>> SearchAsync(string term)
        {
            var result = McpEvidenceProjection.Object(await run.ReadAsync("search_nodes", JsonSerializer.SerializeToElement(new
                { projectId, snapshotId = snapshot, query = term, limit = 60, excludeKinds = new[] { "field", "attribute", "namespace", "memory", "property" } }), token));
            if (String(result, "snapshotId") != snapshot) throw new InvalidOperationException("atlas_identity_mismatch");
            var methods = new List<JsonElement>();
            foreach (var node in result.GetProperty("nodes").EnumerateArray())
            {
                var file = String(node, "file");
                var kind = node.TryGetProperty("memberFacts", out var facts) ? String(facts, "kind") : String(node, "kind");
                if (file is null || !IsProduction(file) || kind is not ("method" or "function")) continue;
                var name = Path.GetFileName(file);
                if (name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1])) continue;
                methods.Add(node.Clone());
            }
            return methods;
        }
    }

    /// <summary>
    /// Extracts literal call expressions, preferring HTTP integration calls when they are present in the current source tree.
    /// </summary>
    /// <param name="node">Actual described node, never model-generated text.</param>
    /// <returns>Bounded source statements with their captured line coordinates.</returns>
    private static IReadOnlyList<(int? Line, string Text)> CallStatements(JsonElement node)
    {
        var all = new List<(int? Line, string Text)>();
        var pending = new Stack<JsonElement>();
        if (node.TryGetProperty("methodFlow", out var flow)) pending.Push(flow);
        var inspected = 0;
        while (pending.Count > 0 && inspected++ < 1_000)
        {
            var current = pending.Pop();
            if (current.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in current.EnumerateArray().Reverse()) pending.Push(item);
            }
            else if (current.ValueKind == JsonValueKind.Object)
            {
                if (String(current, "kind") == "call" && String(current, "sourceStatement") is { Length: > 0 } statement)
                    all.Add((Number(current, "line"), statement));
                foreach (var key in new[] { "steps", "arms", "body", "then", "else" })
                    if (current.TryGetProperty(key, out var children)) pending.Push(children);
            }
        }
        var http = all.Where(item => item.Text.Contains("PostAsJsonAsync", StringComparison.Ordinal) || item.Text.Contains("SendAsync", StringComparison.Ordinal)).ToArray();
        return http.Length > 0 ? http : all;
    }

    /// <summary>
    /// Rejects identities replaced by a tool response; every later graph traversal stays in its pinned snapshot.
    /// </summary>
    /// <param name="node">Returned service object.</param>
    /// <param name="id">Requested raw node identity.</param>
    /// <param name="snapshot">Requested snapshot identity.</param>
    /// <exception cref="InvalidOperationException">A returned identity disagrees with its request.</exception>
    private static void RequireIdentity(JsonElement node, string id, string snapshot)
    {
        if (String(node, "nodeId") is { } actual && actual != id || String(node, "snapshotId") is { } revision && revision != snapshot)
            throw new InvalidOperationException("atlas_identity_mismatch");
    }

    /// <summary>Excludes test/documentation path segments, without substring matches inside production names.</summary>
    private static bool IsProduction(string file)
    {
        foreach (var segment in file.Replace('\\', '/').Split('/'))
            if (segment.Equals("docs", StringComparison.OrdinalIgnoreCase) || segment.Equals("test", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("tests", StringComparison.OrdinalIgnoreCase) || segment.StartsWith("Test.", StringComparison.OrdinalIgnoreCase) ||
                segment.EndsWith("Tests", StringComparison.OrdinalIgnoreCase) || segment.EndsWith("Tests.cs", StringComparison.OrdinalIgnoreCase) ||
                segment.EndsWith("Test.cs", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
    private static string? String(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
    private static int? Number(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number) ? number : null;
    private static bool IsTrue(JsonElement value, string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.True;
}

using System.Diagnostics;
using System.Text.Json;
using SmallYuki.Mcp;

// The owned synthetic journal excludes inference and HTTP. Run the same release binary/workload on each source revision.
var output = args.Length > 0 ? Path.GetFullPath(args[0]) : null;
var root = Path.Combine(Path.GetTempPath(), "yuki-harness-bench-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    Environment.SetEnvironmentVariable("SMALL_YUKI_WORKSPACE_ROOT", root);
    var options = YukiOptions.FromEnvironment() with { DataPath = root, WorkspaceRoot = root };
    var history = new InteractionHistoryStore(options);
    var rules = new GlobalBehaviorRulesStore(options);
    var builder = new ChatConversationContextBuilder(history, options, rules);
    var estimator = new ChatContextBudgetEstimator(options, history, rules, builder);
    var results = new List<object>();
    foreach (var count in new[] { 50, 5_000 })
    {
        await SeedAsync(Path.Combine(root, "history.jsonl"), count);
        var bytes = new FileInfo(Path.Combine(root, "history.jsonl")).Length;
        results.Add(new { entries = count, bytes, recent = await MeasureAsync(async () =>
        {
            var rows = await history.ReadRecentAsync(100, default);
            if (rows[0].Input != $"Вопрос {count - 1}") throw new InvalidOperationException("Recent order changed.");
        }), chat = await MeasureAsync(async () =>
        {
            var rows = await history.ReadChatAsync("active", 100, default);
            if (rows.Count != Math.Min(100, count / 5)) throw new InvalidOperationException("Chat scope changed.");
        }), context = await MeasureAsync(async () => { await estimator.EstimateAsync("active", "Объясни предыдущий ответ", default); }) });
    }
    var json = JsonSerializer.Serialize(new { format = "yuki-harness-bench/v1", runtime = Environment.Version.ToString(),
        os = System.Runtime.InteropServices.RuntimeInformation.OSDescription, processors = Environment.ProcessorCount,
        model = "none; journal/context host overhead only", warmup = 2, iterations = 12, results }, new JsonSerializerOptions { WriteIndented = true });
    if (output is not null) await File.WriteAllTextAsync(output, json);
    Console.WriteLine(json);
}
finally { Directory.Delete(root, recursive: true); }

/// <summary>
/// Writes chronological synthetic Unicode turns with one active chat per five rows; never touches operator data.
/// </summary>
/// <param name="path">Journal inside the owned temporary directory.</param>
/// <param name="count">Number of deterministic rows to replace the fixture with.</param>
static async Task SeedAsync(string path, int count)
{
    await using var writer = new StreamWriter(path, append: false);
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    for (var index = 0; index < count; index++)
    {
        var entry = new InteractionHistoryEntry(DateTimeOffset.UnixEpoch.AddSeconds(index), "chat", $"Вопрос {index}",
            new string('я', 2_000), false, false, 20, 2_000, index % 5 == 0 ? "active" : "other-" + index % 7);
        await writer.WriteLineAsync(JsonSerializer.Serialize(entry, json));
    }
}

/// <summary>
/// Reports warm process elapsed p50/p95 and managed allocations; these are not cold disk, model latency or native RSS.
/// </summary>
/// <param name="operation">One awaited journal/context operation with its own functional assertions.</param>
/// <returns>Comparable measured samples and aggregate overhead.</returns>
static async Task<object> MeasureAsync(Func<Task> operation)
{
    for (var i = 0; i < 2; i++) await operation();
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    var allocations = GC.GetTotalAllocatedBytes(precise: true);
    var samples = new List<double>();
    for (var i = 0; i < 12; i++)
    {
        var timer = Stopwatch.StartNew(); await operation(); samples.Add(timer.Elapsed.TotalMilliseconds);
    }
    var allocatedPerOperation = (GC.GetTotalAllocatedBytes(precise: true) - allocations) / 12;
    samples.Sort();
    return new { p50Milliseconds = samples[5], p95Milliseconds = samples[11], allocatedBytesPerOperation = allocatedPerOperation, samplesMilliseconds = samples };
}

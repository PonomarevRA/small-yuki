using System.Reflection;
using System.Text.Json;
using Jint;

namespace SmallYuki.ContextGraph;

/// <summary>Runs the pinned, original laboratory ESM modules in managed .NET, without a service or Node installation.</summary>
/// <remarks>Only bundled trusted modules execute. User text enters as JSON strings, never executable source or CLR objects.</remarks>
public static class LaboratoryGraph
{
    public const string ModuleVersion = "context-graph/0.7.0";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Creates a bounded source graph; capacity evicts whole oldest exchanges from this derived index only.</summary>
    public static string Build(IReadOnlyList<GraphMessage> messages, CancellationToken token)
        => Append(null, messages, token);

    /// <summary>Continues a derived snapshot; per-message allocation limits share one five-second host deadline.</summary>
    public static string Append(string? snapshot, IReadOnlyList<GraphMessage> messages, CancellationToken token)
    {
        if (messages.Count > 200 || messages.Any(m => m.Text.Length > 20_000))
            throw new ArgumentException("At most 200 messages of at most 20000 characters are supported.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var engine = CreateEngine(deadline.Token);
        var bridge = engine.Modules.Import("chat-bridge.mjs");
        var result = snapshot ?? "";
        foreach (var message in messages)
        {
            deadline.Token.ThrowIfCancellationRequested();
            result = engine.Invoke(bridge.Get("appendChatMessage"), result, JsonSerializer.Serialize(message, Json)).AsString();
        }
        return result.Length == 0 ? "{\"schemaVersion\":1,\"kind\":\"context\",\"nodes\":[],\"edges\":[],\"events\":[]}" : result;
    }

    /// <summary>Reads the lab ranking without mutating its snapshot. Budget is UTF-16 characters, including rendered source labels.</summary>
    public static JsonElement Select(string snapshot, string query, string scope, int budget, CancellationToken token)
    {
        if (snapshot.Length > 4_000_000) throw new ArgumentException("Snapshot is too large.", nameof(snapshot));
        using var engine = CreateEngine(token);
        var bridge = engine.Modules.Import("chat-bridge.mjs");
        var options = JsonSerializer.Serialize(new { query, scope, budget }, Json);
        var result = engine.Invoke(bridge.Get("rankChatGraph"), snapshot, options).AsString();
        return JsonSerializer.Deserialize<JsonElement>(result);
    }

    /// <summary>Restricts CPU, allocations and recursion. No CLR access, filesystem module loader or host callbacks are enabled.</summary>
    private static Engine CreateEngine(CancellationToken token)
    {
        var engine = new Engine(options => options
            .LimitMemory(128_000_000).TimeoutInterval(TimeSpan.FromSeconds(5))
            .MaxStatements(2_000_000).LimitRecursion(64).CancellationToken(token));
        foreach (var name in new[] { "schema", "text", "context", "retrieval", "chat-bridge" })
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"SmallYuki.ContextGraph.Modules.{name}.mjs")!;
            using var reader = new StreamReader(stream);
            // Bare registered names avoid enabling a filesystem module resolver. The vendored files remain byte-identical.
            var source = reader.ReadToEnd().Replace("'./schema.mjs'", "'schema.mjs'", StringComparison.Ordinal)
                .Replace("'./text.mjs'", "'text.mjs'", StringComparison.Ordinal);
            engine.Modules.Add(name + ".mjs", source);
        }
        return engine;
    }
}

/// <summary>Immutable original journal text, with stable source ID, role, chronological exchange number and chat scope.</summary>
public sealed record GraphMessage(string Id, string Role, string Text, int Turn, string Scope);

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SmallYuki.ContextGraph;

namespace SmallYuki.Mcp;

/// <summary>Projects the same-chat journal through the original lab graph and packs complete exchanges under the actual prompt budget.</summary>
/// <remarks>The journal owns durable text. This bounded derived cache may be discarded; a restart deterministically rebuilds it.</remarks>
public sealed class LaboratoryConversationGraph
{
    private static readonly Regex Correction = new(@"^\s*(?:нет\s*[,.:!]|поправк\p{L}*\b|исправлен\p{L}*\b|уточнен\p{L}*\b|correction\b|actually\b|no\s*[,.:!])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CachedGraph> _cache = new(StringComparer.Ordinal);

    /// <summary>Forgets only the deleted chat's derived cache, joining any in-flight selection.</summary>
    public async Task ForgetAsync(string chatId, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try { _cache.Remove(chatId); }
        finally { _gate.Release(); }
    }

    /// <summary>Ranks sources without model calls or writes. Draft previews never create visits; only committed user mentions do.</summary>
    public async Task<ChatConversationContext> SelectAsync(string chatId, string? draft,
        IReadOnlyList<InteractionHistoryEntry> entries, int characters, int tokens, int completion, int stored,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var messages = new List<GraphMessage>();
            var pairs = new Dictionary<string, ChatConversationTurn>(StringComparer.Ordinal);
            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                if (entry.InputTruncated || string.IsNullOrWhiteSpace(entry.Input)) continue;
                var id = "s" + Hash(chatId + "\n" + entry.CreatedAt.ToString("O") + "\n" + entry.Input + "\n" + entry.Output)[..24];
                var incomplete = entry.OutputTruncated || entry.OutputTruncation is not null ||
                    string.IsNullOrWhiteSpace(entry.Output) || entry.Output.Length > 20_000;
                pairs[id] = new(entry.Input, incomplete ? null : entry.Output, incomplete, id);
                messages.Add(new(id + ":u", "user", entry.Input, index, chatId));
                if (!incomplete) messages.Add(new(id + ":a", "assistant", entry.Output, index, chatId));
            }

            var fingerprint = Hash(JsonSerializer.Serialize(messages));
            var hit = _cache.TryGetValue(chatId, out var cached) && cached.Fingerprint == fingerprint;
            if (!hit)
            {
                var prefix = cached is not null && messages.Count >= cached.Messages.Count;
                if (prefix)
                    for (var i = 0; i < cached!.Messages.Count; i++)
                        if (messages[i] != cached.Messages[i]) { prefix = false; break; }
                var snapshot = prefix
                    ? LaboratoryGraph.Append(cached!.Snapshot, messages.Skip(cached.Messages.Count).ToArray(), cancellationToken)
                    : LaboratoryGraph.Build(messages, cancellationToken);
                cached = new(fingerprint, snapshot, messages.ToArray());
                if (_cache.Count >= 16) _cache.Remove(_cache.Keys.First());
                _cache[chatId] = cached;
            }

            // The original module ranks messages. The host closes user/assistant pairs and measures their JSON envelope.
            var ranking = LaboratoryGraph.Select(cached!.Snapshot, draft ?? "", chatId, 100_000, cancellationToken);
            var chosen = new HashSet<string>(StringComparer.Ordinal);
            var available = new HashSet<string>(StringComparer.Ordinal);
            using var snapshotDocument = JsonDocument.Parse(cached.Snapshot);
            foreach (var node in snapshotDocument.RootElement.GetProperty("nodes").EnumerateArray())
                if (node.GetProperty("kind").GetString() == "message") available.Add(PairId(node.GetProperty("id").GetString()!));
            var ranked = new List<string>();
            foreach (var node in ranking.GetProperty("selected").EnumerateArray())
            {
                var id = PairId(node.GetProperty("id").GetString()!);
                if (!ranked.Contains(id, StringComparer.Ordinal)) ranked.Add(id);
            }
            // An elliptical continuation may have no lexical seed. Its immediate exchange is the safe topic anchor.
            if (ranked.Count == 0 && !ConversationContextRelevance.ShouldOmit(draft, entries) && pairs.Count > 0)
                ranked.Add(pairs.Keys.Last());
            foreach (var id in ranked)
            {
                var bundle = SourceBundle(id, pairs);
                var candidateIds = new HashSet<string>(chosen, StringComparer.Ordinal);
                candidateIds.UnionWith(bundle);
                var candidate = CreateSelection(pairs, candidateIds, completion, stored, entries.Count);
                var rendered = ChatConversationContextBuilder.FormatForModel(candidate);
                // Never retain a stale anchor while omitting its linked correction for lack of budget.
                if (rendered.Length <= characters && EstimateTokens(rendered) <= tokens) chosen = candidateIds;
            }

            var selection = CreateSelection(pairs, chosen, completion, stored, entries.Count);
            var payload = ChatConversationContextBuilder.FormatForModel(selection);
            return selection with
            {
                IncludedCharacters = payload.Length,
                Graph = new("laboratory-graph", LaboratoryGraph.ModuleVersion, hit, available.Count,
                    entries.Count - available.Count, chosen.Count, pairs.Keys.Where(chosen.Contains).ToArray())
            };
        }
        finally { _gate.Release(); }
    }

    /// <summary>Preserves journal order after ranking; omitted counts never imply semantic coverage or verified facts.</summary>
    private static ChatConversationContext CreateSelection(Dictionary<string, ChatConversationTurn> pairs,
        HashSet<string> selected, int completion, int stored, int sourceCount)
    {
        var turns = new List<ChatConversationTurn>();
        foreach (var (id, pair) in pairs) if (selected.Contains(id)) turns.Add(pair);
        var omitted = sourceCount - turns.Count;
        return new(turns, omitted > 0 ? new("graph_selection", omitted) : null, 0, completion, stored,
            ContextMode: "laboratory-graph");
    }

    private static string PairId(string nodeId) => nodeId[..^2];
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Matches the host's conservative token estimate, including JSON escaping and source labels.</summary>
    private static int EstimateTokens(string value)
    {
        var nonAscii = 0;
        foreach (var character in value) if (character > 127) nonAscii++;
        return (int)Math.Ceiling(nonAscii / 2d) + (int)Math.Ceiling((value.Length - nonAscii) / 3d);
    }

    /// <summary>Closes explicit adjacent correction chains in both directions, including a correction that omits the subject name.</summary>
    /// <remarks>This conservative syntactic link preserves quoted sources; it neither infers field values nor declares a correction true.</remarks>
    private static IReadOnlyList<string> SourceBundle(string seed, Dictionary<string, ChatConversationTurn> pairs)
    {
        var ids = pairs.Keys.ToArray();
        var first = Array.IndexOf(ids, seed);
        var last = first;
        while (first > 0 && Correction.IsMatch(pairs[ids[first]].User)) first--;
        while (last + 1 < ids.Length && Correction.IsMatch(pairs[ids[last + 1]].User)) last++;
        return ids[first..(last + 1)];
    }

    private sealed record CachedGraph(string Fingerprint, string Snapshot, IReadOnlyList<GraphMessage> Messages);
}

/// <summary>Host receipt for the derived graph, never a factual-quality score; source IDs address immutable journal exchanges.</summary>
public sealed record ConversationGraphReceipt(string Mode, string ModuleVersion, bool CacheHit, int IndexedTurns,
    int UnindexedTurns, int SelectedTurns, IReadOnlyList<string> SourceIds, string? FallbackReason = null);

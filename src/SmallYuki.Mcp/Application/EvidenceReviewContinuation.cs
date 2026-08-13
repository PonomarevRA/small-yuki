using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Short-lived, in-process continuation handles for minimal evidence review. The handle itself is opaque; its bounded
/// cache retains only the validated evidence-state/graph JSON needed to resume a staged review, never raw snippets.
/// </summary>
internal static class EvidenceReviewContinuation
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static readonly ConcurrentDictionary<string, State> States = new(StringComparer.Ordinal);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private static TimeProvider Clock = TimeProvider.System;

    /// <summary>Internal deterministic seam for expiry tests; it clears only process-local opaque handles.</summary>
    internal static void ResetForTests(TimeProvider? clock = null)
    {
        States.Clear();
        Clock = clock ?? TimeProvider.System;
    }

    public static bool TryConsume(string token, string fingerprint, out ContinuationState? continuation, out string reason)
    {
        continuation = null;
        reason = "continuation недействителен, истёк или не соответствует этому evidence input";
        if (!TryParse(token, out var id) || !States.TryRemove(id, out var state) || state.ExpiresAt <= Clock.GetUtcNow() ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state.Fingerprint), Encoding.UTF8.GetBytes(fingerprint)))
        {
            return false;
        }

        if (state.CallsUsed >= MinimalEvidenceReview.MaximumCalls)
        {
            reason = "исчерпан лимит из четырёх model calls minimal_evidence_review";
            return false;
        }

        continuation = new(state.CallsUsed, state.Cursor, state.UnresolvedCount, state.EvidenceState.Clone(), state.Graph?.Clone(), state.CompletedChunkIds);
        return true;
    }

    public static string Issue(string fingerprint, int callsUsed, int cursor, int unresolvedCount, JsonElement evidenceState, JsonElement? graph, IReadOnlyList<string> completedChunkIds)
    {
        foreach (var item in States.Where(item => item.Value.ExpiresAt <= Clock.GetUtcNow()).ToArray()) States.TryRemove(item.Key, out _);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        States[id] = new State(fingerprint, callsUsed, cursor, Math.Clamp(unresolvedCount, 0, 3), evidenceState.Clone(), graph?.Clone(), completedChunkIds.Take(MinimalEvidenceReview.MaximumContinuationChunks).ToArray(), Clock.GetUtcNow().Add(Lifetime));
        var signature = HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(id));
        return Base64Url(Encoding.UTF8.GetBytes(id)) + "." + Base64Url(signature);
    }

    public static string Fingerprint(DelegationTaskCard task, IReadOnlyList<string> gates, IReadOnlyList<MinimalEvidenceReview.SemanticChunk> chunks)
    {
        var value = string.Join("\n", new[]
        {
            task.Kind, task.Goal, task.Input, task.Expected, task.DecisionOwner,
            string.Join(",", gates.OrderBy(value => value, StringComparer.Ordinal)),
            string.Join(";", (task.Review?.Invariants ?? []).Select(value => value.Trim()).OrderBy(value => value, StringComparer.Ordinal)),
            task.Review?.EvidenceGraph?.AllowContinuation.ToString(),
            string.Join(";", chunks.OrderBy(chunk => chunk.Id, StringComparer.Ordinal).Select(chunk => $"{chunk.Id}:{chunk.ContentHash}:{chunk.Role}"))
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    private static bool TryParse(string token, out string id)
    {
        id = string.Empty;
        var parts = token.Split('.', StringSplitOptions.None);
        if (parts.Length != 2) return false;
        try
        {
            var idBytes = FromBase64Url(parts[0]);
            var signature = FromBase64Url(parts[1]);
            var candidate = Encoding.UTF8.GetString(idBytes);
            if (candidate.Length != 32 || signature.Length != 32 || !CryptographicOperations.FixedTimeEquals(signature, HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(candidate)))) return false;
            id = candidate;
            return true;
        }
        catch (FormatException) { return false; }
    }

    private static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromBase64Url(string value) => Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4));
    internal sealed record ContinuationState(int CallsUsed, int Cursor, int UnresolvedCount, JsonElement EvidenceState, JsonElement? Graph, IReadOnlyList<string> CompletedChunkIds);
    private sealed record State(string Fingerprint, int CallsUsed, int Cursor, int UnresolvedCount, JsonElement EvidenceState, JsonElement? Graph, IReadOnlyList<string> CompletedChunkIds, DateTimeOffset ExpiresAt);
}

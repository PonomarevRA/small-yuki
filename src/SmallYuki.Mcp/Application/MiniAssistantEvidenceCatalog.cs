using System.Text.Json;

namespace SmallYuki.Mcp;

/// <summary>
/// Lets a small model select request-local IDs; the host copies the actual source text.
/// Selection proves provenance only, not semantic relevance or completeness.
/// </summary>
internal sealed class MiniAssistantEvidenceCatalog
{
    private const int MaximumCandidates = 64;
    private const int MaximumFragmentCharacters = 256;
    private readonly List<string> _fragments = [];

    /// <summary>
    /// Splits input at sentence/list boundaries or the 256-character limit, preserving source characters.
    /// </summary>
    /// <param name="source">Validated caller input within the host input budget.</param>
    /// <returns>A request-local catalog, or null when more than 64 fragments would be needed.</returns>
    internal static MiniAssistantEvidenceCatalog? Create(string source)
    {
        var catalog = new MiniAssistantEvidenceCatalog();
        var start = 0;
        for (var position = 0; position < source.Length; position++)
        {
            var character = source[position];
            var sentenceEnd = (character is '.' or '!' or '?') &&
                (position + 1 == source.Length || char.IsWhiteSpace(source[position + 1]));
            var boundary = (character is ';' or '\n' or '\r') || sentenceEnd;
            var atLimit = position - start + 1 == MaximumFragmentCharacters;
            if (!boundary && !atLimit) continue;

            // A budget boundary must not cut a UTF-16 surrogate pair.
            var end = position + 1;
            if (atLimit && char.IsHighSurrogate(character)) end--;
            if (!catalog.Add(source[start..end])) return null;
            start = end;
            position = end - 1;
        }
        if (!catalog.Add(source[start..])) return null;
        return catalog;
    }

    /// <summary>
    /// Serializes source fragments with zero-based IDs, never a model-created mapping.
    /// </summary>
    /// <returns>A bounded candidate object for the model request.</returns>
    internal string ToModelData()
    {
        var candidates = new List<object>();
        for (var id = 0; id < _fragments.Count; id++) candidates.Add(new { id, text = _fragments[id] });
        return JsonSerializer.Serialize(new { candidates });
    }

    /// <summary>
    /// Resolves strict integer IDs into exact source items in source order; invalid selections fail closed.
    /// </summary>
    /// <param name="selection">JSON array of at most 16 distinct existing IDs.</param>
    /// <param name="items">Verbatim source items on success; empty on failure.</param>
    /// <returns>False for invalid JSON, types, IDs, duplicates or count.</returns>
    internal bool TryResolve(string selection, out IReadOnlyList<MiniAssistantExtractItem> items)
    {
        items = [];
        try
        {
            using var document = JsonDocument.Parse(selection, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > 16) return false;
            var selected = new SortedSet<int>();
            foreach (var value in root.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var id) ||
                    id < 0 || id >= _fragments.Count || !selected.Add(id)) return false;
            }
            var resolved = new List<MiniAssistantExtractItem>();
            foreach (var id in selected)
            {
                var text = _fragments[id];
                resolved.Add(new(text, text));
            }
            items = resolved.AsReadOnly();
            return true;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// Adds a nonempty contiguous fragment while enforcing the catalog count limit.
    /// </summary>
    /// <param name="fragment">Source characters; only surrounding whitespace is removed.</param>
    /// <returns>False if another nonempty fragment would exceed the limit.</returns>
    private bool Add(string fragment)
    {
        var text = fragment.Trim();
        if (text.Length == 0) return true;
        if (_fragments.Count == MaximumCandidates) return false;
        _fragments.Add(text);
        return true;
    }
}

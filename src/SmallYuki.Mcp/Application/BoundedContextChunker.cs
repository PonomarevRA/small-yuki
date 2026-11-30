using System.Security.Cryptography;
using System.Text;

namespace SmallYuki.Mcp;

/// <summary>
/// Host-only, deterministic context preparation. It has no filesystem, history, MCP, shell, or network dependency.
/// Natural-language input may be divided at a stable boundary; caller-declared atomic snippets are never divided.
/// </summary>
public static class BoundedContextChunker
{
    public const int DefaultChunkCharacters = 3_000;
    public const int DefaultMaximumChunks = 4;

    public static ContextChunkingResult ChunkNaturalText(
        string? value,
        int maximumChunkCharacters = DefaultChunkCharacters,
        int maximumChunks = DefaultMaximumChunks)
    {
        if (maximumChunkCharacters is < 256 or > 12_000) throw new ArgumentOutOfRangeException(nameof(maximumChunkCharacters));
        if (maximumChunks is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(maximumChunks));

        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0) return new([], null);

        var chunks = new List<ContextChunk>(Math.Min(maximumChunks, (text.Length / maximumChunkCharacters) + 1));
        var offset = 0;
        while (offset < text.Length && chunks.Count < maximumChunks)
        {
            var length = Math.Min(maximumChunkCharacters, text.Length - offset);
            if (offset + length < text.Length)
            {
                length = FindNaturalBoundary(text, offset, length);
            }

            var content = text.Substring(offset, length).Trim();
            if (content.Length > 0)
            {
                chunks.Add(CreateChunk("text", chunks.Count + 1, content, ContextChunkKind.NaturalText));
            }

            offset += length;
            while (offset < text.Length && char.IsWhiteSpace(text[offset])) offset++;
        }

        return offset >= text.Length
            ? new(chunks, null)
            : new(chunks, new ContextOmission(
                ContextOmissionKind.NaturalTextLimit,
                "Natural-language context exceeded the bounded chunk limit; no omitted text was sent to the model.",
                text.Length - offset,
                null));
    }

    public static ContextChunkingResult ChunkAtomicSnippets(
        IEnumerable<DelegationSnippet>? snippets,
        int maximumChunkCharacters = DefaultChunkCharacters,
        int maximumChunks = DefaultMaximumChunks)
    {
        if (maximumChunkCharacters is < 256 or > 24_000) throw new ArgumentOutOfRangeException(nameof(maximumChunkCharacters));
        if (maximumChunks is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(maximumChunks));

        var chunks = new List<ContextChunk>();
        // Store the normalized fields directly. A composed string would duplicate every snippet's full content
        // merely to deduplicate it, while the value identity preserves the same field-by-field contract.
        var identities = new HashSet<AtomicSnippetIdentity>();
        foreach (var snippet in snippets ?? [])
        {
            var source = TextLimits.Require(snippet.Source, nameof(snippet.Source), 180).Trim();
            var content = TextLimits.Require(snippet.Content, nameof(snippet.Content), 24_000).Replace("\r\n", "\n");
            var identity = new AtomicSnippetIdentity(source, snippet.StartLine, snippet.EndLine, content);
            if (!identities.Add(identity)) continue;
            if (content.Length > maximumChunkCharacters)
            {
                return new(chunks, new ContextOmission(
                    ContextOmissionKind.AtomicInputTooLarge,
                    "An atomic caller snippet exceeds the per-chunk limit and was not split or sent to the model.",
                    content.Length,
                    source));
            }

            if (chunks.Count == maximumChunks)
            {
                return new(chunks, new ContextOmission(
                    ContextOmissionKind.AtomicChunkLimit,
                    "Atomic caller snippets exceed the bounded chunk limit; remaining snippets were not sent to the model.",
                    content.Length,
                    source));
            }

            chunks.Add(CreateChunk(source, chunks.Count + 1, content, ContextChunkKind.AtomicSnippet, snippet.StartLine, snippet.EndLine));
        }

        return new(chunks, null);
    }

    private static ContextChunk CreateChunk(string source, int ordinal, string content, ContextChunkKind kind, int? startLine = null, int? endLine = null) =>
        new($"C{ordinal:D2}-{Hash(content)[..10]}", source, content, kind, startLine, endLine);

    private static int FindNaturalBoundary(string text, int offset, int proposedLength)
    {
        var minimum = Math.Max(offset + (proposedLength / 2), offset + 1);
        for (var index = offset + proposedLength - 1; index >= minimum; index--)
        {
            if (text[index] is '\n' or '.' or '!' or '?' or ';') return index - offset + 1;
        }

        for (var index = offset + proposedLength - 1; index >= minimum; index--)
        {
            if (char.IsWhiteSpace(text[index])) return index - offset + 1;
        }

        // Keep a supplementary character intact when no natural or whitespace boundary is available.
        if (char.IsHighSurrogate(text[offset + proposedLength - 1])) return proposedLength - 1;
        return proposedLength;
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private readonly record struct AtomicSnippetIdentity(
        string Source,
        int? StartLine,
        int? EndLine,
        string Content);
}

/// <summary>A deterministic, host-created context unit; its content originates only from the current caller request.</summary>
public sealed record ContextChunk(
    string Id,
    string Source,
    string Content,
    ContextChunkKind Kind,
    int? StartLine = null,
    int? EndLine = null);

public enum ContextChunkKind
{
    NaturalText,
    AtomicSnippet
}

/// <summary>Typed fact that some caller material was intentionally not sent to the model.</summary>
public sealed record ContextOmission(
    ContextOmissionKind Kind,
    string Message,
    int OmittedCharacters,
    string? Source);

public enum ContextOmissionKind
{
    NaturalTextLimit,
    AtomicInputTooLarge,
    AtomicChunkLimit
}

/// <summary>Prepared chunks plus an optional fail-closed omission; no omitted material is embedded in the result.</summary>
public sealed record ContextChunkingResult(IReadOnlyList<ContextChunk> Chunks, ContextOmission? Omission)
{
    public bool IsComplete => Omission is null;
}

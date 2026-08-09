using System.Security.Cryptography;
using System.Text;

namespace SmallYuki.Mcp;

/// <summary>Packs only explicit caller snippets into bounded model context; it never depends on file or MCP services.</summary>
public static class DelegationContextPacker
{
    public static DelegationContextPack Pack(IEnumerable<DelegationSnippet>? snippets, int maximumCharacters)
    {
        if (maximumCharacters is < 1 or > 24_000) throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var evidence = new List<DelegationEvidenceRef>();
        var output = new StringBuilder();
        var truncated = false;
        foreach (var item in snippets ?? [])
        {
            var source = TextLimits.Require(item.Source, nameof(item.Source), 180).Trim();
            var content = TextLimits.Require(item.Content, nameof(item.Content), 24_000).Replace("\r\n", "\n");
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
            if (!unique.Add(hash)) continue;
            // Reserve the separator before accepting the next fragment, otherwise two short snippets can exceed the
            // declared pack limit after "\n\n" is appended.
            var separatorLength = output.Length > 0 ? 2 : 0;
            var room = maximumCharacters - output.Length - separatorLength;
            if (room <= 0) { truncated = true; break; }
            var accepted = content.Length <= room ? content : content[..room];
            if (accepted.Length != content.Length) truncated = true;
            if (output.Length > 0) output.Append("\n\n");
            output.Append(accepted);
            evidence.Add(new DelegationEvidenceRef(source, item.StartLine, item.EndLine, accepted.Length, hash));
            if (accepted.Length != content.Length) break;
        }
        return new DelegationContextPack(output.ToString(), evidence, truncated);
    }
}

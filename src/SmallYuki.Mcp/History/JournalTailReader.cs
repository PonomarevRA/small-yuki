using System.Runtime.CompilerServices;

namespace SmallYuki.Mcp;

/// <summary>
/// Reads a captured journal length backwards so recent queries allocate for selected rows rather than the whole archive.
/// </summary>
internal static class JournalTailReader
{
    private const int BlockBytes = 256 * 1024;
    private const int SmallJournalBytes = 1024 * 1024;

    /// <summary>
    /// Yields owned UTF-8 lines newest first. The caller owns JSON recovery, selection and early termination.
    /// </summary>
    /// <param name="path">Existing append-only journal; concurrent append/replacement is allowed.</param>
    /// <param name="token">Cancellation checked on reads and within large blocks.</param>
    /// <returns>Lines from one open file and its initial length, without caching source or retaining older rows.</returns>
    internal static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadNewestAsync(string path, [EnumeratorCancellation] CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            BlockBytes, FileOptions.Asynchronous | FileOptions.RandomAccess);
        var position = stream.Length;
        // Small journals fit in one read window; large archives retain a fixed-size reverse window.
        var block = new byte[(int)(position <= SmallJournalBytes ? position : BlockBytes)];
        var pieces = new List<byte[]>();
        while (position > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = (int)Math.Min(block.Length, position);
            position -= count;
            stream.Position = position;
            await stream.ReadExactlyAsync(block.AsMemory(0, count), token);
            var end = count;
            for (var index = count - 1; index >= 0; index--)
            {
                if ((index & 4095) == 0) token.ThrowIfCancellationRequested();
                if (block[index] != (byte)'\n') continue;
                AddPiece(block, index + 1, end - index - 1, pieces);
                if (pieces.Count > 0) yield return Assemble(pieces);
                pieces.Clear();
                end = index;
            }
            AddPiece(block, 0, end, pieces);
        }
        if (pieces.Count > 0) yield return Assemble(pieces);
    }

    /// <summary>
    /// Copies one line segment before the reusable disk buffer is overwritten; empty trailing lines are ignored.
    /// </summary>
    /// <param name="block">Reusable read buffer whose slice must remain valid after the next disk read.</param>
    /// <param name="start">Inclusive byte offset in the current block.</param>
    /// <param name="count">Segment bytes, zero for an empty line part.</param>
    /// <param name="pieces">Line parts accumulated newest block first.</param>
    private static void AddPiece(byte[] block, int start, int count, List<byte[]> pieces)
    {
        if (count > 0) pieces.Add(block.AsSpan(start, count).ToArray());
    }

    /// <summary>
    /// Reassembles source bytes for direct JSON parsing, preserving split Unicode without a duplicate UTF-16 JSON string.
    /// </summary>
    /// <param name="pieces">Owned line segments, latest block first.</param>
    /// <returns>Owned UTF-8 bytes with CRLF/BOM framing removed; single-piece rows need no second copy.</returns>
    private static ReadOnlyMemory<byte> Assemble(List<byte[]> pieces)
    {
        var line = pieces[0];
        if (pieces.Count > 1)
        {
            var length = 0;
            foreach (var piece in pieces) length = checked(length + piece.Length);
            line = new byte[length];
            var offset = 0;
            for (var index = pieces.Count - 1; index >= 0; index--)
            {
                pieces[index].CopyTo(line, offset);
                offset += pieces[index].Length;
            }
        }
        var start = line.Length >= 3 && line[0] == 0xef && line[1] == 0xbb && line[2] == 0xbf ? 3 : 0;
        var end = line.Length;
        while (end > start && line[end - 1] == (byte)'\r') end--;
        return line.AsMemory(start, end - start);
    }
}

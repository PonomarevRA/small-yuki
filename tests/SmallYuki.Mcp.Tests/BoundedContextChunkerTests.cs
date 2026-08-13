using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class BoundedContextChunkerTests
{
    [Fact]
    public void Atomic_snippets_deduplicate_normalized_field_values_without_copying_content_into_an_identity_string()
    {
        var result = BoundedContextChunker.ChunkAtomicSnippets(
        [
            new DelegationSnippet("src/Worker.cs", 10, 12, "first\r\nsecond"),
            new DelegationSnippet("src/Worker.cs", 10, 12, "first\nsecond"),
            new DelegationSnippet("src/Worker.cs", 11, 12, "first\nsecond")
        ]);

        Assert.Null(result.Omission);
        Assert.Equal(2, result.Chunks.Count);
        Assert.Equal([10, 11], result.Chunks.Select(chunk => chunk.StartLine));
        Assert.All(result.Chunks, chunk => Assert.Equal("first\nsecond", chunk.Content));
    }
}

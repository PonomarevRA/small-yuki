using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class DelegationContextPackerTests
{
    [Fact]
    public void Packs_explicit_snippets_in_order_and_deduplicates_content()
    {
        var pack = DelegationContextPacker.Pack([
            new DelegationSnippet("src/A.cs", 2, 4, "alpha"),
            new DelegationSnippet("src/B.cs", 1, 1, "alpha"),
            new DelegationSnippet("src/C.cs", 3, 5, "beta")
        ], 100);

        Assert.Equal("alpha\n\nbeta", pack.Content);
        Assert.Equal(["src/A.cs", "src/C.cs"], pack.Evidence.Select(item => item.Source));
        Assert.False(pack.WasTruncated);
    }

    [Fact]
    public void Truncates_only_explicit_context_without_reading_files()
    {
        var pack = DelegationContextPacker.Pack([new DelegationSnippet("given", 1, 1, "abcdef")], 3);

        Assert.Equal("abc", pack.Content);
        Assert.True(pack.WasTruncated);
        Assert.Equal(3, pack.Evidence.Single().Characters);
    }

    [Fact]
    public void Separator_is_included_in_the_declared_context_limit()
    {
        var pack = DelegationContextPacker.Pack([
            new DelegationSnippet("first", 1, 1, "aa"),
            new DelegationSnippet("second", 1, 1, "bb")
        ], 5);

        Assert.Equal("aa\n\nb", pack.Content);
        Assert.True(pack.WasTruncated);
        Assert.True(pack.Content.Length <= 5);
    }
}

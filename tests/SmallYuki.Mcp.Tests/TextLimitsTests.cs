using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class TextLimitsTests
{
    [Fact]
    public void Require_trims_valid_text()
    {
        var result = TextLimits.Require("  hello  ", "text", 10);

        Assert.Equal("hello", result);
    }

    [Fact]
    public void Require_rejects_text_over_limit()
    {
        Assert.Throws<ArgumentException>(() => TextLimits.Require("12345", "text", 4));
    }
}

using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class ModelGeneratedStaticAppParserTests
{
    [Fact]
    public void Parses_json_wrapped_in_a_markdown_fence()
    {
        var files = ModelGeneratedStaticAppParser.Parse("""
            ```json
            {"files":[{"path":"index.html","content":"<main>Готово</main>"},{"path":"styles.css","content":"main{}"},{"path":"app.js","content":"console.log('ok');"}]}
            ```
            """);

        Assert.Equal(["app.js", "index.html", "styles.css"], files.Select(file => file.Path).Order());
        Assert.Equal("<main>Готово</main>", files.Single(file => file.Path == "index.html").Content);
    }

    [Fact]
    public void Rejects_a_response_without_the_source_contract()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ModelGeneratedStaticAppParser.Parse("Готово, код написан."));

        Assert.Contains("invalid source JSON", error.Message, StringComparison.Ordinal);
    }
}

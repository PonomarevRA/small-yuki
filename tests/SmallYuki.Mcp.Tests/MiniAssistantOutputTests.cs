using System.Text.Json;
using static SmallYuki.Mcp.Tests.MiniAssistantFixtures;

namespace SmallYuki.Mcp.Tests;

/// <summary>Closed extraction schema and character/token budgets without any repair generation.</summary>
public sealed class MiniAssistantOutputTests
{
    [Theory]
    [InlineData("[]", 0)]
    [InlineData("[0]", 1)]
    public async Task Valid_extraction_is_returned_with_literal_evidence(string output, int count)
    {
        var model = Reply(output);
        var result = await new MiniAssistantExecutor(model)
            .ExecuteAsync(new("extract", "Maria owns the report by Friday."), CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(count, result.Items.Count);
        if (count > 0)
        {
            Assert.Equal("Maria owns the report by Friday.", result.Items[0].Evidence);
            Assert.Equal(result.Items[0].Evidence, result.Items[0].Value);
        }
        Assert.Equal(1, model.Calls);
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("{\"items\":[]}")]
    [InlineData("```json\n[]\n```")]
    [InlineData("[{\"value\":\"Maria\",\"evidence\":\"invented quote\"}]")]
    [InlineData("[{\"value\":\"Maria\",\"evidence\":\"Maria\",\"command\":\"write\"}]")]
    [InlineData("[{\"value\":\"Maria\",\"value\":\"Friday\",\"evidence\":\"Maria\"}]")]
    [InlineData("[{\"value\":null,\"evidence\":\"Maria\"}]")]
    [InlineData("[{\"value\":\"\",\"evidence\":\"Maria\"}]")]
    [InlineData("[{\"value\":\"Maria\",\"evidence\":\"\"}]")]
    [InlineData("[{\"value\":true,\"evidence\":\"Maria\"}]")]
    public async Task Invalid_extraction_is_explicit_and_never_repaired(string output)
    {
        var model = Reply(output);
        var result = await new MiniAssistantExecutor(model).ExecuteAsync(new("extract", "Maria owns the report."), CancellationToken.None);

        Assert.Equal("invalid_output", result.Status);
        Assert.Equal("invalid_extract", result.Provenance.Error);
        Assert.Null(result.Content);
        Assert.Empty(result.Items);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task Extraction_count_and_per_item_length_are_bounded()
    {
        var manyItems = JsonSerializer.Serialize(Enumerable.Repeat(new { value = "Maria", evidence = "Maria" }, 17));
        var longValue = JsonSerializer.Serialize(new[] { new { value = new string('x', 257), evidence = "Maria" } });
        var options = new MiniAssistantOptions { MaximumOutputCharacters = 8_000 };
        foreach (var output in new[] { manyItems, longValue })
        {
            var model = Reply(output);
            var result = await new MiniAssistantExecutor(model, options: options)
                .ExecuteAsync(new("extract", "Maria"), CancellationToken.None);
            Assert.Equal("invalid_extract", result.Provenance.Error);
            Assert.Equal(1, model.Calls);
        }
    }

    [Theory]
    [InlineData("", false, "empty_output")]
    [InlineData("partial", true, "output_limit")]
    public async Task Empty_or_token_truncated_output_has_no_usable_content(string output, bool truncated, string error)
    {
        var model = Reply(output, truncated);
        var result = await new MiniAssistantExecutor(model).ExecuteAsync(new("summary", "source"), CancellationToken.None);

        Assert.Equal("invalid_output", result.Status);
        Assert.Equal(error, result.Provenance.Error);
        Assert.Equal(truncated, result.Provenance.Truncated);
        Assert.Null(result.Content);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task Explicit_character_and_token_budgets_are_enforced()
    {
        var model = Reply(new string('x', 41));
        var options = new MiniAssistantOptions { MaximumOutputCharacters = 40, MaximumOutputTokens = 64 };
        var result = await new MiniAssistantExecutor(model, options: options).ExecuteAsync(new("answer", "question"), CancellationToken.None);

        Assert.Equal(64, model.Tokens);
        Assert.Equal("output_limit", result.Provenance.Error);
        Assert.True(result.Provenance.Truncated);
        Assert.Null(result.Content);
    }

    [Fact]
    public void Invalid_host_budgets_and_wildcard_capabilities_are_not_silently_clamped()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MiniAssistantExecutor(new Model(), options: new() { MaximumOutputTokens = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MiniAssistantExecutor(new Model(), options: new() { TotalTimeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentException>(() => new MiniAssistantReadCapabilities([new("fixture", "*")]));
        Assert.Throws<ArgumentException>(() => new MiniAssistantReadCapabilities([new("fixture", "read\nwrite")]));
    }

    /// <summary>Provides exactly the scripted output, including truncation, without running a model.</summary>
    private static Model Reply(string output, bool truncated = false) => new()
    {
        Reply = _ => Task.FromResult(new LlamaResult(output, new Usage(null, null, null), truncated))
    };
}

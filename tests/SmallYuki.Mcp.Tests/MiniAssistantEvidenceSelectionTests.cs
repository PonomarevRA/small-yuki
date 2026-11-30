using System.Text.Json;
using static SmallYuki.Mcp.Tests.MiniAssistantFixtures;

namespace SmallYuki.Mcp.Tests;

/// <summary>Host evidence reconstruction and fail-closed selection boundaries, independent of model quality.</summary>
public sealed class MiniAssistantEvidenceSelectionTests
{
    [Fact]
    public async Task Host_preserves_exact_characters_and_source_order_from_selected_ids()
    {
        var source = "Алёна проверяет платёж. Артём готовит отчёт.";
        var model = new Model { Reply = _ => Task.FromResult(new LlamaResult("[1,0]", new Usage(null, null, null))) };
        var result = await new MiniAssistantExecutor(model).ExecuteAsync(new("extract", source), CancellationToken.None);
        Assert.Equal("completed", result.Status);
        Assert.Equal(new[] { "Алёна проверяет платёж.", "Артём готовит отчёт." }, result.Items.Select(item => item.Evidence));
        foreach (var item in result.Items) Assert.Equal(item.Evidence, item.Value);
        Assert.Equal(1, model.Calls);
        Assert.Contains("candidates", model.Data);
    }

    [Theory]
    [InlineData("[2]")]
    [InlineData("[-1]")]
    [InlineData("[0,0]")]
    [InlineData("[\"0\"]")]
    [InlineData("[true]")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    [InlineData("[[0]]")]
    [InlineData("{\"ids\":[0]}")]
    [InlineData("```json\n[0]\n```")]
    public async Task Invalid_ids_do_not_produce_items_or_trigger_repair(string selection)
    {
        var model = new Model { Reply = _ => Task.FromResult(new LlamaResult(selection, new Usage(null, null, null))) };
        var result = await new MiniAssistantExecutor(model).ExecuteAsync(new("extract", "one fact."), CancellationToken.None);
        Assert.Equal("invalid_extract", result.Provenance.Error);
        Assert.Null(result.Content);
        Assert.Empty(result.Items);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task Candidate_overflow_is_rejected_before_generation()
    {
        var model = new Model();
        var source = string.Join('\n', Enumerable.Repeat("x", 65));
        var result = await new MiniAssistantExecutor(model).ExecuteAsync(new("extract", source), CancellationToken.None);
        Assert.Equal("extract_candidate_limit", result.Provenance.Error);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public void Fragment_limit_does_not_cut_a_surrogate_pair()
    {
        var source = new string('x', 255) + "😀end";
        var catalog = MiniAssistantEvidenceCatalog.Create(source)!;
        Assert.True(catalog.TryResolve("[0,1]", out var items));
        Assert.Equal(source, string.Concat(items.Select(item => item.Evidence)));
        Assert.All(items, item => Assert.InRange(item.Value.Length, 1, 256));
    }

    [Fact]
    public async Task Reconstructed_output_still_obeys_the_public_character_budget()
    {
        var model = new Model { Reply = _ => Task.FromResult(new LlamaResult("[0]", new Usage(null, null, null))) };
        var result = await new MiniAssistantExecutor(model, options: new() { MaximumOutputCharacters = 20 })
            .ExecuteAsync(new("extract", "A source fact too long for the tiny result budget."), CancellationToken.None);
        Assert.Equal("output_limit", result.Provenance.Error);
        Assert.Null(result.Content);
        Assert.Empty(result.Items);
    }
}

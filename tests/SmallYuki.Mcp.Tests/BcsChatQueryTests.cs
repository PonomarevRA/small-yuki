using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class BcsChatQueryTests
{
    [Theory]
    [InlineData("Проверь через bcs-mcp что такое mwr", "mwr")]
    [InlineData("Найди в BCS: расчёт MWR", "расчёт MWR")]
    [InlineData("bcs-mcp: API portfolio_results", "API portfolio_results")]
    public void Explicit_bcs_request_preserves_the_actual_search_terms(string message, string expectedQuery)
    {
        Assert.True(BcsChatQueryParser.IsExplicitInvocation(message));
        Assert.Equal(expectedQuery, BcsChatQueryParser.ExtractSearchQuery(message));
    }

    [Fact]
    public void Ordinary_chat_message_does_not_enable_external_mcp()
    {
        Assert.False(BcsChatQueryParser.IsExplicitInvocation("Что такое MWR?"));
    }

    [Fact]
    public void Grounded_evidence_reads_mcp_text_and_bounds_it_before_the_model()
    {
        var searchResult = new BcsSearchResult(
            "bcs-mcp-gateway",
            "confluence.search_saved_chunks",
            "test",
            false,
            false,
            "{\"content\":[{\"type\":\"text\",\"text\":\"MWR is present in the source.\"}]}");

        var evidence = BcsSearchService.ToGroundedEvidence(searchResult, "mwr");

        Assert.Equal("mwr", evidence.Query);
        Assert.Contains("MWR is present", evidence.Content, StringComparison.Ordinal);
        Assert.False(evidence.IsTruncated);
    }
}

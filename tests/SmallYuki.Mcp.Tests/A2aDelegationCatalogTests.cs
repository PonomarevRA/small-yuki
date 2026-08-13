using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

/// <summary>Protects the declared A2A-over-MCP boundary from accidental capability expansion.</summary>
public sealed class A2aDelegationCatalogTests
{
    [Fact]
    public void Capability_card_is_local_and_lists_only_declared_microtasks()
    {
        var card = A2aDelegationCatalog.GetCapabilityCard();

        Assert.Equal("a2a-over-mcp/v1", card.Protocol);
        Assert.Equal("local-mcp-stdio", card.Transport);
        var schema = Assert.Single(card.Capabilities, item => item.Id == "schema-microtask");
        Assert.Equal("delegate_a2a_microtask", schema.McpTool);
        Assert.Contains("classify_issue", schema.TaskKinds);
        Assert.Contains("minimal_evidence_review", schema.TaskKinds);
        var scenario = Assert.Single(card.Capabilities, item => item.Id == "task-scenario");
        Assert.Equal("run_task_scenario", scenario.McpTool);
        Assert.Contains("review", scenario.TaskKinds);
        var selection = Assert.Single(card.Capabilities, item => item.Id == "task-scenario-selection");
        Assert.Equal("select_task_scenario", selection.McpTool);
        Assert.Contains("automatic", selection.TaskKinds);
        Assert.DoesNotContain(card.Capabilities, item => item.McpTool.Contains("shell", StringComparison.OrdinalIgnoreCase));
    }
}

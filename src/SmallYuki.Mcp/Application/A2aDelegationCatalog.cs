namespace SmallYuki.Mcp;

/// <summary>Publishes the small, stable set of local microtasks that another agent may delegate through MCP.</summary>
public static class A2aDelegationCatalog
{
    private static readonly A2aDelegationCapabilityCard Card = new(
        "a2a-over-mcp/v1",
        "local-mcp-stdio",
        [
            new("summary", "summarize_text", ["summary"], "Caller supplies text only; 24,000 characters maximum.", "SummaryResult"),
            new("extraction", "extract_items", ["extract"], "Caller supplies text and a fixed extraction kind.", "ExtractionResult JSON array"),
            new("schema-microtask", "delegate_a2a_microtask",
                ["classify_issue", "extract_acceptance_criteria", "make_test_matrix", "normalize_changelog", "review_diff_checklist"],
                "Caller supplies a closed task card and explicit snippets only; no workspace discovery.",
                "SchemaMicroSkillResult or a machine-readable escalation"),
            new("task-scenario", "run_task_scenario",
                ["review", "summarize", "analyze", "plan", "acceptance", "decision"],
                "Caller selects a declared scenario and supplies task text plus explicit snippets only; stages use code-owned prompts and bounded prior artifacts.",
                "TaskScenarioRunResult with visible stage artifacts and evidence provenance"),
            new("memory-search", "knowledge_search", ["knowledge_search"], "Caller supplies a local-memory query only.", "MemorySearchHit list")
        ]);

    /// <summary>Returns a static capability card and never starts a model, reads files, or performs network I/O.</summary>
    public static A2aDelegationCapabilityCard GetCapabilityCard() => Card;
}

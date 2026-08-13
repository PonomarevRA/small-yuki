using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class TaskRunRegistryTests
{
    [Fact]
    public void Capability_key_is_required_and_isolated_per_run()
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("item-1", "First", "pending") };
        var first = registry.Start(plan, new TaskRunCoverage(1, 0, 1, true));
        var second = registry.Start(plan, new TaskRunCoverage(1, 0, 1, true));

        Assert.False(registry.TryGet(first.Run.Id, null, out _));
        Assert.False(registry.TryGet(first.Run.Id, "wrong", out _));
        Assert.False(registry.TryGet(first.Run.Id, second.CapabilityKey, out _));
        Assert.True(registry.TryGet(first.Run.Id, first.CapabilityKey, out var snapshot));
        Assert.Equal(first.Run.Id, snapshot.Id);
        Assert.DoesNotContain(first.CapabilityKey, System.Text.Json.JsonSerializer.Serialize(snapshot), StringComparison.Ordinal);
        Assert.True(registry.TryGetEvents(first.Run.Id, first.CapabilityKey, 0, out var events));
        Assert.NotEmpty(events);
        Assert.DoesNotContain(first.CapabilityKey, System.Text.Json.JsonSerializer.Serialize(events), StringComparison.Ordinal);
    }

    [Fact]
    public void Coverage_adapter_requires_explicit_enumeration_and_exhaustive_analysis()
    {
        Assert.Null(StructuredCoverageAdapter.TryCreate("Analyze this short question."));
        var plan = Assert.IsType<StructuredCoveragePlan>(StructuredCoverageAdapter.TryCreate("Analyze every item:\n- Alpha\n- Beta"));
        Assert.Equal(new[] { "item-1", "item-2" }, plan.Units.Select(unit => unit.Id));

        var phases = new[] { new OrchestrationPhase("Work item item-1", "bounded", "done") };
        var coverage = StructuredCoverageAdapter.Coverage(plan, phases);
        Assert.Equal(1, coverage.Completed);
        Assert.Equal(1, coverage.Omitted);
        Assert.Equal("omitted", StructuredCoverageAdapter.WithCoverage(plan, phases)[1].Status);
    }

    [Fact]
    public void Final_artifact_is_capability_guarded_and_never_leaks_to_snapshot_or_events()
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("item-1", "First", "pending") };
        var admission = registry.Start(plan, new TaskRunCoverage(1, 0, 1, true));
        var artifact = new TaskRunChatArtifact(
            "visible final answer",
            [],
            false,
            null,
            null,
            "chat-1",
            null,
            null,
            null,
            null);

        registry.Running(admission.Run.Id);
        registry.Complete(admission.Run.Id, [plan[0] with { Status = "complete" }], new TaskRunCoverage(1, 1, 0, true), artifact);

        Assert.False(registry.TryGetResult(admission.Run.Id, "wrong", out _));
        Assert.True(registry.TryGetResult(admission.Run.Id, admission.CapabilityKey, out var result));
        Assert.Equal("visible final answer", result.Message);
        Assert.True(registry.TryGet(admission.Run.Id, admission.CapabilityKey, out var snapshot));
        Assert.True(registry.TryGetEvents(admission.Run.Id, admission.CapabilityKey, 0, out var events));
        Assert.DoesNotContain("visible final answer", System.Text.Json.JsonSerializer.Serialize(snapshot), StringComparison.Ordinal);
        Assert.DoesNotContain("visible final answer", System.Text.Json.JsonSerializer.Serialize(events), StringComparison.Ordinal);
    }

    [Fact]
    public void Work_unit_lifecycle_uses_host_owned_labels_and_never_uses_work_plan_text_as_an_agent_name()
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("item-1", "Caller title must not become an agent", "pending") };
        var admission = registry.Start(plan, new TaskRunCoverage(1, 0, 1, true));

        registry.Running(admission.Run.Id);
        registry.UnitStarted(admission.Run.Id, "item-1");
        registry.UnitCompleted(admission.Run.Id, "item-1", CompletionStatus.Complete);

        Assert.True(registry.TryGetEvents(admission.Run.Id, admission.CapabilityKey, 0, out var events));
        Assert.Contains(events, item => item.Kind == "unit_started" && item.StageId == "item-1" && item.StageLabel == "Work item 1");
        Assert.DoesNotContain("Caller title must not become an agent", System.Text.Json.JsonSerializer.Serialize(events), StringComparison.Ordinal);
    }

    [Fact]
    public void Interrupted_nonterminal_run_becomes_partial_and_cannot_be_overwritten()
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("item-1", "First", "pending") };
        var admission = registry.Start(plan, new TaskRunCoverage(1, 0, 1, true));

        registry.Running(admission.Run.Id);
        registry.PartialNonTerminalRuns();
        registry.Complete(admission.Run.Id, [plan[0] with { Status = "complete" }], new TaskRunCoverage(1, 1, 0, true));

        Assert.True(registry.TryGet(admission.Run.Id, admission.CapabilityKey, out var snapshot));
        Assert.Equal(TaskRunStatus.Partial, snapshot.Status);
        Assert.Equal("omitted", snapshot.WorkPlan.Single().Status);
        Assert.Contains(snapshot.Events, item => item.Kind == "interrupted" && item.Status == "partial");
    }

    [Fact]
    public void Coverage_adapter_keeps_generic_uppercase_heading_blocks_intact()
    {
        const string task = """
            Проанализируй риски и дай ответ на русском.

            BR
            LONG CALL 102$ — 2 шт. ↑
            LONG PUT 83$ — 1 шт. ↓

            CNY
            LONG CALL 7.15 — 1 шт. ↑

            NG
            SHORT CALL 74$ — 3 шт. ↓
            """;

        var plan = Assert.IsType<StructuredCoveragePlan>(StructuredCoverageAdapter.TryCreate(task));

        Assert.Equal(["item-1", "item-2", "item-3"], plan.Units.Select(unit => unit.Id));
        Assert.Collection(plan.Units,
            unit => Assert.Equal("BR\nLONG CALL 102$ — 2 шт. ↑\nLONG PUT 83$ — 1 шт. ↓", unit.Title),
            unit => Assert.Equal("CNY\nLONG CALL 7.15 — 1 шт. ↑", unit.Title),
            unit => Assert.Equal("NG\nSHORT CALL 74$ — 3 шт. ↓", unit.Title));
    }

    [Fact]
    public void Coverage_adapter_refines_an_automatic_analyze_request_without_a_portfolio_specific_route()
    {
        const string task = """
            Проанализируй риски и дай ответ на русском.
            BR
            LONG CALL 102$ — 2 шт. ↑
            CNY
            LONG PUT 7.15 — 1 шт. ↓
            NG
            SHORT CALL 74$ — 3 шт. ↓
            """;

        var selection = TaskScenarioSelector.Select(task);
        var plan = StructuredCoverageAdapter.TryCreate(task);

        Assert.Equal(TaskScenarioSelectionSource.Automatic, selection.Source);
        Assert.Equal("analyze", selection.ScenarioId);
        Assert.NotNull(plan);
        Assert.Equal(3, plan.Units.Count);
    }

    [Fact]
    public void TryStart_rejects_admission_when_all_bounded_entries_are_active()
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("item-1", "First", "pending") };
        var coverage = new TaskRunCoverage(1, 0, 1, true);

        for (var index = 0; index < 64; index++)
        {
            Assert.True(registry.TryStart(plan, coverage, out var admission));
            registry.Running(admission.Run.Id);
        }

        Assert.False(registry.TryStart(plan, coverage, out var rejected));
        Assert.Null(rejected);
    }

    [Fact]
    public void TryStart_reclaims_the_oldest_terminal_entry_before_rejecting_new_work()
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("item-1", "First", "pending") };
        var pending = new TaskRunCoverage(1, 0, 1, true);
        var complete = new TaskRunCoverage(1, 1, 0, true);
        Assert.True(registry.TryStart(plan, pending, out var first));
        registry.Complete(first.Run.Id, [plan[0] with { Status = "complete" }], complete);

        for (var index = 1; index < 64; index++)
        {
            Assert.True(registry.TryStart(plan, pending, out var admission));
            registry.Running(admission.Run.Id);
        }

        Assert.True(registry.TryStart(plan, pending, out var replacement));
        Assert.NotNull(replacement);
        Assert.False(registry.TryGet(first.Run.Id, first.CapabilityKey, out _));
    }
}

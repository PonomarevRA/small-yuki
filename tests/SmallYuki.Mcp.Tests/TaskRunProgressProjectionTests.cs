using System.Text.Json;
using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class TaskRunProgressProjectionTests
{
    [Theory]
    [InlineData("complete")]
    [InlineData("partial")]
    [InlineData("failed")]
    public void Terminal_event_newer_than_snapshot_keeps_its_run_status(string terminalStatus)
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("scope", "not exposed", "pending") };
        var admission = registry.Start(plan, new TaskRunCoverage(1, 0, 1, true));
        registry.Running(admission.Run.Id);
        Assert.True(registry.TryGet(admission.Run.Id, admission.CapabilityKey, out var earlier));

        if (terminalStatus == "failed") registry.Fail(admission.Run.Id, plan, new TaskRunCoverage(1, 0, 1, true));
        else registry.Complete(admission.Run.Id, plan, new TaskRunCoverage(1, 1, terminalStatus == "partial" ? 1 : 0, true));

        Assert.True(registry.TryGetEvents(admission.Run.Id, admission.CapabilityKey, earlier.Events[^1].Sequence, out var events));
        var update = TaskRunProgressProjection.Update(earlier, Assert.Single(events));
        Assert.Equal(terminalStatus, update.Status);
        Assert.Null(update.Stage);
    }

    [Theory]
    [InlineData(CompletionStatus.Complete, "complete")]
    [InlineData(CompletionStatus.Partial, "partial")]
    public void Completed_stage_does_not_complete_the_enclosing_run(CompletionStatus status, string stageStatus)
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("scope", "not exposed", "pending") };
        var admission = registry.Start(plan, new TaskRunCoverage(1, 0, 1, true));
        registry.Running(admission.Run.Id);
        registry.UnitStarted(admission.Run.Id, "scope");
        registry.UnitCompleted(admission.Run.Id, "scope", status);

        Assert.True(registry.TryGet(admission.Run.Id, admission.CapabilityKey, out var snapshot));
        var taskEvent = snapshot.Events.Single(item => item.Kind == "unit_completed");
        var progress = TaskRunProgressProjection.Update(snapshot, taskEvent);

        Assert.Equal("running", progress.Status);
        Assert.Equal(stageStatus, progress.Stage?.Status);
        Assert.Empty(progress.Artifacts);
        Assert.False(registry.TryGetResult(admission.Run.Id, admission.CapabilityKey, out _));
    }

    [Fact]
    public void Snapshot_uses_versioned_string_statuses_and_fixed_stage_labels()
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("item-1", "Caller-owned position text", "pending") };
        var admission = registry.Start(plan, new TaskRunCoverage(1, 0, 1, true));
        registry.Running(admission.Run.Id);
        registry.UnitStarted(admission.Run.Id, "item-1");

        Assert.True(registry.TryGet(admission.Run.Id, admission.CapabilityKey, out var snapshot));
        var progress = TaskRunProgressProjection.Snapshot(snapshot);

        Assert.Equal(TaskRunProgressProjection.FormatId, progress.FormatId);
        Assert.Equal("running", progress.Status);
        Assert.Equal("Часть 1", Assert.Single(progress.Stages).Label);
        Assert.Equal("running", progress.Stages[0].Status);
        Assert.DoesNotContain("Caller-owned position text", JsonSerializer.Serialize(progress), StringComparison.Ordinal);
        Assert.Empty(progress.Artifacts);
    }

    [Fact]
    public void Update_is_replayable_and_final_artifact_remains_metadata_only()
    {
        var registry = new TaskRunRegistry();
        var plan = new[] { new WorkPlanUnit("qa", "not exposed", "pending") };
        var admission = registry.Start(plan, new TaskRunCoverage(1, 0, 1, true));
        registry.Running(admission.Run.Id);
        registry.UnitStarted(admission.Run.Id, "qa");
        var artifact = new TaskRunChatArtifact("private final answer", [], false, null, null, "chat-1", null, null, null, null);
        registry.Complete(admission.Run.Id, [plan[0] with { Status = "complete" }], new TaskRunCoverage(1, 1, 0, true), artifact);

        Assert.True(registry.TryGet(admission.Run.Id, admission.CapabilityKey, out var snapshot));
        var started = snapshot.Events.Single(taskEvent => taskEvent.Kind == "unit_started");
        var update = TaskRunProgressProjection.Update(snapshot, started);
        var completed = TaskRunProgressProjection.Snapshot(snapshot);

        Assert.Equal(started.Sequence, update.Sequence);
        Assert.Equal("unit_started", update.Kind);
        Assert.Equal("complete", update.Status);
        Assert.Equal("Проверка качества", update.Stage?.Label);
        Assert.Equal("running", update.Stage?.Status);
        var final = Assert.Single(completed.Artifacts, item => item.Kind == "final-response");
        Assert.Equal(("final-response", "available"), (final.Kind, final.Status));
        var serialized = JsonSerializer.Serialize(new { update, completed });
        Assert.DoesNotContain("private final answer", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("not exposed", serialized, StringComparison.Ordinal);
    }
}

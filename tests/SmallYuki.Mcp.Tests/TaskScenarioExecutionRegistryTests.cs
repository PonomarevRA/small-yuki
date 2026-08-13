using SmallYuki.Mcp;

namespace SmallYuki.Mcp.Tests;

public sealed class TaskScenarioExecutionRegistryTests
{
    [Fact]
    public void Progress_requires_capability_and_exposes_only_fixed_stage_metadata()
    {
        var registry = new TaskScenarioExecutionRegistry();
        Assert.True(registry.TryStart([new ScenarioExecutionStage("stage-1", "Analysis", "pending")], out var admission));

        registry.Running(admission.Execution.Id);
        registry.StageStarted(admission.Execution.Id, "stage-1", "untrusted raw model text");
        registry.StageCompleted(admission.Execution.Id, "stage-1", "untrusted raw model text", CompletionStatus.Complete);

        Assert.False(registry.GetProgress(admission.Execution.Id, "wrong", 0).Found);
        var progress = Assert.IsType<ScenarioExecutionProgress>(registry.GetProgress(admission.Execution.Id, admission.CapabilityKey, 0).Execution);
        Assert.Contains(progress.Events, item => item.Kind == "stage_started" && item.StageLabel == "Analysis");
        var serialized = System.Text.Json.JsonSerializer.Serialize(progress);
        Assert.DoesNotContain("untrusted raw model text", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(admission.CapabilityKey, serialized, StringComparison.Ordinal);
    }

    [Fact]
    public void Result_remains_separate_from_progress_until_the_execution_completes()
    {
        var registry = new TaskScenarioExecutionRegistry();
        Assert.True(registry.TryStart([new ScenarioExecutionStage("stage-1", "Analysis", "pending")], out var admission));
        var result = new TaskScenarioRunResult("analyze", "small", [], "visible scenario output", [], false);

        Assert.Null(registry.GetResult(admission.Execution.Id, admission.CapabilityKey).Result);
        registry.Complete(admission.Execution.Id, result);

        var progress = Assert.IsType<ScenarioExecutionProgress>(registry.GetProgress(admission.Execution.Id, admission.CapabilityKey, 0).Execution);
        Assert.DoesNotContain("visible scenario output", System.Text.Json.JsonSerializer.Serialize(progress), StringComparison.Ordinal);
        var artifact = Assert.IsType<ScenarioExecutionArtifact>(registry.GetResult(admission.Execution.Id, admission.CapabilityKey).Result);
        Assert.Equal("visible scenario output", artifact.FinalAnswer);
        Assert.DoesNotContain("Stages", System.Text.Json.JsonSerializer.Serialize(artifact), StringComparison.Ordinal);
    }

    [Fact]
    public void Partial_terminal_status_uses_partial_event_and_marks_later_stages_omitted()
    {
        var registry = new TaskScenarioExecutionRegistry();
        Assert.True(registry.TryStart(
            [new("stage-1", "Analysis", "pending"), new("stage-2", "Review", "pending")],
            out var admission));
        registry.Running(admission.Execution.Id);
        registry.StageStarted(admission.Execution.Id, "stage-1", "ignored");
        registry.StageCompleted(admission.Execution.Id, "stage-1", "ignored", CompletionStatus.Partial);

        registry.Complete(admission.Execution.Id, new TaskScenarioRunResult(
            "analyze", "small", [], "partial final", [], false,
            StoppedEarly: true,
            CompletionStatus: CompletionStatus.Partial));

        var progress = Assert.IsType<ScenarioExecutionProgress>(registry.GetProgress(admission.Execution.Id, admission.CapabilityKey, 0).Execution);
        Assert.Equal(ScenarioExecutionStatus.Partial, progress.Status);
        Assert.Equal("partial", progress.Events[^1].Kind);
        Assert.Equal("partial", progress.Stages[0].Status);
        Assert.Equal("omitted", progress.Stages[1].Status);
    }
}

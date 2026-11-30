namespace SmallYuki.Mcp;

/// <summary>
/// Projects private in-process task state into the stable <c>task-run-progress/v1</c> transport contract.
/// The projection is intentionally content-free: it exposes only fixed lifecycle vocabulary, accounting, and the
/// availability of the final caller-visible result. The result body remains behind the separate capability endpoint.
/// </summary>
public static class TaskRunProgressProjection
{
    public const string FormatId = "task-run-progress/v1";

    public static TaskRunProgressSnapshot Snapshot(TaskRunSnapshot snapshot) => new(
        FormatId,
        snapshot.Id,
        Status(snapshot.Status),
        Stages(snapshot.WorkPlan),
        Coverage(snapshot.Coverage),
        Artifacts(snapshot),
        snapshot.CreatedAt,
        snapshot.UpdatedAt,
        LatestSequence(snapshot.Events));

    /// <summary>Separates stage progress from run lifecycle transitions, including events newer than the snapshot.</summary>
    public static TaskRunProgressUpdate Update(TaskRunSnapshot snapshot, TaskRunEvent taskEvent) => new(
        FormatId,
        taskEvent.Sequence,
        taskEvent.At,
        SafeKind(taskEvent.Kind),
        UpdateStatus(snapshot, taskEvent),
        Stage(snapshot.WorkPlan, taskEvent.StageId, taskEvent.Status),
        Coverage(snapshot.Coverage),
        Artifacts(snapshot));

    /// <summary>Keeps stage completion local while preserving terminal run events that race a snapshot read.</summary>
    private static string UpdateStatus(TaskRunSnapshot snapshot, TaskRunEvent taskEvent)
    {
        if (!string.IsNullOrWhiteSpace(taskEvent.StageId) || taskEvent.Kind is "unit_started" or "unit_completed")
            return Status(snapshot.Status);

        return SafeStatus(taskEvent.Status);
    }

    private static IReadOnlyList<TaskRunProgressStage> Stages(IReadOnlyList<WorkPlanUnit> plan)
    {
        var stages = new TaskRunProgressStage[plan.Count];
        for (var index = 0; index < plan.Count; index++)
        {
            var unit = plan[index];
            stages[index] = new TaskRunProgressStage(unit.Id, Label(unit.Id, index), SafeStatus(unit.Status));
        }

        return stages;
    }

    private static TaskRunProgressStage? Stage(IReadOnlyList<WorkPlanUnit> plan, string? id, string? eventStatus)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        for (var index = 0; index < plan.Count; index++)
        {
            if (!string.Equals(plan[index].Id, id, StringComparison.Ordinal)) continue;
            // A replayed event must preserve the lifecycle state it actually observed,
            // rather than inherit a later complete/partial state from the current snapshot.
            return new TaskRunProgressStage(id, Label(id, index), SafeStatus(eventStatus));
        }

        return null;
    }

    private static TaskRunProgressCoverage Coverage(TaskRunCoverage coverage) =>
        new(Math.Max(0, coverage.Planned), Math.Max(0, coverage.Completed), Math.Max(0, coverage.Omitted));

    private static IReadOnlyList<TaskRunProgressArtifact> Artifacts(TaskRunSnapshot snapshot) => snapshot.HasResult
        ? [new TaskRunProgressArtifact("final-response", "final-response", "Ответ", "available")]
        : [];

    private static long LatestSequence(IReadOnlyList<TaskRunEvent> events) => events.Count == 0 ? 0 : events[^1].Sequence;

    private static string Status(TaskRunStatus status) => status switch
    {
        TaskRunStatus.Queued => "queued",
        TaskRunStatus.Running => "running",
        TaskRunStatus.Complete => "complete",
        TaskRunStatus.Partial => "partial",
        TaskRunStatus.Failed => "failed",
        _ => "failed"
    };

    private static string SafeStatus(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "queued" => "queued",
        "pending" => "pending",
        "running" => "running",
        "complete" => "complete",
        "partial" => "partial",
        "omitted" => "omitted",
        "failed" => "failed",
        _ => "failed"
    };

    private static string SafeKind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "queued" => "queued",
        "running" => "running",
        "unit_started" => "unit_started",
        "unit_completed" => "unit_completed",
        "complete" => "complete",
        "partial" => "partial",
        "failed" => "failed",
        "interrupted" => "interrupted",
        "expired" => "expired",
        _ => "status_changed"
    };

    // Keep this host vocabulary independent from caller-provided structured-unit labels and virtual model roles.
    private static string Label(string id, int position) => id switch
    {
        "scope" => "Задача",
        "decomposition" => "Планирование",
        "scout" => "Исследование",
        "architect" => "Архитектура",
        "developer" => "Разработка",
        "ui-designer" => "Интерфейс",
        "qa" => "Проверка качества",
        "critic" => "Итоговая проверка",
        "response" => "Ответ",
        _ => $"Часть {position + 1}"
    };
}

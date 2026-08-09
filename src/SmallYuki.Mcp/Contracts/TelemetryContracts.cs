namespace SmallYuki.Mcp;

/// <summary>Fixed, content-free stages emitted by opt-in local operation telemetry.</summary>
public enum YukiOperationStage
{
    ModelRequest,
    TaskOrchestration
}

/// <summary>Fixed, content-free outcomes emitted by opt-in local operation telemetry.</summary>
public enum YukiOperationOutcome
{
    Succeeded,
    Cancelled,
    Rejected,
    Failed
}

/// <summary>
/// One process-local operation timing sample. The contract deliberately contains no request, response, identifier,
/// path, source, tool, server, task, correlation value, or exception detail.
/// </summary>
public sealed record YukiOperationTelemetrySample(
    YukiOperationStage Stage,
    YukiOperationOutcome Outcome,
    long DurationMilliseconds);

/// <summary>Content-free aggregate for one fixed telemetry stage and outcome pair.</summary>
public sealed record YukiOperationTelemetryAggregate(
    YukiOperationStage Stage,
    YukiOperationOutcome Outcome,
    int Count,
    long AverageDurationMilliseconds,
    long MaximumDurationMilliseconds);

/// <summary>Safe health projection of opt-in, process-local operation telemetry.</summary>
public sealed record YukiOperationTelemetryHealth(
    bool Enabled,
    int SampleCount,
    IReadOnlyList<YukiOperationTelemetryAggregate> Aggregates)
{
    public static readonly YukiOperationTelemetryHealth Disabled = new(false, 0, []);
}

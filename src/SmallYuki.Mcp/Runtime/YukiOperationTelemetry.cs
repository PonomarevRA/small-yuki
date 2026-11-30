using SmallYuki.Observability;

namespace SmallYuki.Mcp;

/// <summary>
/// Opt-in, bounded, process-local operation telemetry. It retains only fixed stage/outcome values and elapsed time;
/// samples are never written to disk and are discarded when the host exits.
/// </summary>
public sealed class YukiOperationTelemetry(YukiOptions options, OperationJournal? journal = null)
{
    private const int SampleLimit = 128;
    private const long MaximumDurationMilliseconds = 3_600_000;
    private readonly object _sync = new();
    private readonly Queue<YukiOperationTelemetrySample> _samples = new();

    /// <summary>Operation telemetry is disabled unless the existing private metrics opt-in is enabled at startup.</summary>
    public bool IsEnabled => options.PrivateMetricsEnabled;

    /// <summary>Durable content-free observations are independent of the legacy private aggregate opt-in.</summary>
    public bool HasDurableJournal => journal?.Enabled == true;

    /// <summary>Begins a fixed stage without accepting prompts, task bodies, files or response text.</summary>
    public OperationLease? Begin(YukiOperationStage stage) => journal?.Begin(stage.ToString());

    /// <summary>Records a fixed, content-free sample only while telemetry is enabled.</summary>
    public void Record(YukiOperationStage stage, YukiOperationOutcome outcome, long durationMilliseconds)
    {
        if (!IsEnabled)
        {
            return;
        }

        lock (_sync)
        {
            _samples.Enqueue(new YukiOperationTelemetrySample(
                stage,
                outcome,
                Math.Clamp(durationMilliseconds, 0, MaximumDurationMilliseconds)));
            while (_samples.Count > SampleLimit)
            {
                _samples.Dequeue();
            }
        }
    }

    /// <summary>Returns a content-free aggregate suitable for host-local health diagnostics.</summary>
    public YukiOperationTelemetryHealth GetHealth()
    {
        if (!IsEnabled)
        {
            return YukiOperationTelemetryHealth.Disabled;
        }

        YukiOperationTelemetrySample[] samples;
        lock (_sync)
        {
            samples = _samples.ToArray();
        }
        var aggregates = samples
            .GroupBy(sample => new { sample.Stage, sample.Outcome })
            .OrderBy(group => group.Key.Stage)
            .ThenBy(group => group.Key.Outcome)
            .Select(group => new YukiOperationTelemetryAggregate(
                group.Key.Stage,
                group.Key.Outcome,
                group.Count(),
                (long)group.Average(sample => sample.DurationMilliseconds),
                group.Max(sample => sample.DurationMilliseconds)))
            .ToArray();

        return new YukiOperationTelemetryHealth(true, samples.Length, aggregates);
    }
}

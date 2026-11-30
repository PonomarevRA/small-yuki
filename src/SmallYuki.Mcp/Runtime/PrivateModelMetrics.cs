using System.Collections.Concurrent;

namespace SmallYuki.Mcp;

/// <summary>
/// Opt-in, process-local measurements for capacity tuning. Samples are never written to disk and retain only
/// fixed request kinds, lengths, timing, phase, and a fixed escalation label.
/// </summary>
public sealed class PrivateModelMetrics(YukiOptions options)
{
    private const int SampleLimit = 128;
    private readonly ConcurrentQueue<PrivateModelMetric> _samples = new();

    /// <summary>Metrics are disabled unless <c>SMALL_YUKI_PRIVATE_METRICS_ENABLED=true</c> is set at startup.</summary>
    public bool IsEnabled => options.PrivateMetricsEnabled;

    /// <summary>Returns a safe in-memory copy with no request or response content.</summary>
    public PrivateModelMetricsSnapshot Snapshot => new(IsEnabled, IsEnabled ? _samples.ToArray() : []);

    /// <summary>Accepts only the already-sanitized metric contract and ignores calls while disabled.</summary>
    public void Record(PrivateModelMetric metric)
    {
        if (!IsEnabled)
        {
            return;
        }

        _samples.Enqueue(metric);
        while (_samples.Count > SampleLimit && _samples.TryDequeue(out _))
        {
        }
    }
}

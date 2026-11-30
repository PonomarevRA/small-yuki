using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace SmallYuki.Observability;

/// <summary>Per-process nonblocking producers share one bounded on-disk journal pair across Control and all stdio hosts.</summary>
public sealed class OperationJournal : IAsyncDisposable
{
    private static readonly string Partition = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("small-yuki/content-free/v1"))).ToLowerInvariant();
    private readonly SegmentJournal? _activity;
    private readonly ActivityWriter? _activityWriter;
    private readonly TechnicalLogJournal? _technical;
    private readonly TechnicalWriter? _technicalWriter;
    private readonly string _session = Guid.NewGuid().ToString("N");
    private readonly string _source;
    private int _disposed;
    public ObservabilityOptions Options { get; }
    public string? ErrorCode { get; private set; }
    public bool Enabled => _activityWriter is not null && Volatile.Read(ref _disposed) == 0;

    /// <summary>Activates quotas once at host startup. Initialization failure disables only observations, never application work.</summary>
    public OperationJournal(ObservabilityOptions options, string source = "mcp")
    {
        Options = options;
        _source = source is "control" or "mcp" or "acp" ? source : "unknown";
        if (!options.Enabled) { ErrorCode = "disabled"; return; }
        try
        {
            _activity = new(Path.Combine(options.Directory, "agent-activity"), new() { MaxSizeBytes = options.ActivityMaxBytes, CaptureQueryPreview = false });
            _technical = new(Path.Combine(options.Directory, "technical-logs"), new() { MaxSizeBytes = options.TechnicalMaxBytes });
            _activityWriter = new(_activity, new() { MaxSizeBytes = options.ActivityMaxBytes, CaptureQueryPreview = false });
            _technicalWriter = new(_technical, new() { MaxSizeBytes = options.TechnicalMaxBytes });
        }
        catch
        {
            _activity?.Dispose(); _technical?.Dispose();
            ErrorCode = "configuration_unavailable";
        }
    }

    /// <summary>Uses safe disabled settings if host environment syntax is invalid, without leaking configuration failures.</summary>
    public static OperationJournal CreateHost(string source)
    {
        try { return new(ObservabilityOptions.FromEnvironment(), source); }
        catch { return new(new(Path.GetTempPath(), false), source) { ErrorCode = "configuration_unavailable" }; }
    }

    /// <summary>Begins only a fixed producer stage. Arbitrary caller text cannot become an operation or request summary.</summary>
    public OperationLease Begin(string stage, string? approvedServer = null, string? approvedTool = null)
    {
        if (stage is not ("ModelRequest" or "TaskOrchestration" or "OutboundMcp")) return new(null, "", "", "");
        var summary = stage switch
        {
            "ModelRequest" => "Local model request; prompt and response content omitted.",
            "TaskOrchestration" => "Task orchestration; task text, files and history omitted.",
            _ => "Approved local MCP call; arguments and result content omitted."
        };
        // Only already-allowlisted names enter here; bound them further and omit any path/control characters.
        if (stage == "OutboundMcp") summary = $"Approved MCP {Name(approvedServer)}/{Name(approvedTool)}; content omitted.";
        var id = Guid.NewGuid().ToString("N");
        Emit(stage, id, "started", null, null, summary);
        return new(this, stage, id, summary);
    }

    /// <summary>Exports only bounded identifier spelling, omitting paths, controls and arbitrary text.</summary>
    private static string Name(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-' or '.'))) return "omitted";
        return value[..Math.Min(value.Length, 32)];
    }

    /// <summary>Emits fixed metadata only; local queue exhaustion or serialization failures cannot escape into the primary result.</summary>
    internal void Emit(string stage, string operation, string phase, string? outcome, double? duration, string request)
    {
        if (!Enabled) return;
        try
        {
            var errorCode = outcome == "rejected" ? "admission_rejected" : outcome == "failed" ? "operation_failed" : null;
            var response = outcome is null ? null : new ActivityResponse($"{stage}: {outcome}; response content omitted.", ErrorCode: errorCode);
            var row = new ActivityEvent
            {
                Application = "small-yuki", Source = _source, ClientKind = _source, SessionId = _session,
                OperationId = operation, Operation = stage, Phase = phase, Outcome = outcome == "rejected" ? "failed" : outcome, DurationMs = duration,
                Request = new(stage, request), Response = response, Query = new("omitted"),
                ErrorCode = errorCode
            };
            _activityWriter!.TryAppend(new(Partition, row));
            if (phase == "finished")
                _technicalWriter?.TryAppend(new()
                {
                    Category = "SmallYuki.Operations", EventName = stage, MessageTemplate = "Operation completed with fixed outcome",
                    Message = $"{stage}: {outcome}; sensitive details omitted.",
                    Level = outcome == "failed" ? "ERROR" : outcome is "cancelled" or "rejected" ? "WARN" : "INFO",
                    OperationId = operation, SessionId = _session
                });
        }
        catch { ErrorCode = "capture_failed"; }
    }

    /// <summary>Captures durable head plus known local unreported loss under writer publication ordering.</summary>
    public ActivityStatus ActivityStatus()
    {
        if (_activityWriter is null) throw new InvalidOperationException("journal_unavailable");
        lock (_activityWriter.CommitGate) return VisibleActivity(_activity!.Status(Partition));
    }

    /// <summary>Reads the one content-free partition; filters never grant storage or caller authority.</summary>
    public ActivityRead ReadActivity(int limit, long? after, long? before, string? session, string? operation,
        Func<ActivityEvent, bool> filter, Func<ActivityStatus, bool> window)
    {
        if (_activityWriter is null) throw new InvalidOperationException("journal_unavailable");
        lock (_activityWriter.CommitGate)
        {
            var read = _activity!.Read(Partition, limit, after, before, session, operation, filter: filter, windowFilter: window);
            return read with { Status = VisibleActivity(read.Status) };
        }
    }

    /// <summary>Combines committed head health with only this producer's not-yet-persisted known loss.</summary>
    private ActivityStatus VisibleActivity(ActivityStatus durable)
    {
        var local = _activityWriter!.Health;
        return durable with { Health = durable.Health with
        {
            Dropped = checked(durable.Health.Dropped + _activityWriter.UnreportedDropped),
            Status = local.ErrorCode is null && ErrorCode is null ? durable.Health.Status : "degraded",
            ErrorCode = local.ErrorCode ?? ErrorCode ?? durable.Health.ErrorCode
        } };
    }

    /// <summary>Captures technical durable head with locally known loss and explicit unknown cross-process gauges.</summary>
    internal TechnicalLogStatus TechnicalStatus()
    {
        if (_technicalWriter is null) throw new InvalidOperationException("journal_unavailable");
        lock (_technicalWriter.CommitGate) return VisibleTechnical(_technical!.Status());
    }
    /// <summary>Reads one committed technical cursor window without admitting producer content or configuration.</summary>
    internal TechnicalLogRead ReadTechnical(TechnicalLogQuery query)
    {
        if (_technicalWriter is null) throw new InvalidOperationException("journal_unavailable");
        lock (_technicalWriter.CommitGate)
        {
            var read = _technical!.Read(query);
            return read with { Status = VisibleTechnical(read.Status) };
        }
    }
    /// <summary>Publishes technical health under the same local commit gate to avoid counting durable drops twice.</summary>
    private TechnicalLogStatus VisibleTechnical(TechnicalLogStatus durable)
    {
        var local = _technicalWriter!.Health;
        return durable with { Health = durable.Health with
        {
            DroppedTotal = durable.Health.DroppedTotal is null ? null : checked(durable.Health.DroppedTotal.Value + _technicalWriter.UnreportedDropped),
            Status = local.ErrorCode is null && ErrorCode is null ? durable.Health.Status : "degraded",
            ErrorCode = local.ErrorCode ?? ErrorCode ?? durable.Health.ErrorCode
        } };
    }

    /// <summary>Drains both queues concurrently within their bounded deadlines; disposes handles only once the workers have ended.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var activity = _activityWriter?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        var technical = _technicalWriter?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        await Task.WhenAll(activity, technical);
        if (_activityWriter is null || _activityWriter.Completion.IsCompleted) _activity?.Dispose();
        if (_technicalWriter is null || _technicalWriter.Completion.IsCompleted) _technical?.Dispose();
    }
}

/// <summary>Real producer Begin/Complete correlation; cancellation/failure cannot be inferred from elapsed time or application status.</summary>
public sealed class OperationLease : IDisposable
{
    private readonly OperationJournal? _journal;
    private readonly string _stage, _operation, _request;
    private readonly long _started = Stopwatch.GetTimestamp();
    private int _completed;
    /// <summary>Captures a monotonic start for an already accepted fixed producer stage.</summary>
    internal OperationLease(OperationJournal? journal, string stage, string operation, string request)
    { _journal = journal; _stage = stage; _operation = operation; _request = request; }

    /// <summary>Finishes exactly once with a fixed outcome; uncompleted disposal records unknown rather than inventing success.</summary>
    public void Complete(string outcome)
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0) return;
        if (outcome is not ("succeeded" or "cancelled" or "rejected" or "failed")) outcome = "unknown";
        _journal?.Emit(_stage, _operation, "finished", outcome, Stopwatch.GetElapsedTime(_started).TotalMilliseconds, _request);
    }
    public void Dispose() => Complete("unknown");
}

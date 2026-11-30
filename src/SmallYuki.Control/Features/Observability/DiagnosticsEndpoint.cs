using SmallYuki.Observability;
using System.Diagnostics;

namespace SmallYuki.Control.Features.Observability;

/// <summary>Current native process usage and bounded owned-journal disk measurement, independent of consumers.</summary>
public sealed record ServiceDiagnostics(string SchemaVersion, string Application, DateTimeOffset CollectedAt,
    ProcessDiagnostics Process, StorageDiagnostics Storage, DiagnosticsHealth Health);
public sealed record ProcessDiagnostics(int ProcessId, long? ResidentBytes, long? PeakResidentBytes, double UptimeSeconds);
public sealed record StorageDiagnostics(long? JournalBytes, long? DataBytes, string Measurement);
public sealed record DiagnosticsHealth(string Status, string? ErrorCode);

/// <summary>Reads only this service's two journal directories; the bounded disk walk is cached for five seconds.</summary>
public sealed class LocalServiceDiagnostics(string dataDirectory, Func<string?>? availability = null)
{
    private readonly object _gate = new();
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly double _initialUptime = InitialUptime();
    private long _diskMeasured;
    private long? _diskBytes;
    private string? _diskError;

    /// <summary>Returns live process memory and cached journal bytes; unknown data and failed gauges remain null.</summary>
    public ServiceDiagnostics Read()
    {
        long? resident = null, peak = null;
        string? processError = null;
        try
        {
            using var process = Process.GetCurrentProcess();
            var current = process.WorkingSet64;
            var maximum = process.PeakWorkingSet64;
            resident = current > 0 ? current : null;
            peak = maximum > 0 ? maximum : null;
            if (resident is null || peak is null) processError = "process_gauge_unavailable";
        }
        catch { processError = "process_measurement_failed"; }
        lock (_gate)
        {
            var unavailable = availability?.Invoke();
            if (unavailable is null && (_diskMeasured == 0 || Stopwatch.GetElapsedTime(_diskMeasured) >= TimeSpan.FromSeconds(5))) MeasureDisk();
            var error = unavailable ?? _diskError ?? processError;
            return new("service-diagnostics/v1", "small-yuki", DateTimeOffset.UtcNow,
                new(Environment.ProcessId, resident, peak, _initialUptime + Stopwatch.GetElapsedTime(_started).TotalSeconds),
                new(unavailable is null ? _diskBytes : null, null, "journals-only"), new(error is null ? "ok" : "degraded", error));
        }
    }

    /// <summary>Limits filesystem metadata work to 4,096 top-level files in known directories; no database or recursion is involved.</summary>
    private void MeasureDisk()
    {
        _diskMeasured = Stopwatch.GetTimestamp();
        try
        {
            long bytes = 0;
            var count = 0;
            foreach (var name in new[] { "agent-activity", "technical-logs" })
            {
                var directory = Path.Combine(dataDirectory, name);
                if (File.Exists(directory)) throw new IOException("invalid_journal_directory");
                if (!Directory.Exists(directory)) continue;
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("journal_symlink");
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    if (++count > 4096) throw new IOException("measurement_limit");
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("journal_symlink");
                    bytes = checked(bytes + new FileInfo(file).Length);
                }
            }
            _diskBytes = bytes; _diskError = null;
        }
        catch { _diskBytes = null; _diskError = "journal_measurement_failed"; }
    }

    /// <summary>Anchors process age once, then uses a monotonic elapsed clock for subsequent samples.</summary>
    private static double InitialUptime()
    {
        try { using var process = Process.GetCurrentProcess(); return Math.Max(0, (DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalSeconds); }
        catch { return 0; }
    }
}

/// <summary>Exposes native diagnostics under the existing local read boundary, with no collector configuration.</summary>
public static class DiagnosticsEndpoint
{
    public const string Route = "/api/diagnostics/v1/metrics";

    public static void Map(WebApplication app) => app.MapGet(Route, Handle).Produces<ServiceDiagnostics>();

    /// <summary>Rejects nonlocal or cross-origin callers and query parameters before measuring service resources.</summary>
    internal static IResult Handle(HttpContext context, IHostEnvironment environment, LocalServiceDiagnostics diagnostics)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!TechnicalLogEndpoint.Allowed(context, environment)) return Error(403, "forbidden", "Access forbidden.");
        if (context.Request.Query.Count != 0) return Error(400, "invalid_query", "Invalid query parameters.");
        return Results.Json(diagnostics.Read(), TechnicalLogJson.Options);
    }

    private static IResult Error(int status, string code, string message) => Results.Json(new TechnicalLogError(
        "service-diagnostics/v1", "small-yuki", new(code, message, false), null), TechnicalLogJson.Options, statusCode: status);
}

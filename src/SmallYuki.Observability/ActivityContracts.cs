using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmallYuki.Observability;

/// <summary>Portable activity metadata. Authority and target locators are retained only in the server envelope.</summary>
public sealed record ActivityEvent
{
    public string SchemaVersion { get; init; } = "agent-activity/v1";
    public string EventId { get; init; } = Guid.NewGuid().ToString("N");
    public string JournalEpoch { get; init; } = "";
    public string Sequence { get; init; } = "0";
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RecordedAt { get; init; }
    public string Application { get; init; } = "small-yuki";
    public string Source { get; init; } = "mcp";
    public string ClientKind { get; init; } = "unknown";
    public string SessionId { get; init; } = "";
    public string? AgentId { get; init; }
    public string IdentityQuality { get; init; } = "process";
    public string OperationId { get; init; } = "";
    public string Operation { get; init; } = "";
    public string Phase { get; init; } = "started";
    public string? Outcome { get; init; }
    public double? DurationMs { get; init; }
    public int? ResultCount { get; init; }
    public string? ErrorCode { get; init; }
    public ActivityQuery Query { get; init; } = new("omitted");
    public ActivityTarget? Target { get; init; }
    public ActivityRequest? Request { get; init; }
    public ActivityResponse? Response { get; init; }
}

public sealed record ActivityRequest(string Tool, string Summary);
public sealed record ActivityResponse(string Summary, int? ResultCount = null, bool Truncated = false, string? ErrorCode = null);
public sealed record ActivityQuery(string Mode, string? Fingerprint = null, bool Truncated = false, string? Preview = null);
public sealed record ActivityTarget(string Kind = "memory", string Status = "unavailable", string? NodeKey = null, string? Generation = null, string? Label = null);
public sealed record ActivityCursor(string JournalEpoch, string Sequence);
public sealed record ActivityHealth(string Status, long Dropped, int QueueItems, long QueueBytes, string? ErrorCode);
public sealed record ActivityStatus(string SchemaVersion, string JournalEpoch, long MaxSizeBytes, long UsedBytes,
    string OldestSequence, string LatestSequence, ActivityHealth Health, ActivityCursor Cursor);
public sealed record ActivityHistory(IReadOnlyList<ActivityEvent> Events, ActivityCursor Cursor, string OldestSequence, bool HasMore, bool ResetRequired = false);

/// <summary>Internal partition and target tokens never leave the server. No body, durable content ID or query preview is produced by Small Yuki.</summary>
public sealed record StoredActivity(string Partition, ActivityEvent Event, string? TargetToken = null);
public sealed record ActivityRead(IReadOnlyList<StoredActivity> Events, ActivityStatus Status, bool HasMore);

/// <summary>Service settings shared by Web and MCP. Invalid limits are rejected rather than silently replaced.</summary>
public sealed record ActivityJournalOptions
{
    public const string SectionName = "ActivityJournal";
    public long MaxSizeBytes { get; init; } = 50_000_000;
    public int QueueCapacity { get; init; } = 1024;
    public long QueueMaxBytes { get; init; } = 1_048_576;
    public int BatchBytes { get; init; } = 65_536;
    public int BatchDelayMs { get; init; } = 250;
    public bool CaptureQueryPreview { get; init; } = false;

    /// <summary>Rejects quotas, queue bounds and batches that cannot honor the event reservation.</summary>
    public void Validate()
    {
        if (MaxSizeBytes is < 65_536 or > 10_000_000_000L || QueueCapacity is < 2 or > 100_000 ||
            QueueMaxBytes is < 32_768 or > 100_000_000 || BatchBytes is < 8192 or > 65_536 || BatchDelayMs is < 1 or > 1000)
            throw new ArgumentException("Invalid ActivityJournal settings.");
    }

}

public static class ActivityJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static long Sequence(string value) => long.Parse(value, CultureInfo.InvariantCulture);
    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}

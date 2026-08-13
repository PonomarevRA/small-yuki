using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace SmallYuki.Mcp;

/// <summary>
/// Bounded in-process store for async MCP scenario progress. It intentionally separates lifecycle metadata from
/// caller/model content: snapshots and events can be safely rendered as progress, while the final artifact stays
/// behind the per-execution capability key and the dedicated result read.
/// </summary>
public sealed class TaskScenarioExecutionRegistry
{
    private const int MaximumExecutions = 32;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _admissionGate = new();

    public bool TryStart(IReadOnlyList<ScenarioExecutionStage> stages, out ScenarioExecutionAdmission admission)
    {
        lock (_admissionGate)
        {
            RemoveExpired();
            while (_entries.Count >= MaximumExecutions && TryOldestTerminal(out var oldest)) _entries.TryRemove(oldest, out _);
            if (_entries.Count >= MaximumExecutions)
            {
                admission = default!;
                return false;
            }

            var id = Guid.NewGuid().ToString("N");
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var entry = new Entry(id, Hash(key), stages, DateTimeOffset.UtcNow.Add(Lifetime));
            _entries[id] = entry;
            admission = new ScenarioExecutionAdmission(entry.Snapshot(), key);
            return true;
        }
    }

    public ScenarioExecutionProgressRead GetProgress(string id, string? capabilityKey, long after)
    {
        RemoveExpired();
        if (!_entries.TryGetValue(id, out var entry) || !entry.Accepts(capabilityKey)) return new(false, null);
        return new(true, entry.Snapshot(after));
    }

    public ScenarioExecutionResultRead GetResult(string id, string? capabilityKey)
    {
        RemoveExpired();
        if (!_entries.TryGetValue(id, out var entry) || !entry.Accepts(capabilityKey)) return new(false, null, null);
        return entry.Result();
    }

    public void Running(string id) => Update(id, ScenarioExecutionStatus.Running, "running");
    public void StageStarted(string id, string stageId, string stageLabel) => UpdateStage(id, stageId, stageLabel, "running", "stage_started");
    public void StageCompleted(string id, string stageId, string stageLabel, CompletionStatus completion) =>
        UpdateStage(id, stageId, stageLabel, completion == CompletionStatus.Complete ? "complete" : "partial", "stage_completed");
    public void Complete(string id, TaskScenarioRunResult result) =>
        Update(
            id,
            result.CompletionStatus == CompletionStatus.Complete ? ScenarioExecutionStatus.Complete : ScenarioExecutionStatus.Partial,
            result.CompletionStatus == CompletionStatus.Complete ? "complete" : "partial",
            ScenarioExecutionArtifactFrom(result));
    public void Fail(string id) => Update(id, ScenarioExecutionStatus.Failed, "failed");
    public void PartialNonTerminalExecutions()
    {
        foreach (var entry in _entries.Values) entry.PartialIfNonTerminal("interrupted");
    }

    private void Update(string id, ScenarioExecutionStatus status, string kind, ScenarioExecutionArtifact? result = null)
    {
        if (_entries.TryGetValue(id, out var entry)) entry.Update(status, kind, result);
    }

    private void UpdateStage(string id, string stageId, string stageLabel, string stageStatus, string kind)
    {
        if (_entries.TryGetValue(id, out var entry)) entry.UpdateStage(stageId, stageLabel, stageStatus, kind);
    }

    private bool TryOldestTerminal(out string id)
    {
        KeyValuePair<string, Entry>? oldest = null;
        foreach (var pair in _entries)
        {
            if (!pair.Value.IsTerminal || oldest is { } known && known.Value.CreatedAt <= pair.Value.CreatedAt) continue;
            oldest = pair;
        }
        id = oldest?.Key ?? string.Empty;
        return oldest is not null;
    }

    private void RemoveExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in _entries)
        {
            if (pair.Value.ExpiresAt > now) continue;
            if (pair.Value.PartialIfExpired(now)) continue;
            _entries.TryRemove(pair.Key, out _);
        }
    }

    private static byte[] Hash(string key) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));

    private static ScenarioExecutionArtifact ScenarioExecutionArtifactFrom(TaskScenarioRunResult result) => new(
        result.FinalAnswer,
        result.CompletionStatus,
        result.ContextWasTruncated || result.StoppedEarly || result.CompletionStatus != CompletionStatus.Complete,
        result.Stages.Count == 0 ? null : result.Stages[^1].FinishReason,
        result.ContinuationsUsed,
        result.ContinuationCap,
        result.ContinuationLimitReached);

    private sealed class Entry
    {
        private readonly object _gate = new();
        private readonly byte[] _capabilityHash;
        private readonly List<ScenarioExecutionEvent> _events = [];
        private IReadOnlyList<ScenarioExecutionStage> _stages;
        private ScenarioExecutionStatus _status = ScenarioExecutionStatus.Queued;
        private ScenarioExecutionArtifact? _result;
        private long _sequence;

        public Entry(string id, byte[] capabilityHash, IReadOnlyList<ScenarioExecutionStage> stages, DateTimeOffset expiresAt)
        {
            Id = id;
            _capabilityHash = capabilityHash;
            _stages = stages.ToArray();
            CreatedAt = DateTimeOffset.UtcNow;
            UpdatedAt = CreatedAt;
            ExpiresAt = expiresAt;
            Add("queued", "queued", null, null);
        }

        public string Id { get; }
        public DateTimeOffset CreatedAt { get; }
        public DateTimeOffset UpdatedAt { get; private set; }
        public DateTimeOffset ExpiresAt { get; private set; }
        public bool IsTerminal { get { lock (_gate) return IsTerminalStatus(_status); } }
        public bool Accepts(string? key) => !string.IsNullOrWhiteSpace(key) && CryptographicOperations.FixedTimeEquals(_capabilityHash, Hash(key));

        public ScenarioExecutionProgress Snapshot(long after = 0)
        {
            lock (_gate)
            {
                var start = 0;
                while (start < _events.Count && _events[start].Sequence <= after) start++;
                var events = start == _events.Count ? [] : _events[start..].ToArray();
                return new(Id, _status, _stages.ToArray(), events, CreatedAt, UpdatedAt);
            }
        }

        public ScenarioExecutionResultRead Result()
        {
            lock (_gate) return new(true, _status, _result);
        }

        public void Update(ScenarioExecutionStatus status, string kind, ScenarioExecutionArtifact? result)
        {
            lock (_gate)
            {
                if (IsTerminalStatus(_status)) return;
                _status = status;
                if (status == ScenarioExecutionStatus.Partial)
                {
                    _stages = MarkIncompleteStages(_stages);
                }
                _result = result;
                UpdatedAt = DateTimeOffset.UtcNow;
                Add(kind, status.ToString().ToLowerInvariant(), null, null);
            }
        }

        public void UpdateStage(string stageId, string stageLabel, string stageStatus, string kind)
        {
            lock (_gate)
            {
                if (IsTerminalStatus(_status)) return;
                var stageIndex = -1;
                for (var index = 0; index < _stages.Count; index++)
                {
                    if (string.Equals(_stages[index].Id, stageId, StringComparison.Ordinal)) { stageIndex = index; break; }
                }
                if (stageIndex < 0)
                {
                    // The corrective reviewer is a fixed optional stage and is added only once it actually begins.
                    if (!string.Equals(stageId, "corrective-review", StringComparison.Ordinal)) return;
                    var expanded = new ScenarioExecutionStage[_stages.Count + 1];
                    for (var index = 0; index < _stages.Count; index++) expanded[index] = _stages[index];
                    stageIndex = expanded.Length - 1;
                    expanded[stageIndex] = new ScenarioExecutionStage(stageId, ExecutionProgressLabels.CorrectiveReview, stageStatus);
                    _stages = expanded;
                }
                else
                {
                    var stages = _stages.ToArray();
                    stages[stageIndex] = stages[stageIndex] with { Status = stageStatus };
                    _stages = stages;
                }
                UpdatedAt = DateTimeOffset.UtcNow;
                Add(kind, stageStatus, stageId, stageIndex < _stages.Count ? _stages[stageIndex].Label : stageLabel);
            }
        }

        public void PartialIfNonTerminal(string kind)
        {
            lock (_gate)
            {
                if (IsTerminalStatus(_status)) return;
                _status = ScenarioExecutionStatus.Partial;
                _stages = MarkIncompleteStages(_stages);
                UpdatedAt = DateTimeOffset.UtcNow;
                Add(kind, "partial", null, null);
            }
        }

        public bool PartialIfExpired(DateTimeOffset now)
        {
            lock (_gate)
            {
                if (ExpiresAt > now) return false;
                if (!IsTerminalStatus(_status))
                {
                    _status = ScenarioExecutionStatus.Partial;
                    _stages = MarkIncompleteStages(_stages);
                    UpdatedAt = now;
                    ExpiresAt = now.AddMinutes(5);
                    Add("expired", "partial", null, null);
                    return true;
                }
                return false;
            }
        }

        private static bool IsTerminalStatus(ScenarioExecutionStatus status) => status is ScenarioExecutionStatus.Complete or ScenarioExecutionStatus.Partial or ScenarioExecutionStatus.Failed;
        private static IReadOnlyList<ScenarioExecutionStage> MarkIncompleteStages(IReadOnlyList<ScenarioExecutionStage> stages)
        {
            var result = new ScenarioExecutionStage[stages.Count];
            for (var index = 0; index < stages.Count; index++)
            {
                var stage = stages[index];
                result[index] = stage.Status is "pending" or "running" ? stage with { Status = "omitted" } : stage;
            }
            return result;
        }
        private void Add(string kind, string status, string? stageId, string? stageLabel) =>
            _events.Add(new ScenarioExecutionEvent(++_sequence, DateTimeOffset.UtcNow, kind, status, stageId, stageLabel));
    }
}

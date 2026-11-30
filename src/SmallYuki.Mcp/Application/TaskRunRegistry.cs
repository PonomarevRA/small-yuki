using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace SmallYuki.Mcp;

/// <summary>
/// Bounded host-local registry for visible normal-chat task lifecycle. It stores no prompt, model context, raw
/// response, workspace path, or fake agent label; normal chat remains the durable transcript authority.
/// </summary>
public sealed class TaskRunRegistry
{
    private const int MaximumRuns = 64;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<string, Entry> _runs = new(StringComparer.Ordinal);
    private readonly object _admissionGate = new();

    public TaskRunAdmission Start(IReadOnlyList<WorkPlanUnit> plan, TaskRunCoverage coverage)
    {
        if (TryStart(plan, coverage, out var admission)) return admission;
        throw new InvalidOperationException("The bounded local task-run registry is full.");
    }

    /// <summary>
    /// Atomically admits one run. A full registry rejects a new run when every retained entry is queued/running;
    /// it never evicts active work or creates a capability key that cannot be observed by the caller.
    /// </summary>
    public bool TryStart(IReadOnlyList<WorkPlanUnit> plan, TaskRunCoverage coverage, out TaskRunAdmission admission)
    {
        lock (_admissionGate)
        {
            RemoveExpired();
            // Terminal snapshots are safe to reclaim under pressure. Active entries are intentionally never removed.
            while (_runs.Count >= MaximumRuns && TryOldestTerminal(out var oldest)) _runs.TryRemove(oldest, out _);
            if (_runs.Count >= MaximumRuns)
            {
                admission = default!;
                return false;
            }

            var id = Guid.NewGuid().ToString("N");
            var capabilityKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var entry = new Entry(id, Hash(capabilityKey), plan, coverage, DateTimeOffset.UtcNow.Add(Lifetime));
            _runs[id] = entry;
            admission = new TaskRunAdmission(entry.Snapshot(), capabilityKey);
            return true;
        }
    }

    public bool TryGet(string id, string? capabilityKey, out TaskRunSnapshot snapshot)
    {
        RemoveExpired();
        if (_runs.TryGetValue(id, out var entry) && entry.Accepts(capabilityKey))
        {
            snapshot = entry.Snapshot();
            return true;
        }
        snapshot = default!;
        return false;
    }

    public bool TryGetEvents(string id, string? capabilityKey, long after, out IReadOnlyList<TaskRunEvent> events)
    {
        RemoveExpired();
        if (_runs.TryGetValue(id, out var entry) && entry.Accepts(capabilityKey))
        {
            events = entry.EventsAfter(after);
            return true;
        }
        events = [];
        return false;
    }

    /// <summary>
    /// Waits until an admitted run has an event after <paramref name="after"/>. This gives the Control SSE route a
    /// notification edge without polling the registry or retaining any request/model content in a subscriber.
    /// </summary>
    public async Task<bool> WaitForEventsAsync(string id, string? capabilityKey, long after, CancellationToken cancellationToken)
    {
        RemoveExpired();
        if (!_runs.TryGetValue(id, out var entry) || !entry.Accepts(capabilityKey)) return false;
        await entry.WaitForEventsAfterAsync(after, cancellationToken);
        return true;
    }

    /// <summary>Reads the final chat artifact only after the caller proves possession of the run capability.</summary>
    public bool TryGetResult(string id, string? capabilityKey, out TaskRunChatArtifact result)
    {
        RemoveExpired();
        if (_runs.TryGetValue(id, out var entry) && entry.Accepts(capabilityKey) && entry.TryGetResult(out result)) return true;
        result = default!;
        return false;
    }

    public void Running(string id) => Update(id, TaskRunStatus.Running, null, "running");

    /// <summary>
    /// Publishes a host-confirmed work-unit start. The visible label is derived from the stable position in the
    /// work plan, not from caller source text or a virtual model role.
    /// </summary>
    public void UnitStarted(string id, string unitId) => UpdateUnit(id, unitId, "running", "unit_started");

    /// <summary>Publishes a host-confirmed work-unit finish while the enclosing run can remain active.</summary>
    public void UnitCompleted(string id, string unitId, CompletionStatus completionStatus) =>
        UpdateUnit(id, unitId, completionStatus == CompletionStatus.Complete ? "complete" : "partial", "unit_completed");

    public void Complete(string id, IReadOnlyList<WorkPlanUnit> plan, TaskRunCoverage coverage, TaskRunChatArtifact? result = null) =>
        Update(id, coverage.Omitted > 0 ? TaskRunStatus.Partial : TaskRunStatus.Complete, (plan, coverage, result), coverage.Omitted > 0 ? "partial" : "complete");
    public void Fail(string id, IReadOnlyList<WorkPlanUnit> plan, TaskRunCoverage coverage) => Update(id, TaskRunStatus.Failed, (plan, coverage, null), "failed");

    /// <summary>Terminates queued/running runs during host shutdown instead of leaving an observable fake-running state.</summary>
    public void PartialNonTerminalRuns(string kind = "interrupted")
    {
        foreach (var entry in _runs.Values) entry.PartialIfNonTerminal(kind);
    }

    private void Update(string id, TaskRunStatus status, (IReadOnlyList<WorkPlanUnit> Plan, TaskRunCoverage Coverage, TaskRunChatArtifact? Result)? data, string kind)
    {
        if (_runs.TryGetValue(id, out var entry)) entry.Update(status, data, kind);
    }

    private void UpdateUnit(string id, string unitId, string unitStatus, string kind)
    {
        if (_runs.TryGetValue(id, out var entry)) entry.UpdateUnit(unitId, unitStatus, kind);
    }

    private bool TryOldestTerminal(out string id)
    {
        KeyValuePair<string, Entry>? oldest = null;
        foreach (var pair in _runs)
        {
            if (!pair.Value.IsTerminal || oldest is { } candidate && candidate.Value.CreatedAt <= pair.Value.CreatedAt)
            {
                continue;
            }

            oldest = pair;
        }

        id = oldest?.Key ?? string.Empty;
        return oldest is not null;
    }

    private void RemoveExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in _runs)
        {
            if (pair.Value.ExpiresAt > now) continue;
            // A non-terminal entry may have been interrupted by a stalled host. Preserve a terminal state briefly
            // so a polling tab can report it honestly before the bounded registry evicts it.
            if (pair.Value.PartialIfExpired(now)) continue;
            _runs.TryRemove(pair.Key, out _);
        }
    }

    private static byte[] Hash(string key) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));

    private sealed class Entry
    {
        private readonly object _gate = new();
        private readonly List<TaskRunEvent> _events = [];
        private TaskCompletionSource<long>? _nextEvent;
        private IReadOnlyList<WorkPlanUnit> _plan;
        private TaskRunCoverage _coverage;
        private TaskRunChatArtifact? _result;
        private TaskRunStatus _status = TaskRunStatus.Queued;
        private long _sequence;
        private readonly byte[] _capabilityHash;
        public Entry(string id, byte[] capabilityHash, IReadOnlyList<WorkPlanUnit> plan, TaskRunCoverage coverage, DateTimeOffset expiresAt)
        {
            Id = id; _capabilityHash = capabilityHash; _plan = plan; _coverage = coverage; CreatedAt = DateTimeOffset.UtcNow; UpdatedAt = CreatedAt; ExpiresAt = expiresAt;
            Add("queued");
        }
        public string Id { get; }
        public DateTimeOffset ExpiresAt { get; private set; }
        public bool Accepts(string? capabilityKey) => !string.IsNullOrWhiteSpace(capabilityKey) &&
            CryptographicOperations.FixedTimeEquals(_capabilityHash, Hash(capabilityKey));
        public DateTimeOffset CreatedAt { get; }
        public bool IsTerminal
        {
            get { lock (_gate) return IsTerminalStatus(_status); }
        }
        public DateTimeOffset UpdatedAt { get; private set; }
        public void Update(TaskRunStatus status, (IReadOnlyList<WorkPlanUnit> Plan, TaskRunCoverage Coverage, TaskRunChatArtifact? Result)? data, string kind)
        {
            lock (_gate)
            {
                if (IsTerminalStatus(_status)) return;
                _status = status;
                if (data is { } value) { _plan = value.Plan; _coverage = value.Coverage; _result = value.Result; }
                UpdatedAt = DateTimeOffset.UtcNow;
                Add(kind);
            }
        }
        public void UpdateUnit(string unitId, string unitStatus, string kind)
        {
            lock (_gate)
            {
                if (IsTerminalStatus(_status)) return;
                var index = -1;
                for (var candidate = 0; candidate < _plan.Count; candidate++)
                {
                    if (string.Equals(_plan[candidate].Id, unitId, StringComparison.Ordinal))
                    {
                        index = candidate;
                        break;
                    }
                }

                if (index < 0) return;
                var plan = _plan.ToArray();
                plan[index] = plan[index] with { Status = unitStatus };
                _plan = plan;
                var completed = 0;
                for (var candidate = 0; candidate < plan.Length; candidate++)
                {
                    if (string.Equals(plan[candidate].Status, "complete", StringComparison.Ordinal)) completed++;
                }

                _coverage = new TaskRunCoverage(plan.Length, completed, plan.Length - completed, _coverage.IsExhaustive);
                UpdatedAt = DateTimeOffset.UtcNow;
                Add(kind, unitStatus, unitId, ExecutionProgressLabels.WorkUnit(index + 1));
            }
        }
        public TaskRunSnapshot Snapshot()
        {
            lock (_gate) return new(Id, _status, _plan.ToArray(), _events.ToArray(), _coverage, CreatedAt, UpdatedAt, _result is not null);
        }
        public IReadOnlyList<TaskRunEvent> EventsAfter(long after)
        {
            lock (_gate)
            {
                var first = 0;
                while (first < _events.Count && _events[first].Sequence <= after) first++;
                if (first == _events.Count) return [];

                var events = new TaskRunEvent[_events.Count - first];
                _events.CopyTo(first, events, 0, events.Length);
                return events;
            }
        }
        public bool TryGetResult(out TaskRunChatArtifact result)
        {
            lock (_gate)
            {
                if (_result is not null) { result = _result; return true; }
                result = default!;
                return false;
            }
        }
        public Task WaitForEventsAfterAsync(long after, CancellationToken cancellationToken)
        {
            Task wait;
            lock (_gate)
            {
                if (_events.Count > 0 && _events[^1].Sequence > after) return Task.CompletedTask;
                _nextEvent ??= new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = _nextEvent.Task;
            }

            return wait.WaitAsync(cancellationToken);
        }
        public void PartialIfNonTerminal(string kind)
        {
            lock (_gate)
            {
                if (IsTerminalStatus(_status)) return;
                _status = TaskRunStatus.Partial;
                _plan = MarkIncompleteUnitsOmitted(_plan);
                _coverage = new TaskRunCoverage(_coverage.Planned, _coverage.Completed, Math.Max(0, _coverage.Planned - _coverage.Completed), _coverage.IsExhaustive);
                UpdatedAt = DateTimeOffset.UtcNow;
                Add(kind);
            }
        }
        public bool PartialIfExpired(DateTimeOffset now)
        {
            lock (_gate)
            {
                if (ExpiresAt > now) return false;
                if (!IsTerminalStatus(_status))
                {
                    _status = TaskRunStatus.Partial;
                    _plan = MarkIncompleteUnitsOmitted(_plan);
                    _coverage = new TaskRunCoverage(_coverage.Planned, _coverage.Completed, Math.Max(0, _coverage.Planned - _coverage.Completed), _coverage.IsExhaustive);
                    UpdatedAt = now;
                    ExpiresAt = now.AddMinutes(5);
                    Add("expired");
                    return true;
                }
                return false;
            }
        }
        private static bool IsTerminalStatus(TaskRunStatus status) => status is TaskRunStatus.Complete or TaskRunStatus.Partial or TaskRunStatus.Failed;
        private static IReadOnlyList<WorkPlanUnit> MarkIncompleteUnitsOmitted(IReadOnlyList<WorkPlanUnit> plan)
        {
            var updated = new WorkPlanUnit[plan.Count];
            for (var index = 0; index < plan.Count; index++)
            {
                var unit = plan[index];
                updated[index] = unit.Status == "complete" ? unit : unit with { Status = "omitted" };
            }

            return updated;
        }
        private void Add(string kind) => Add(kind, _status.ToString().ToLowerInvariant(), null, null);
        private void Add(string kind, string status, string? stageId, string? stageLabel)
        {
            _events.Add(new TaskRunEvent(++_sequence, DateTimeOffset.UtcNow, kind, status, stageId, stageLabel));
            var next = _nextEvent;
            _nextEvent = null;
            next?.TrySetResult(_sequence);
        }
    }
}

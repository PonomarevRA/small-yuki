namespace SmallYuki.Mcp;

/// <summary>
/// Serializes model generations within one host process. Separate processes intentionally do not share this gate;
/// a future loopback broker would be required to provide that stronger guarantee.
/// </summary>
public sealed class InProcessModelAdmission(YukiOptions options)
{
    private const int MaximumShortBurst = 4;
    private readonly object _sync = new();
    private readonly LinkedList<Waiter> _shortWaiters = new();
    private readonly LinkedList<Waiter> _orchestrationWaiters = new();
    private bool _active;
    private bool _maintenance;
    private int _shortBurst;

    /// <summary>Reports only the local host state and labels it explicitly as <c>in-process</c>.</summary>
    public ModelQueueStatus Status
    {
        get
        {
            lock (_sync)
            {
                return new ModelQueueStatus(_shortWaiters.Count + _orchestrationWaiters.Count, _active ? 1 : 0, options.QueueLimit);
            }
        }
    }

    /// <summary>Reserves an idle host for model replacement; new generations fail clearly until the lease is released.</summary>
    public IDisposable? TryBeginMaintenance()
    {
        lock (_sync)
        {
            if (_maintenance || _active || _shortWaiters.Count + _orchestrationWaiters.Count != 0) return null;
            _maintenance = true;
            return new MaintenanceLease(this);
        }
    }

    /// <summary>Releases maintenance exactly once even when multiple cleanup paths dispose a lease.</summary>
    private sealed class MaintenanceLease(InProcessModelAdmission owner) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            lock (owner._sync) owner._maintenance = false;
        }
    }

    /// <summary>
    /// Runs one generation after bounded local admission. Active work is never preempted; pending short work is
    /// favored, with a bounded burst so a pending orchestration stage eventually progresses.
    /// </summary>
    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> execute,
        CancellationToken cancellationToken,
        ModelAdmissionPriority priority = ModelAdmissionPriority.Short)
    {
        ArgumentNullException.ThrowIfNull(execute);
        var acquiredImmediately = false;
        Waiter? waiter = null;
        lock (_sync)
        {
            if (_maintenance) throw new InvalidOperationException("Модель переключается. Дождитесь готовности и повторите запрос.");
            if (!_active)
            {
                _active = true;
                acquiredImmediately = true;
            }
            else
            {
                if (_shortWaiters.Count + _orchestrationWaiters.Count >= options.QueueLimit)
                {
                    throw new InvalidOperationException($"The local in-process model queue is full (limit: {options.QueueLimit}).");
                }

                waiter = new Waiter(priority);
                var queue = priority == ModelAdmissionPriority.Short ? _shortWaiters : _orchestrationWaiters;
                waiter.Node = queue.AddLast(waiter);
            }
        }

        try
        {
            if (!acquiredImmediately)
            {
                await waiter!.Completion.Task.WaitAsync(cancellationToken);
            }

            return await execute(cancellationToken);
        }
        finally
        {
            FinishOrCancel(acquiredImmediately, waiter);
        }
    }

    /// <summary>
    /// Resolves cancellation and admission under one lock so a cancelled newly admitted waiter cannot strand the active slot.
    /// </summary>
    /// <param name="immediate">Whether this request originally owned the generation slot.</param>
    /// <param name="waiter">Queued request, or null for immediate ownership.</param>
    private void FinishOrCancel(bool immediate, Waiter? waiter)
    {
        Waiter? next;
        lock (_sync)
        {
            if (!immediate && waiter?.WasAdmitted != true)
            {
                if (waiter?.Node?.List is not null) waiter.Node.List.Remove(waiter.Node);
                if (waiter is not null) waiter.Node = null;
                return;
            }
            next = TakeNextWaiter();
            if (next is null)
            {
                _active = false;
                _shortBurst = 0;
                return;
            }
            next.WasAdmitted = true;
        }
        next.Completion.TrySetResult();
    }

    private Waiter? TakeNextWaiter()
    {
        LinkedList<Waiter> queue;
        if (_shortWaiters.Count > 0 && (_orchestrationWaiters.Count == 0 || _shortBurst < MaximumShortBurst))
        {
            queue = _shortWaiters;
            _shortBurst++;
        }
        else if (_orchestrationWaiters.Count > 0)
        {
            queue = _orchestrationWaiters;
            _shortBurst = 0;
        }
        else
        {
            return null;
        }

        var waiter = queue.First!.Value;
        queue.RemoveFirst();
        waiter.Node = null;
        return waiter;
    }

    private sealed class Waiter(ModelAdmissionPriority priority)
    {
        public ModelAdmissionPriority Priority { get; } = priority;
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node { get; set; }
        public bool WasAdmitted { get; set; }
    }
}

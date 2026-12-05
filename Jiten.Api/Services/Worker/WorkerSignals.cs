using System.Collections.Concurrent;

namespace Jiten.Api.Services.Worker;

/// <summary>In-process fan-out of queue events; the Redis queue feeds it from pub/sub so every instance sees every event.</summary>
public sealed class WorkerSignals
{
    private TaskCompletionSource _jobs = NewSource();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<OutcomeWaiter, byte>> _waiters = new();
    private Func<string, Task>? _failureListener;

    /// <summary>Read before checking the queue, so a job enqueued between the check and the wait still wakes the caller.</summary>
    public Task NextJobsSignal => Volatile.Read(ref _jobs).Task;

    public void SignalJobs() => Interlocked.Exchange(ref _jobs, NewSource()).TrySetResult();

    public OutcomeWaiter Register(string jobId)
    {
        var waiter = new OutcomeWaiter(this, jobId);
        _waiters.GetOrAdd(jobId, _ => new ConcurrentDictionary<OutcomeWaiter, byte>())[waiter] = 0;
        return waiter;
    }

    public void SignalOutcome(string jobId, WorkerJobSignal signal)
    {
        if (!_waiters.TryRemove(jobId, out var set)) return;
        foreach (var waiter in set.Keys) waiter.Complete(signal);
    }

    /// <summary>Runs on every instance for every job that ended failed, so the listener must be idempotent.</summary>
    public void ListenForFailures(Func<string, Task> listener) => Volatile.Write(ref _failureListener, listener);

    /// <summary>Wakes the job's waiters, then completes once the failure listener has handled the job.</summary>
    public Task SignalFailedAsync(string jobId)
    {
        SignalOutcome(jobId, WorkerJobSignal.Failed);
        return Volatile.Read(ref _failureListener)?.Invoke(jobId) ?? Task.CompletedTask;
    }

    private void Unregister(OutcomeWaiter waiter)
    {
        if (!_waiters.TryGetValue(waiter.JobId, out var set)) return;
        set.TryRemove(waiter, out _);
        if (set.IsEmpty) _waiters.TryRemove(new KeyValuePair<string, ConcurrentDictionary<OutcomeWaiter, byte>>(waiter.JobId, set));
    }

    private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public sealed class OutcomeWaiter : IDisposable
    {
        private readonly WorkerSignals _owner;
        private readonly TaskCompletionSource<WorkerJobSignal> _source = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal OutcomeWaiter(WorkerSignals owner, string jobId)
        {
            _owner = owner;
            JobId = jobId;
        }

        public string JobId { get; }
        public Task<WorkerJobSignal> Outcome => _source.Task;

        internal void Complete(WorkerJobSignal signal) => _source.TrySetResult(signal);

        public void Dispose() => _owner.Unregister(this);
    }
}

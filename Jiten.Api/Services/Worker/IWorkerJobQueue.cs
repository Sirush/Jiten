namespace Jiten.Api.Services.Worker;

public interface IWorkerJobQueue
{
    WorkerSignals Signals { get; }

    /// <summary>Joins an existing job with the same id and raises its class when the new one is higher; the cap applies only to new jobs. The offset in milliseconds is added to the score.</summary>
    Task<EnqueueOutcome> EnqueueAsync(WorkerJobSpec job, WorkerJobClass jobClass, WorkerRequester? requester, bool bypassCap = false,
                                      long scoreOffsetMs = 0);

    /// <summary>Requeues expired leases first, then takes jobs from the highest class that has any for these lanes. Only sentences batch: a batch holds one class, runs of sentence jobs in score order, and stops before the first word.</summary>
    Task<IReadOnlyList<LeasedWorkerJob>> LeaseAsync(string workerId, IReadOnlyCollection<string> lanes, int max);

    /// <summary>Starts hearing queue events from every instance; later calls do nothing.</summary>
    Task SubscribeAsync();

    Task<WorkerJobState> GetStateAsync(string jobId);

    /// <summary>States in the order of the ids, read in one round of requests.</summary>
    Task<IReadOnlyList<WorkerJobState>> GetStatesAsync(IReadOnlyList<string> jobIds);

    /// <summary>True when the job's last failure was the worker refusing it rather than its attempts running out; false once the failure cooldown has passed.</summary>
    Task<bool> WasRejectedAsync(string jobId);

    Task<bool> IsLeasedToAsync(string jobId, string workerId);

    /// <summary>Removes the job, parks the bytes for waiters on any instance and signals them; returns the job's target, or null when the job is not leased to this worker.</summary>
    Task<string?> CompleteAsync(string jobId, string workerId, byte[] result);

    /// <summary>A job that will not run again is signalled as failed on every instance; see <see cref="WorkerSignals.SignalFailedAsync"/>.</summary>
    Task<bool> FailAsync(string jobId, string workerId, bool retryable);

    /// <summary>Returns a job leased to a connection that is gone; the attempt is not counted.</summary>
    Task<bool> ReleaseAsync(string jobId, string workerId);

    Task<bool> ExtendAsync(string jobId, string workerId, int leaseSeconds);

    Task DemoteToSoonAsync(string jobId);

    Task<byte[]?> GetParkedResultAsync(string jobId);

    Task<bool> IsParkedAsync(string jobId);

    /// <summary>Queued jobs only; leased ones are not counted.</summary>
    Task<long> GetQueuedCountAsync(string lane, WorkerJobClass jobClass);

    Task RecordPollAsync(IReadOnlyCollection<string> lanes);

    Task<bool> IsLaneLiveAsync(string lane);
}

using Jiten.Api.Services.Worker;
using Microsoft.Extensions.Options;

namespace Jiten.Parser.Tests.Integration.Infrastructure;

/// <summary>Single-process stand-in for the Redis queue; its scoring must match the enqueue script's.</summary>
public sealed class InMemoryWorkerJobQueue(IOptions<WorkerOptions> options, TimeProvider time) : IWorkerJobQueue
{
    private readonly WorkerOptions _options = options.Value;
    private readonly object _lock = new();
    private readonly Dictionary<string, Job> _jobs = new();
    private readonly Dictionary<string, HashSet<string>> _outstanding = new();
    private readonly Dictionary<string, List<long>> _recent = new();
    private readonly Dictionary<string, long> _failedUntil = new();
    private readonly HashSet<string> _rejected = new();
    private readonly Dictionary<string, (byte[] Bytes, long Until)> _parked = new();
    private readonly Dictionary<string, long> _liveUntil = new();

    public WorkerSignals Signals { get; } = new();

    private long Now => time.GetUtcNow().ToUnixTimeMilliseconds();

    public Task<EnqueueOutcome> EnqueueAsync(WorkerJobSpec job, WorkerJobClass jobClass, WorkerRequester? requester, bool bypassCap = false,
                                             long scoreOffsetMs = 0)
    {
        EnqueueOutcome outcome;
        var signal = false;
        lock (_lock)
        {
            var now = Now;
            PruneSoon(job.Lane, now);

            if (_failedUntil.TryGetValue(job.Id, out var until) && until > now)
                return Task.FromResult(EnqueueOutcome.RecentlyFailed);

            var recent = 0;
            List<long>? recentList = null;
            if (requester != null)
            {
                recentList = _recent.TryGetValue(requester.Id, out var list) ? list : _recent[requester.Id] = [];
                recentList.RemoveAll(t => t <= now - _options.SpamWindowSeconds * 1000L);
                recent = recentList.Count;
            }

            var score = Score(now, requester, recent) + scoreOffsetMs;

            if (_jobs.TryGetValue(job.Id, out var existing))
            {
                if (jobClass > existing.Class)
                {
                    existing.Class = jobClass;
                    existing.Score = score;
                    signal = existing.State == WorkerJobState.Queued;
                }
                outcome = EnqueueOutcome.Joined;
            }
            else
            {
                if (requester != null && !bypassCap)
                {
                    var set = _outstanding.TryGetValue(requester.Id, out var s) ? s : _outstanding[requester.Id] = [];
                    set.RemoveWhere(id => !_jobs.ContainsKey(id));
                    if (set.Count >= WorkerJobScoring.OutstandingCap(requester, _options))
                        return Task.FromResult(EnqueueOutcome.CapExceeded);
                    set.Add(job.Id);
                }

                _jobs[job.Id] = new Job
                {
                    Id = job.Id, Kind = job.Kind, Lane = job.Lane, Payload = job.PayloadJson, Target = job.Target, Class = jobClass,
                    Score = score, State = WorkerJobState.Queued
                };
                signal = true;
                outcome = EnqueueOutcome.Created;
            }

            recentList?.Add(now);
        }

        if (signal) Signals.SignalJobs();
        return Task.FromResult(outcome);
    }

    public async Task<IReadOnlyList<LeasedWorkerJob>> LeaseAsync(string workerId, IReadOnlyCollection<string> lanes, int max)
    {
        var failed = new List<string>();
        var leased = new List<LeasedWorkerJob>();
        lock (_lock)
        {
            var now = Now;
            foreach (var job in _jobs.Values.Where(j => j.State == WorkerJobState.Leased && j.LeaseUntil <= now).ToList())
            {
                if (job.Attempts >= _options.MaxAttempts)
                {
                    MarkFailed(job.Id, now, rejected: false);
                    failed.Add(job.Id);
                }
                else
                {
                    job.State = WorkerJobState.Queued;
                    job.Worker = null;
                }
            }

            foreach (var lane in lanes) PruneSoon(lane, now);

            foreach (var jobClass in new[] { WorkerJobClass.Waiting, WorkerJobClass.Soon, WorkerJobClass.Bulk })
            {
                var take = WorkerJobScoring.LeaseBatch(jobClass, max, _options);
                var ordered = _jobs.Values
                                   .Where(j => j.State == WorkerJobState.Queued && j.Class == jobClass && lanes.Contains(j.Lane))
                                   .OrderBy(j => j.Score).ThenBy(j => j.Id, StringComparer.Ordinal)
                                   .ToList();
                if (ordered.Count == 0) continue;

                var picked = ordered.Take(take).ToList();

                foreach (var job in picked)
                {
                    job.State = WorkerJobState.Leased;
                    job.Worker = workerId;
                    job.Attempts++;
                    job.LeaseUntil = now + _options.LeaseSeconds * 1000L;
                    leased.Add(new LeasedWorkerJob(job.Id, job.Kind, job.Payload, _options.LeaseSeconds));
                }
                break;
            }
        }

        foreach (var id in failed) await Signals.SignalFailedAsync(id);
        return leased;
    }

    public Task SubscribeAsync() => Task.CompletedTask;

    public Task<WorkerJobState> GetStateAsync(string jobId)
    {
        lock (_lock)
            return Task.FromResult(StateOf(jobId));
    }

    public Task<IReadOnlyList<WorkerJobState>> GetStatesAsync(IReadOnlyList<string> jobIds)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<WorkerJobState>>(jobIds.Select(StateOf).ToList());
    }

    public Task<bool> WasRejectedAsync(string jobId)
    {
        lock (_lock)
            return Task.FromResult(_rejected.Contains(jobId) && _failedUntil.TryGetValue(jobId, out var until) && until > Now);
    }

    private WorkerJobState StateOf(string jobId) => _jobs.TryGetValue(jobId, out var job) ? job.State : WorkerJobState.None;

    public Task<bool> IsLeasedToAsync(string jobId, string workerId)
    {
        lock (_lock)
            return Task.FromResult(IsLeasedTo(jobId, workerId, out _));
    }

    public Task<string?> CompleteAsync(string jobId, string workerId, byte[] result)
    {
        string target;
        lock (_lock)
        {
            if (!IsLeasedTo(jobId, workerId, out var job)) return Task.FromResult<string?>(null);
            _jobs.Remove(jobId);
            _parked[jobId] = (result, Now + _options.ResultParkSeconds * 1000L);
            target = job.Target;
        }

        Signals.SignalOutcome(jobId, WorkerJobSignal.Done);
        return Task.FromResult<string?>(target);
    }

    public async Task<bool> FailAsync(string jobId, string workerId, bool retryable)
    {
        var failed = false;
        lock (_lock)
        {
            if (!IsLeasedTo(jobId, workerId, out var job)) return false;
            if (retryable && job.Attempts < _options.MaxAttempts)
            {
                job.State = WorkerJobState.Queued;
                job.Worker = null;
            }
            else
            {
                MarkFailed(jobId, Now, rejected: !retryable);
                failed = true;
            }
        }

        if (failed) await Signals.SignalFailedAsync(jobId);
        else Signals.SignalJobs();
        return true;
    }

    public Task<bool> ReleaseAsync(string jobId, string workerId)
    {
        lock (_lock)
        {
            if (!IsLeasedTo(jobId, workerId, out var job)) return Task.FromResult(false);
            job.State = WorkerJobState.Queued;
            job.Worker = null;
            job.Attempts--;
        }

        Signals.SignalJobs();
        return Task.FromResult(true);
    }

    public Task<bool> ExtendAsync(string jobId, string workerId, int leaseSeconds)
    {
        lock (_lock)
        {
            if (!IsLeasedTo(jobId, workerId, out var job)) return Task.FromResult(false);
            job.LeaseUntil = Now + leaseSeconds * 1000L;
            return Task.FromResult(true);
        }
    }

    public Task DemoteToSoonAsync(string jobId)
    {
        lock (_lock)
        {
            if (_jobs.TryGetValue(jobId, out var job) && job.Class == WorkerJobClass.Waiting)
                job.Class = WorkerJobClass.Soon;
        }
        return Task.CompletedTask;
    }

    public Task<byte[]?> GetParkedResultAsync(string jobId)
    {
        lock (_lock)
            return Task.FromResult(_parked.TryGetValue(jobId, out var parked) && parked.Until > Now ? parked.Bytes : null);
    }

    public Task<bool> IsParkedAsync(string jobId)
    {
        lock (_lock)
            return Task.FromResult(_parked.TryGetValue(jobId, out var parked) && parked.Until > Now);
    }

    public Task<long> GetQueuedCountAsync(string lane, WorkerJobClass jobClass)
    {
        lock (_lock)
            return Task.FromResult((long)_jobs.Values.Count(j => j.Lane == lane && j.Class == jobClass && j.State == WorkerJobState.Queued));
    }

    public Task RecordPollAsync(IReadOnlyCollection<string> lanes)
    {
        lock (_lock)
        {
            var until = Now + _options.LiveWindowSeconds * 1000L;
            foreach (var lane in lanes) _liveUntil[lane] = until;
        }
        return Task.CompletedTask;
    }

    public Task<bool> IsLaneLiveAsync(string lane)
    {
        lock (_lock)
            return Task.FromResult(_liveUntil.TryGetValue(lane, out var until) && until > Now);
    }

    private long Score(long now, WorkerRequester? requester, int recentJobs) =>
        requester == null ? now : now + WorkerJobScoring.HandicapMs(requester.Tier, _options) + WorkerJobScoring.PenaltyMs(_options) * recentJobs;

    private bool IsLeasedTo(string jobId, string workerId, out Job job)
    {
        if (_jobs.TryGetValue(jobId, out job!) && job.State == WorkerJobState.Leased && job.Worker == workerId) return true;
        job = null!;
        return false;
    }

    private void MarkFailed(string jobId, long now, bool rejected)
    {
        _jobs.Remove(jobId);
        _failedUntil[jobId] = now + _options.FailedCooldownSeconds * 1000L;
        if (rejected) _rejected.Add(jobId);
        else _rejected.Remove(jobId);
    }

    private void PruneSoon(string lane, long now)
    {
        var cutoff = now - _options.SoonMaxAgeSeconds * 1000L;
        foreach (var job in _jobs.Values.Where(j => j.Lane == lane && j.Class == WorkerJobClass.Soon
                                                    && j.State == WorkerJobState.Queued && j.Score <= cutoff).ToList())
            _jobs.Remove(job.Id);
    }

    private sealed class Job
    {
        public required string Id { get; init; }
        public required string Kind { get; init; }
        public required string Lane { get; init; }
        public required string Payload { get; init; }
        public required string Target { get; init; }
        public WorkerJobClass Class { get; set; }
        public long Score { get; set; }
        public int Attempts { get; set; }
        public WorkerJobState State { get; set; }
        public string? Worker { get; set; }
        public long LeaseUntil { get; set; }
    }
}

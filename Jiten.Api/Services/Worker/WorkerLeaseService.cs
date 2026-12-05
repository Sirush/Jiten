using Microsoft.Extensions.Options;

namespace Jiten.Api.Services.Worker;

public sealed class WorkerLeaseService(IWorkerJobQueue queue, IOptions<WorkerOptions> options, TimeProvider time)
{
    private static readonly TimeSpan LeasePollInterval = TimeSpan.FromSeconds(2);
    private const int MaxLeaseBatch = 32;

    private readonly WorkerOptions _options = options.Value;

    /// <summary>A poll the worker abandoned never keeps a job: jobs leased as the abort lands go back unchanged.</summary>
    public async Task<IReadOnlyList<LeasedWorkerJob>> HoldAsync(string workerId, IReadOnlyCollection<string> lanes, int max, int waitSeconds,
                                                              CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 0, _options.MaxLeaseWaitSeconds));
        var liveRefresh = TimeSpan.FromSeconds(_options.LiveWindowSeconds / 3.0);
        DateTimeOffset? liveRecordedAt = null;
        max = Math.Clamp(max, 1, MaxLeaseBatch);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var wake = queue.Signals.NextJobsSignal;
            if (lanes.Count > 0)
            {
                var now = time.GetUtcNow();
                if (liveRecordedAt == null || now - liveRecordedAt >= liveRefresh)
                {
                    await queue.RecordPollAsync(lanes);
                    liveRecordedAt = now;
                }

                var jobs = await queue.LeaseAsync(workerId, lanes, max);
                if (jobs.Count > 0)
                {
                    if (!ct.IsCancellationRequested) return jobs;
                    foreach (var job in jobs) await queue.ReleaseAsync(job.Id, workerId);
                    ct.ThrowIfCancellationRequested();
                }
            }

            var remaining = deadline - time.GetUtcNow();
            if (remaining <= TimeSpan.Zero) return [];

            try
            {
                await wake.WaitAsync(remaining < LeasePollInterval ? remaining : LeasePollInterval, time, ct);
            }
            catch (TimeoutException)
            {
            }
        }
    }
}

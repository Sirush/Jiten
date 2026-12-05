using FluentAssertions;
using Jiten.Api.Services.Worker;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Jiten.Tests.Worker;

public class WorkerLeaseHoldTests
{
    private static readonly string[] VoiceA = ["a"];

    private static WorkerJobSpec Job(string id) => new(id, WorkerJobKinds.SpeechWord, "a", "{}");

    private static InMemoryWorkerJobQueue NewQueue() => new(Options.Create(new WorkerOptions()), TimeProvider.System);

    private static WorkerLeaseService NewLeases(IWorkerJobQueue queue) => new(queue, Options.Create(new WorkerOptions()), new FakeTimeProvider());

    [Fact]
    public async Task AbortedPoll_LeasesNothing()
    {
        var queue = NewQueue();
        await queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);
        var leases = NewLeases(queue);

        var act = () => leases.HoldAsync("w1", VoiceA, 1, 5, new CancellationToken(true));

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await queue.GetStateAsync("x")).Should().Be(WorkerJobState.Queued);
    }

    [Fact]
    public async Task AbortSeenAfterAssignment_PutsTheJobBack()
    {
        using var cts = new CancellationTokenSource();
        var queue = new AbortingQueue(NewQueue(), cts);
        await queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);
        var leases = NewLeases(queue);

        var act = () => leases.HoldAsync("w1", VoiceA, 1, 5, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await queue.GetStateAsync("x")).Should().Be(WorkerJobState.Queued);
        (await queue.LeaseAsync("w2", VoiceA, 1)).Should().ContainSingle();
    }

    private sealed class AbortingQueue(IWorkerJobQueue inner, CancellationTokenSource abort) : IWorkerJobQueue
    {
        public WorkerSignals Signals => inner.Signals;

        public Task<EnqueueOutcome> EnqueueAsync(WorkerJobSpec job, WorkerJobClass jobClass, WorkerRequester? requester, bool bypassCap = false,
                                                 long scoreOffsetMs = 0) =>
            inner.EnqueueAsync(job, jobClass, requester, bypassCap, scoreOffsetMs);

        public async Task<IReadOnlyList<LeasedWorkerJob>> LeaseAsync(string workerId, IReadOnlyCollection<string> voices, int max)
        {
            var jobs = await inner.LeaseAsync(workerId, voices, max);
            await abort.CancelAsync();
            return jobs;
        }

        public Task SubscribeAsync() => inner.SubscribeAsync();
        public Task<WorkerJobState> GetStateAsync(string jobId) => inner.GetStateAsync(jobId);
        public Task<IReadOnlyList<WorkerJobState>> GetStatesAsync(IReadOnlyList<string> jobIds) => inner.GetStatesAsync(jobIds);
        public Task<bool> WasRejectedAsync(string jobId) => inner.WasRejectedAsync(jobId);
        public Task<bool> IsLeasedToAsync(string jobId, string workerId) => inner.IsLeasedToAsync(jobId, workerId);
        public Task<string?> CompleteAsync(string jobId, string workerId, byte[] result) => inner.CompleteAsync(jobId, workerId, result);
        public Task<bool> FailAsync(string jobId, string workerId, bool retryable) => inner.FailAsync(jobId, workerId, retryable);
        public Task<bool> ReleaseAsync(string jobId, string workerId) => inner.ReleaseAsync(jobId, workerId);
        public Task<bool> ExtendAsync(string jobId, string workerId, int leaseSeconds) => inner.ExtendAsync(jobId, workerId, leaseSeconds);
        public Task DemoteToSoonAsync(string jobId) => inner.DemoteToSoonAsync(jobId);
        public Task<byte[]?> GetParkedResultAsync(string jobId) => inner.GetParkedResultAsync(jobId);
        public Task<bool> IsParkedAsync(string jobId) => inner.IsParkedAsync(jobId);
        public Task<long> GetQueuedCountAsync(string lane, WorkerJobClass jobClass) => inner.GetQueuedCountAsync(lane, jobClass);
        public Task RecordPollAsync(IReadOnlyCollection<string> lanes) => inner.RecordPollAsync(lanes);
        public Task<bool> IsLaneLiveAsync(string lane) => inner.IsLaneLiveAsync(lane);
    }
}

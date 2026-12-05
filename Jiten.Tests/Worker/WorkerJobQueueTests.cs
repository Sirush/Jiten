using System.Collections.Concurrent;
using FluentAssertions;
using Jiten.Api.Services.Worker;

namespace Jiten.Tests.Worker;

public class WorkerJobQueueTests
{
    private static readonly string[] VoiceA = ["a"];

    private static WorkerJobSpec Job(string id, string voice = "a") =>
        new(id, WorkerJobKinds.SpeechWord, voice, $"{{\"voice\":\"{voice}\",\"text\":\"{id}\"}}");

    private static WorkerJobSpec Sentence(string id, string voice = "a") =>
        new(id, WorkerJobKinds.SpeechSentence, voice, $"{{\"voice\":\"{voice}\",\"text\":\"{id}\"}}");

    private static async Task EnqueueInOrderAsync(WorkerQueueHarness h, WorkerJobClass jobClass, params WorkerJobSpec[] jobs)
    {
        foreach (var job in jobs)
        {
            h.Time.Advance(TimeSpan.FromMilliseconds(1));
            await h.Queue.EnqueueAsync(job, jobClass, null);
        }
    }

    private static async Task<List<string>> LeaseIdsAsync(WorkerQueueHarness h, int max = 4) =>
        (await h.Queue.LeaseAsync("w", VoiceA, max)).Select(j => j.Id).ToList();

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task WordFirst_BatchesWithTheSentencesBehindIt(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await EnqueueInOrderAsync(h, WorkerJobClass.Soon, Job("w1"), Sentence("s1"), Sentence("s2"));

        (await LeaseIdsAsync(h)).Should().Equal("w1", "s1", "s2");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task WordsAndSentences_BatchTogetherInQueueOrder(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation, new WorkerOptions { BulkLeaseBatch = 3 });
        await EnqueueInOrderAsync(h, WorkerJobClass.Bulk, Sentence("s1"), Job("w1"), Job("w2"), Sentence("s2"), Job("w3"));

        (await LeaseIdsAsync(h)).Should().Equal("s1", "w1", "w2");
        (await LeaseIdsAsync(h)).Should().Equal("s2", "w3");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task WaitingWords_StillLeaseOneAtATime(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await EnqueueInOrderAsync(h, WorkerJobClass.Waiting, Job("w1"), Job("w2"));

        (await LeaseIdsAsync(h)).Should().Equal("w1");
        (await LeaseIdsAsync(h)).Should().Equal("w2");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task AllSentences_BatchUpToTheClassLimit(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await EnqueueInOrderAsync(h, WorkerJobClass.Soon, Sentence("s1"), Sentence("s2"), Sentence("s3"), Sentence("s4"), Sentence("s5"));

        (await LeaseIdsAsync(h, max: 10)).Should().Equal("s1", "s2", "s3", "s4");
        (await LeaseIdsAsync(h, max: 10)).Should().Equal("s5");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task WaitingSentences_StillLeaseOneAtATime(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await EnqueueInOrderAsync(h, WorkerJobClass.Waiting, Sentence("s1"), Sentence("s2"));

        (await LeaseIdsAsync(h)).Should().Equal("s1");
        (await LeaseIdsAsync(h)).Should().Equal("s2");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task ScoreOffset_OrdersJobsEnqueuedInTheSameMillisecond(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        await h.Queue.EnqueueAsync(Job("z"), WorkerJobClass.Bulk, null, scoreOffsetMs: 0);
        await h.Queue.EnqueueAsync(Job("m"), WorkerJobClass.Bulk, null, scoreOffsetMs: 1);
        await h.Queue.EnqueueAsync(Job("a"), WorkerJobClass.Bulk, null, scoreOffsetMs: 2);

        (await LeaseIdsAsync(h)).Should().Equal("z", "m", "a");
    }

    private static WorkerRequester Guest(string id) => new(id, RequesterTier.Guest);
    private static WorkerRequester User(string id) => new(id, RequesterTier.User);
    private static WorkerRequester Plus(string id) => new(id, RequesterTier.Plus);

    private static async Task<List<string>> DrainAsync(IWorkerJobQueue queue, int max = 1, string worker = "w1")
    {
        var order = new List<string>();
        while (true)
        {
            var jobs = await queue.LeaseAsync(worker, VoiceA, max);
            if (jobs.Count == 0) return order;
            order.AddRange(jobs.Select(j => j.Id));
        }
    }

    private static async Task<WorkerJobSignal> AwaitSignal(WorkerSignals.OutcomeWaiter waiter) =>
        await waiter.Outcome.WaitAsync(TimeSpan.FromSeconds(5));

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task HigherClass_IsAlwaysServedFirst(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        await h.Queue.EnqueueAsync(Job("bulk"), WorkerJobClass.Bulk, null);
        h.Time.Advance(TimeSpan.FromMilliseconds(1));
        await h.Queue.EnqueueAsync(Job("soon"), WorkerJobClass.Soon, null);
        h.Time.Advance(TimeSpan.FromMilliseconds(1));
        await h.Queue.EnqueueAsync(Job("waiting"), WorkerJobClass.Waiting, null);

        (await DrainAsync(h.Queue, max: 5)).Should().Equal("waiting", "soon", "bulk");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task TierHandicap_OrdersJobsInsideAClass(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        await h.Queue.EnqueueAsync(Job("guest"), WorkerJobClass.Waiting, Guest("ip1"));
        h.Time.Advance(TimeSpan.FromMilliseconds(1000));
        await h.Queue.EnqueueAsync(Job("user"), WorkerJobClass.Waiting, User("u1"));
        h.Time.Advance(TimeSpan.FromMilliseconds(800));
        await h.Queue.EnqueueAsync(Job("plus"), WorkerJobClass.Waiting, Plus("p1"));

        (await DrainAsync(h.Queue)).Should().Equal("user", "plus", "guest");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task RecentJobs_PushARequesterBehindAFirstRequest(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        await h.Queue.EnqueueAsync(Job("a1"), WorkerJobClass.Waiting, Guest("spammer"));
        await h.Queue.EnqueueAsync(Job("a2"), WorkerJobClass.Waiting, Guest("spammer"));
        await h.Queue.EnqueueAsync(Job("a3"), WorkerJobClass.Waiting, Guest("spammer"));
        h.Time.Advance(TimeSpan.FromMilliseconds(100));
        await h.Queue.EnqueueAsync(Job("b1"), WorkerJobClass.Waiting, Guest("other"));

        (await DrainAsync(h.Queue)).Should().Equal("a1", "b1", "a2", "a3");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task SpamPenalty_ExpiresAfterTheWindow(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        await h.Queue.EnqueueAsync(Job("a1"), WorkerJobClass.Soon, Guest("spammer"));
        await h.Queue.EnqueueAsync(Job("a2"), WorkerJobClass.Soon, Guest("spammer"));
        h.Time.Advance(TimeSpan.FromSeconds(31));
        await h.Queue.EnqueueAsync(Job("a3"), WorkerJobClass.Soon, Guest("spammer"));
        h.Time.Advance(TimeSpan.FromMilliseconds(1));
        await h.Queue.EnqueueAsync(Job("b1"), WorkerJobClass.Soon, Guest("other"));

        (await DrainAsync(h.Queue)).Should().Equal("a1", "a2", "a3", "b1");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task SameJob_JoinsAndIsPromotedToTheHigherClass(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        (await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Bulk, null)).Should().Be(EnqueueOutcome.Created);
        await h.Queue.EnqueueAsync(Job("y"), WorkerJobClass.Soon, null);
        h.Time.Advance(TimeSpan.FromSeconds(1));
        (await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, Plus("p"))).Should().Be(EnqueueOutcome.Joined);

        (await DrainAsync(h.Queue, max: 5)).Should().Equal("x", "y");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task JoiningWithALowerClass_KeepsTheHigherOne(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        await h.Queue.EnqueueAsync(Job("z"), WorkerJobClass.Soon, null);
        h.Time.Advance(TimeSpan.FromSeconds(1));
        await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);
        (await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Bulk, null)).Should().Be(EnqueueOutcome.Joined);

        (await DrainAsync(h.Queue)).Should().Equal("x", "z");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task Lease_ReturnsOnlyAdvertisedVoices(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        await h.Queue.EnqueueAsync(Job("x", voice: "b"), WorkerJobClass.Waiting, null);

        (await h.Queue.LeaseAsync("w1", VoiceA, 1)).Should().BeEmpty();
        var leased = await h.Queue.LeaseAsync("w1", ["a", "b"], 1);
        leased.Should().ContainSingle().Which.Should().Be(new LeasedWorkerJob("x", WorkerJobKinds.SpeechWord,
                                                                               "{\"voice\":\"b\",\"text\":\"x\"}", 30));
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task LeaseBatches_HoldOneClassInScoreOrder(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation, new WorkerOptions { BulkLeaseBatch = 4 });

        foreach (var id in new[] { "w1", "w2" })
            await h.Queue.EnqueueAsync(Job(id), WorkerJobClass.Waiting, null);
        foreach (var (id, requester) in new[] { ("s4", Guest("g1")), ("s1", Plus("p1")), ("s2", Plus("p2")), ("s3", User("u1")), ("s5", Guest("g2")) })
        {
            h.Time.Advance(TimeSpan.FromMilliseconds(1));
            await h.Queue.EnqueueAsync(Sentence(id), WorkerJobClass.Soon, requester);
        }
        h.Time.Advance(TimeSpan.FromMilliseconds(10));
        foreach (var id in new[] { "b1", "b2", "b3", "b4", "b5" })
        {
            h.Time.Advance(TimeSpan.FromMilliseconds(1));
            await h.Queue.EnqueueAsync(Sentence(id), WorkerJobClass.Bulk, null);
        }

        (await h.Queue.LeaseAsync("w", VoiceA, 10)).Select(j => j.Id).Should().Equal("w1");
        (await h.Queue.LeaseAsync("w", VoiceA, 10)).Select(j => j.Id).Should().Equal("w2");
        (await h.Queue.LeaseAsync("w", VoiceA, 10)).Select(j => j.Id).Should().Equal("s1", "s2", "s3", "s4");
        (await h.Queue.LeaseAsync("w", VoiceA, 10)).Select(j => j.Id).Should().Equal("s5");
        (await h.Queue.LeaseAsync("w", VoiceA, 10)).Select(j => j.Id).Should().Equal("b1", "b2", "b3", "b4");
        (await h.Queue.LeaseAsync("w", VoiceA, 10)).Select(j => j.Id).Should().Equal("b5");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task LeaseBatches_AreLimitedByTheWorkerMaxAndTheOptions(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation, new WorkerOptions { SoonLeaseBatch = 3, BulkLeaseBatch = 2 });

        foreach (var id in new[] { "s1", "s2", "s3", "s4" })
        {
            h.Time.Advance(TimeSpan.FromMilliseconds(1));
            await h.Queue.EnqueueAsync(Sentence(id), WorkerJobClass.Soon, null);
        }
        foreach (var id in new[] { "b1", "b2", "b3" })
        {
            h.Time.Advance(TimeSpan.FromMilliseconds(1));
            await h.Queue.EnqueueAsync(Sentence(id), WorkerJobClass.Bulk, null);
        }

        (await h.Queue.LeaseAsync("w", VoiceA, 2)).Select(j => j.Id).Should().Equal("s1", "s2");
        (await h.Queue.LeaseAsync("w", VoiceA, 10)).Select(j => j.Id).Should().Equal("s3", "s4");
        (await h.Queue.LeaseAsync("w", VoiceA, 1)).Select(j => j.Id).Should().Equal("b1");
        (await h.Queue.LeaseAsync("w", VoiceA, 10)).Select(j => j.Id).Should().Equal("b2", "b3");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task WaitingJob_EnqueuedDuringASoonBatch_IsLeasedNext(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        foreach (var id in new[] { "s1", "s2", "s3", "s4", "s5", "s6" })
        {
            h.Time.Advance(TimeSpan.FromMilliseconds(1));
            await h.Queue.EnqueueAsync(Sentence(id), WorkerJobClass.Soon, null);
        }

        (await h.Queue.LeaseAsync("w", VoiceA, 4)).Select(j => j.Id).Should().Equal("s1", "s2", "s3", "s4");
        await h.Queue.EnqueueAsync(Job("play"), WorkerJobClass.Waiting, Guest("ip"));

        (await h.Queue.LeaseAsync("w", VoiceA, 4)).Select(j => j.Id).Should().Equal("play");
        (await h.Queue.LeaseAsync("w", VoiceA, 4)).Select(j => j.Id).Should().Equal("s5", "s6");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task QueuedCount_CountsOneClassAndVoiceAndSkipsLeasedJobs(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        foreach (var id in new[] { "b1", "b2", "b3" })
            await h.Queue.EnqueueAsync(Sentence(id), WorkerJobClass.Bulk, null);
        await h.Queue.EnqueueAsync(Job("s1"), WorkerJobClass.Soon, null);
        await h.Queue.EnqueueAsync(Job("x1", voice: "b"), WorkerJobClass.Bulk, null);

        (await h.Queue.GetQueuedCountAsync("a", WorkerJobClass.Bulk)).Should().Be(3);
        (await h.Queue.GetQueuedCountAsync("a", WorkerJobClass.Soon)).Should().Be(1);
        (await h.Queue.GetQueuedCountAsync("b", WorkerJobClass.Bulk)).Should().Be(1);

        await h.Queue.LeaseAsync("w", VoiceA, 1);
        await h.Queue.LeaseAsync("w", VoiceA, 2);

        (await h.Queue.GetQueuedCountAsync("a", WorkerJobClass.Bulk)).Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task ExpiredLease_RequeuesUntilTheAttemptLimitThenFails(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        using var waiter = h.Queue.Signals.Register("x");
        await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);

        (await h.Queue.LeaseAsync("w1", VoiceA, 1)).Should().ContainSingle();
        h.Time.Advance(TimeSpan.FromSeconds(31));
        (await h.Queue.LeaseAsync("w2", VoiceA, 1)).Should().ContainSingle();
        (await h.Queue.IsLeasedToAsync("x", "w1")).Should().BeFalse();
        (await h.Queue.IsLeasedToAsync("x", "w2")).Should().BeTrue();
        h.Time.Advance(TimeSpan.FromSeconds(31));
        (await h.Queue.LeaseAsync("w1", VoiceA, 1)).Should().ContainSingle();
        h.Time.Advance(TimeSpan.FromSeconds(31));

        (await h.Queue.LeaseAsync("w1", VoiceA, 1)).Should().BeEmpty();
        (await AwaitSignal(waiter)).Should().Be(WorkerJobSignal.Failed);
        (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.None);
        (await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null)).Should().Be(EnqueueOutcome.RecentlyFailed);
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task Complete_RequiresTheLeaseHolderAndParksTheResult(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        using var waiter = h.Queue.Signals.Register("x");
        await h.Queue.EnqueueAsync(Job("x") with { Target = "store-x" }, WorkerJobClass.Waiting, null);
        (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.Queued);

        (await h.Queue.CompleteAsync("x", "w1", [1, 2, 3])).Should().BeNull();
        await h.Queue.LeaseAsync("w1", VoiceA, 1);
        (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.Leased);
        (await h.Queue.CompleteAsync("x", "w2", [1, 2, 3])).Should().BeNull();

        var completed = await h.Queue.CompleteAsync("x", "w1", [1, 2, 3]);

        completed.Should().Be("store-x");
        (await AwaitSignal(waiter)).Should().Be(WorkerJobSignal.Done);
        (await h.Queue.GetParkedResultAsync("x")).Should().Equal(1, 2, 3);
        (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.None);
        (await h.Queue.CompleteAsync("x", "w1", [1, 2, 3])).Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task RetryableFailure_RequeuesAndPermanentFailureDrops(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);
        await h.Queue.LeaseAsync("w1", VoiceA, 1);

        (await h.Queue.FailAsync("x", "w2", retryable: true)).Should().BeFalse();
        (await h.Queue.FailAsync("x", "w1", retryable: true)).Should().BeTrue();
        (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.Queued);

        using var waiter = h.Queue.Signals.Register("x");
        await h.Queue.LeaseAsync("w1", VoiceA, 1);
        (await h.Queue.FailAsync("x", "w1", retryable: false)).Should().BeTrue();

        (await AwaitSignal(waiter)).Should().Be(WorkerJobSignal.Failed);
        (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.None);
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task RetryableFailure_StillCountsTowardsTheAttemptLimit(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            (await h.Queue.LeaseAsync("w1", VoiceA, 1)).Should().ContainSingle();
            await h.Queue.FailAsync("x", "w1", retryable: true);
        }

        (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.None);
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task Extend_KeepsTheLeasePastItsFirstExpiry(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);
        await h.Queue.LeaseAsync("w1", VoiceA, 1);

        h.Time.Advance(TimeSpan.FromSeconds(25));
        (await h.Queue.ExtendAsync("x", "w2", 30)).Should().BeFalse();
        (await h.Queue.ExtendAsync("x", "w1", 30)).Should().BeTrue();
        h.Time.Advance(TimeSpan.FromSeconds(25));

        (await h.Queue.LeaseAsync("w2", VoiceA, 1)).Should().BeEmpty();
        (await h.Queue.IsLeasedToAsync("x", "w1")).Should().BeTrue();

        h.Time.Advance(TimeSpan.FromSeconds(6));
        (await h.Queue.LeaseAsync("w2", VoiceA, 1)).Should().ContainSingle("the extension counts from the moment it was asked for");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task LateResult_AfterExpiryAndRequeue_IsRefused(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);
        await h.Queue.LeaseAsync("w1", VoiceA, 1);

        h.Time.Advance(TimeSpan.FromSeconds(31));
        (await h.Queue.LeaseAsync("w2", ["b"], 1)).Should().BeEmpty();

        (await h.Queue.IsLeasedToAsync("x", "w1")).Should().BeFalse();
        (await h.Queue.CompleteAsync("x", "w1", [1])).Should().BeNull();
        (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.Queued);
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task Release_ReturnsTheJobWithoutUsingAnAttempt(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);

        for (var i = 0; i < 5; i++)
        {
            await h.Queue.LeaseAsync("w1", VoiceA, 1);
            (await h.Queue.ReleaseAsync("x", "w2")).Should().BeFalse();
            (await h.Queue.ReleaseAsync("x", "w1")).Should().BeTrue();
            (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.Queued);
        }

        for (var i = 0; i < 2; i++)
        {
            await h.Queue.LeaseAsync("w1", VoiceA, 1);
            await h.Queue.FailAsync("x", "w1", retryable: true);
        }
        (await h.Queue.GetStateAsync("x")).Should().Be(WorkerJobState.Queued);
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task OutstandingCap_RejectsNewJobsButNotJoins(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        var guest = Guest("ip");

        for (var i = 0; i < 5; i++)
            (await h.Queue.EnqueueAsync(Job($"j{i}"), WorkerJobClass.Waiting, guest)).Should().Be(EnqueueOutcome.Created);

        (await h.Queue.EnqueueAsync(Job("j5"), WorkerJobClass.Waiting, guest)).Should().Be(EnqueueOutcome.CapExceeded);
        (await h.Queue.EnqueueAsync(Job("j0"), WorkerJobClass.Waiting, guest)).Should().Be(EnqueueOutcome.Joined);
        (await h.Queue.EnqueueAsync(Job("j5"), WorkerJobClass.Waiting, guest, bypassCap: true)).Should().Be(EnqueueOutcome.Created);

        var leased = await h.Queue.LeaseAsync("w1", VoiceA, 1);
        await h.Queue.CompleteAsync(leased[0].Id, "w1", [1]);

        (await h.Queue.EnqueueAsync(Job("j6"), WorkerJobClass.Waiting, guest)).Should().Be(EnqueueOutcome.Created);
        (await h.Queue.EnqueueAsync(Job("u0"), WorkerJobClass.Waiting, User("user"))).Should().Be(EnqueueOutcome.Created);
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task Demote_MovesAWaitingJobToSoon(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);
        h.Time.Advance(TimeSpan.FromSeconds(1));
        await h.Queue.EnqueueAsync(Job("y"), WorkerJobClass.Waiting, null);
        await h.Queue.DemoteToSoonAsync("x");

        (await DrainAsync(h.Queue)).Should().Equal("y", "x");
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task StaleSoonJobs_AreDroppedUnstarted(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation, new WorkerOptions { SoonMaxAgeSeconds = 60 });

        await h.Queue.EnqueueAsync(Job("old"), WorkerJobClass.Soon, null);
        await h.Queue.EnqueueAsync(Job("bulk"), WorkerJobClass.Bulk, null);
        h.Time.Advance(TimeSpan.FromSeconds(61));
        await h.Queue.EnqueueAsync(Job("new"), WorkerJobClass.Soon, null);

        (await DrainAsync(h.Queue)).Should().Equal("new", "bulk");
        (await h.Queue.GetStateAsync("old")).Should().Be(WorkerJobState.None);
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task Poll_MarksAdvertisedVoicesLive(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);

        await h.Queue.RecordPollAsync(["a"]);

        (await h.Queue.IsLaneLiveAsync("a")).Should().BeTrue();
        (await h.Queue.IsLaneLiveAsync("b")).Should().BeFalse();
    }

    [Fact]
    public async Task Liveness_LapsesThirtySecondsAfterTheLastPoll()
    {
        await using var h = WorkerQueueHarness.Create(WorkerQueueHarness.Memory);

        await h.Queue.RecordPollAsync(["a"]);
        h.Time.Advance(TimeSpan.FromSeconds(29));
        (await h.Queue.IsLaneLiveAsync("a")).Should().BeTrue();
        h.Time.Advance(TimeSpan.FromSeconds(2));
        (await h.Queue.IsLaneLiveAsync("a")).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task Enqueue_WakesAHeldLease(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await h.Queue.LeaseAsync("w1", VoiceA, 1);
        var wake = h.Queue.Signals.NextJobsSignal;

        await h.Queue.EnqueueAsync(Job("x"), WorkerJobClass.Waiting, null);

        await wake.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task FailedJobs_ReachTheFailureListener_AndARefusalIsToldFromSpentAttempts(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        var heard = new ConcurrentQueue<string>();
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Queue.Signals.ListenForFailures(id =>
        {
            heard.Enqueue(id);
            if (heard.Count == 2) both.TrySetResult();
            return Task.CompletedTask;
        });
        await h.Queue.SubscribeAsync();
        await EnqueueInOrderAsync(h, WorkerJobClass.Waiting, Job("refused"), Job("spent"));

        (await LeaseIdsAsync(h, 1)).Should().Equal("refused");
        (await h.Queue.FailAsync("refused", "w", retryable: false)).Should().BeTrue();
        for (var attempt = 0; attempt < new WorkerOptions().MaxAttempts; attempt++)
        {
            (await LeaseIdsAsync(h, 1)).Should().Equal("spent");
            (await h.Queue.FailAsync("spent", "w", retryable: true)).Should().BeTrue();
        }

        await both.Task.WaitAsync(TimeSpan.FromSeconds(5));
        heard.Should().BeEquivalentTo("refused", "spent");
        (await h.Queue.WasRejectedAsync("refused")).Should().BeTrue();
        (await h.Queue.WasRejectedAsync("spent")).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(WorkerQueueHarness.Implementations), MemberType = typeof(WorkerQueueHarness))]
    public async Task States_AreReadInTheOrderAsked(string implementation)
    {
        await using var h = WorkerQueueHarness.Create(implementation);
        await EnqueueInOrderAsync(h, WorkerJobClass.Waiting, Job("leased"), Job("queued"));
        (await LeaseIdsAsync(h, 1)).Should().Equal("leased");

        (await h.Queue.GetStatesAsync(["queued", "missing", "leased"]))
            .Should().Equal(WorkerJobState.Queued, WorkerJobState.None, WorkerJobState.Leased);
        (await h.Queue.GetStatesAsync([])).Should().BeEmpty();
    }
}

using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;

namespace Jiten.Tests;

public class FsrsTests
{
    private static readonly Random Random = new();
    private readonly double[] _defaultParameters = FsrsConstants.DefaultParameters;

    [Fact]
    public void Card_NewCard_ShouldHaveCorrectInitialState()
    {
        var card = CreateNewCard();

        Assert.Equal(FsrsState.Learning, card.State);
        Assert.Equal(0, card.Step);
        Assert.Null(card.Stability);
        Assert.Null(card.Difficulty);
        Assert.Null(card.LastReview);
        Assert.True(DateTime.UtcNow >= card.Due);
    }

    [Fact]
    public void Card_Clone_ShouldCreateIdenticalCopy()
    {
        var original = new FsrsCard(
                                    userId: "",
                                    wordId: 0,
                                    readingIndex: 0,
                                    cardId: Random.Next(),
                                    state: FsrsState.Review,
                                    step: null,
                                    stability: 10.5,
                                    difficulty: 5.2,
                                    due: DateTime.UtcNow.AddDays(5),
                                    lastReview: DateTime.UtcNow
                                   );

        var clone = original.Clone();

        Assert.Equal(original.CardId, clone.CardId);
        Assert.Equal(original.State, clone.State);
        Assert.Equal(original.Step, clone.Step);
        Assert.Equal(original.Stability, clone.Stability);
        Assert.Equal(original.Difficulty, clone.Difficulty);
        Assert.Equal(original.Due, clone.Due);
        Assert.Equal(original.LastReview, clone.LastReview);
    }

    [Fact]
    public void ReviewCard_BasicSequence_ShouldProduceExpectedIntervals()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var card = CreateNewCard();
        var reviewDateTime = GetTestDateTime();

        var FsrsRatings = new[]
                          {
                              FsrsRating.Good, FsrsRating.Good, FsrsRating.Good, FsrsRating.Good, FsrsRating.Good, FsrsRating.Good,
                              FsrsRating.Again, FsrsRating.Again, FsrsRating.Good, FsrsRating.Good, FsrsRating.Good, FsrsRating.Good,
                              FsrsRating.Good
                          };

        var expectedIntervals = new[] { 0, 2, 11, 46, 163, 497, 0, 0, 2, 4, 7, 12, 20 };
        var actualIntervals = new List<int>();

        foreach (var FsrsRating in FsrsRatings)
        {
            (card, _) = scheduler.ReviewCard(card, FsrsRating, reviewDateTime);
            var interval = (card.Due - card.LastReview!.Value).Days;
            actualIntervals.Add(interval);
            reviewDateTime = card.Due;
        }

        Assert.Equal(expectedIntervals, actualIntervals);
    }

    [Fact]
    public void ReviewCard_RepeatedCorrectReviews_ShouldMaintainMinimumDifficulty()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var card = CreateNewCard();

        var reviewDateTimes = Enumerable.Range(0, 10)
                                        .Select(i => new DateTime(2022, 11, 29, 12, 30, 0, DateTimeKind.Utc).AddMicroseconds(i))
                                        .ToArray();

        foreach (var reviewDateTime in reviewDateTimes)
        {
            (card, _) = scheduler.ReviewCard(card, FsrsRating.Easy, reviewDateTime);
        }

        // Sử dụng precision 1 decimal place
        Assert.Equal(1.0, card.Difficulty!.Value, 1);
    }

    [Fact]
    public void ReviewCard_WithDefaultDateTime_ShouldUseCurrent()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var card = CreateNewCard();

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good);

        var timeDelta = card.Due - DateTime.UtcNow;
        Assert.True(timeDelta.TotalSeconds > 500); // Due in approximately 8-10 minutes
    }

    [Fact]
    public void ReviewCard_MemoState_ShouldProduceExpectedStabilityAndDifficulty()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var card = CreateNewCard();
        var reviewDateTime = GetTestDateTime();

        var ratings = new[] { FsrsRating.Again, FsrsRating.Good, FsrsRating.Good, FsrsRating.Good, FsrsRating.Good, FsrsRating.Good };
        var intervals = new[] { 0, 0, 1, 3, 8, 21 };

        for (int i = 0; i < ratings.Length; i++)
        {
            reviewDateTime = reviewDateTime.AddDays(intervals[i]);
            (card, _) = scheduler.ReviewCard(card, ratings[i], reviewDateTime);
        }

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, reviewDateTime);

        Assert.Equal(53.3825, Math.Round(card.Stability!.Value, 4));
        Assert.Equal(6.3809, Math.Round(card.Difficulty!.Value, 4));
    }

    [Fact]
    public void Scheduler_MaximumInterval_ShouldEnforceLimit()
    {
        var maximumInterval = 100;
        var scheduler = new FsrsScheduler(maximumInterval: maximumInterval, enableFuzzing: false);
        var card = new FsrsCard("", 0, 0);

        var ratings = new[] { FsrsRating.Easy, FsrsRating.Good, FsrsRating.Easy, FsrsRating.Good };

        foreach (var rating in ratings)
        {
            (card, _) = scheduler.ReviewCard(card, rating, card.Due);
            Assert.True((card.Due - card.LastReview!.Value).Days <= scheduler.MaximumInterval);
        }
    }

    [Fact]
    public void Fuzzing_WithDifferentSeeds_ShouldProduceDifferentIntervals()
    {
        // Arrange
        var iterations = 100;

        // Act
        var intervalsWithFuzzing = GenerateReviewIntervals(enableFuzzing: true, iterations: iterations);
        var intervalsWithoutFuzzing = GenerateReviewIntervals(enableFuzzing: false, iterations: iterations);

        // Assert
        Assert.False(
                     intervalsWithFuzzing.All(i => i == intervalsWithFuzzing.First()),
                     "Expected fuzzed intervals to vary, but all were the same."
                    );

        Assert.True(
                    intervalsWithoutFuzzing.All(i => i == intervalsWithoutFuzzing.First()),
                    "Expected non-fuzzed intervals to be consistent, but they varied."
                   );
    }

    private static readonly DateTime BalancerAnchor = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void LoadBalancing_FlatLoad_ReturnsUnfuzzedCentre()
    {
        // With an empty calendar every day in the window is equally loaded, so the balancer must fall
        // back to the un-fuzzed interval (the window centre) — no early/late bias.
        var balancer = new DictionaryFsrsLoadBalancer();

        var result = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, BalancerAnchor, balancer);

        Assert.Equal(30, result.Days);
    }

    [Fact]
    public void LoadBalancing_PicksLeastLoadedDayWithinWindow()
    {
        // Interval 30 → fuzz window [27, 33]. Load every day except 33; the balancer must choose 33.
        var balancer = new DictionaryFsrsLoadBalancer();
        for (var day = 27; day <= 32; day++)
            for (var n = 0; n < 5; n++)
                balancer.Register(BalancerAnchor.AddDays(day));

        var result = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, BalancerAnchor, balancer);

        Assert.Equal(33, result.Days);
    }

    [Fact]
    public void LoadBalancing_RegistersChosenDay()
    {
        var balancer = new DictionaryFsrsLoadBalancer();

        var result = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, BalancerAnchor, balancer);

        // The placement must be recorded so later cards in the same batch balance around it.
        Assert.Equal(1, balancer.GetLoad(BalancerAnchor.AddDays(result.Days)));
    }

    [Fact]
    public void LoadBalancing_SharedBalancer_FlattensRepeatedIdenticalIntervals()
    {
        // 20 cards with the same 30-day interval reviewed at the same time would all pile onto one day
        // under naive scheduling. Sharing one balancer spreads them evenly across the [27, 33] window.
        var balancer = new DictionaryFsrsLoadBalancer();
        var perDay = new Dictionary<int, int>();

        for (var i = 0; i < 20; i++)
        {
            var result = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, BalancerAnchor, balancer);
            Assert.InRange(result.Days, 27, 33);
            perDay[result.Days] = perDay.GetValueOrDefault(result.Days) + 1;
        }

        // All 7 days used, and no day carries more than ceil(20 / 7) = 3 cards.
        Assert.Equal(7, perDay.Count);
        Assert.True(perDay.Values.All(count => count <= 3), "Load was not evenly distributed across the window.");
    }

    [Fact]
    public void Fuzz_FractionalInterval_MovesByWholeDaysAndKeepsTheTimeOfDay()
    {
        var interval = TimeSpan.FromDays(30.3);
        var fraction = interval - TimeSpan.FromDays(30);

        var balanced = FsrsHelper.ApplyFuzzing(interval, 36500, BalancerAnchor, new DictionaryFsrsLoadBalancer());
        var random = FsrsHelper.ApplyFuzzing(interval, 36500);

        Assert.Equal(interval, balanced);
        Assert.Equal(fraction, random - TimeSpan.FromDays(random.Days));
        Assert.InRange(random.Days, 27, 33);
    }

    [Fact]
    public void Fuzz_DueAfter_TrimsTheWindowSoTheDueDateLandsAfterTheCutoff()
    {
        // Interval 30 → window [27, 33]; an empty balancer would happily take day 27.
        var cutoff = BalancerAnchor.AddDays(29.5);
        var balancer = new DictionaryFsrsLoadBalancer();
        for (var day = 30; day <= 33; day++)
            balancer.Register(BalancerAnchor.AddDays(day));

        var balanced = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, BalancerAnchor, balancer, dueAfter: cutoff);
        Assert.InRange(balanced.Days, 30, 33);

        for (var i = 0; i < 50; i++)
        {
            var random = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, BalancerAnchor, dueAfter: cutoff);
            Assert.True(BalancerAnchor + random > cutoff);
        }
    }

    [Fact]
    public void Scheduler_FuzzCutoff_KeepsTheExactIntervalWhenItIsAlreadyDue()
    {
        var parameters = FsrsConstants.DefaultParameters;
        var exactScheduler = new FsrsScheduler(parameters: parameters, enableFuzzing: false);
        var reviewed = BalancerAnchor.AddDays(-400);
        var card = new FsrsCard("u", 1, 0, state: FsrsState.Review, stability: 60, difficulty: 5, due: reviewed, lastReview: reviewed.AddDays(-60));

        var exactDue = exactScheduler.ReviewCard(card, FsrsRating.Good, reviewed).UpdatedCard.Due;
        Assert.True(exactDue < BalancerAnchor);

        for (var i = 0; i < 20; i++)
        {
            var fuzzed = new FsrsScheduler(parameters: parameters, enableFuzzing: true, loadBalancer: new DictionaryFsrsLoadBalancer(),
                                           fuzzCutoff: BalancerAnchor);
            Assert.Equal(exactDue, fuzzed.ReviewCard(card, FsrsRating.Good, reviewed).UpdatedCard.Due);
        }
    }

    [Fact]
    public void Fuzz_FractionalInterval_StaysWithinTheMaximumInterval()
    {
        for (var i = 0; i < 50; i++)
            Assert.True(FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(99.6), 100) <= TimeSpan.FromDays(100));
    }

    private static double[] WeekendEasyDays()
    {
        // Avoid Saturday (index 6) and Sunday (index 0); all weekdays normal.
        var weights = new[] { 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0 };
        weights[(int)DayOfWeek.Saturday] = 0.0;
        weights[(int)DayOfWeek.Sunday] = 0.0;
        return weights;
    }

    [Fact]
    public void EasyDays_From_InactiveCases_ReturnNull()
    {
        Assert.Null(EasyDaysPolicy.From(null, 0));
        Assert.Null(EasyDaysPolicy.From(new[] { 1.0, 1.0, 1.0 }, 0));                 // wrong length
        Assert.Null(EasyDaysPolicy.From(new[] { 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0 }, 0)); // all normal
        Assert.NotNull(EasyDaysPolicy.From(WeekendEasyDays(), 0));
    }

    [Fact]
    public void EasyDays_SteersOffReducedWeekday_WithinWindow()
    {
        // Empty calendar, weekends avoided. The chosen due date must fall on a weekday and stay in window.
        var balancer = new DictionaryFsrsLoadBalancer();
        var easyDays = EasyDaysPolicy.From(WeekendEasyDays(), 0);

        var result = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, BalancerAnchor, balancer, easyDays);

        var chosenWeekday = BalancerAnchor.AddDays(result.Days).DayOfWeek;
        Assert.InRange(result.Days, 27, 33);
        Assert.NotEqual(DayOfWeek.Saturday, chosenWeekday);
        Assert.NotEqual(DayOfWeek.Sunday, chosenWeekday);
    }

    [Fact]
    public void EasyDays_AllDaysAvoided_FallsBackToCentre()
    {
        // When every day in the window is "avoid", there is no preferable day, so it behaves like plain
        // balancing on a flat calendar: pick the un-fuzzed centre.
        var balancer = new DictionaryFsrsLoadBalancer();
        var allAvoid = EasyDaysPolicy.From(new[] { 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0 }, 0);

        var result = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, BalancerAnchor, balancer, allAvoid);

        Assert.Equal(30, result.Days);
    }

    [Fact]
    public void EasyDays_CombinesWithLoad_AvoidsBothBusyAndReducedDays()
    {
        // A heavily-loaded weekday plus avoided weekends: the pick must be a weekday that is not the loaded
        // one — load and weekday preference compose.
        var balancer = new DictionaryFsrsLoadBalancer();
        var easyDays = EasyDaysPolicy.From(WeekendEasyDays(), 0)!;

        // Find a weekday in the window and pile load on it.
        var loadedDay = -1;
        for (var days = 27; days <= 33; days++)
        {
            var weekday = BalancerAnchor.AddDays(days).DayOfWeek;
            if (weekday != DayOfWeek.Saturday && weekday != DayOfWeek.Sunday)
            {
                loadedDay = days;
                break;
            }
        }
        for (var n = 0; n < 50; n++)
            balancer.Register(BalancerAnchor.AddDays(loadedDay));

        var result = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, BalancerAnchor, balancer, easyDays);

        var chosenWeekday = BalancerAnchor.AddDays(result.Days).DayOfWeek;
        Assert.NotEqual(loadedDay, result.Days);
        Assert.NotEqual(DayOfWeek.Saturday, chosenWeekday);
        Assert.NotEqual(DayOfWeek.Sunday, chosenWeekday);
    }

    [Fact]
    public void LoadBalancing_OffsetKeysLoadOnTheLocalDay()
    {
        // 20:00 UTC on Jan 1 is 05:00 on Jan 2 for a UTC+9 user, so it must share a bucket with a card
        // due at 03:00 UTC on Jan 2 and not with one due at noon UTC on Jan 1.
        var balancer = new DictionaryFsrsLoadBalancer(offsetHours: 9);
        balancer.Register(new DateTime(2026, 1, 1, 20, 0, 0, DateTimeKind.Utc));

        Assert.Equal(1, balancer.GetLoad(new DateTime(2026, 1, 2, 3, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(0, balancer.GetLoad(new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void LoadBalancing_OffsetSteersAwayFromTheLoadedLocalDay()
    {
        // Interval 30 -> window [27, 33]. Every card is due at 20:00 UTC, which is the next local day at
        // UTC+9. Load local day 30 heavily: the balancer must not pick the UTC day 30 (local 31 is empty
        // only if the offset is applied consistently to both sides).
        var balancer = new DictionaryFsrsLoadBalancer(offsetHours: 9);
        var anchor = new DateTime(2026, 1, 1, 20, 0, 0, DateTimeKind.Utc);
        for (var n = 0; n < 50; n++)
            balancer.Register(anchor.AddDays(30));

        var result = FsrsHelper.ApplyFuzzing(TimeSpan.FromDays(30), 36500, anchor, balancer);

        Assert.NotEqual(30, result.Days);
    }

    [Fact]
    public void EasyDays_OffsetShiftsWeekdayClassification()
    {
        // A large positive offset can roll a UTC weekday into the next local day; the policy must classify
        // by local weekday, not UTC.
        var utcDue = new DateTime(2026, 1, 3, 20, 0, 0, DateTimeKind.Utc); // Saturday 20:00 UTC

        // +8h rolls this into Sunday 04:00 local; weight must be read for the local weekday (Sunday).
        var sundayReduced = new[] { 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0 };
        sundayReduced[(int)DayOfWeek.Sunday] = 0.2;
        var policy = new EasyDaysPolicy(sundayReduced, 8);

        Assert.Equal(0.2, policy.Weight(utcDue)); // local Sunday, not UTC Saturday
    }

    private List<int> GenerateReviewIntervals(bool enableFuzzing, int iterations)
    {
        var intervals = new List<int>();

        for (int i = 0; i < iterations; i++)
        {
            var scheduler = new FsrsScheduler(enableFuzzing: enableFuzzing);
            var card = CreateNewCard();

            // Apply 3 Good reviews
            (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, DateTime.UtcNow);
            (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);

            var prevDue = card.Due;
            (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);
            var interval = (card.Due - prevDue).Days;

            intervals.Add(interval);
        }

        return intervals;
    }

    [Fact]
    public void LearningSteps_GoodRating_ShouldProgressThroughSteps()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var createdAt = DateTime.UtcNow;
        var card = CreateNewCard();

        Assert.Equal(FsrsState.Learning, card.State);
        Assert.Equal(0, card.Step);

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);

        Assert.Equal(FsrsState.Learning, card.State);
        Assert.Equal(1, card.Step);
        Assert.Equal(6, Math.Round((card.Due - createdAt).TotalSeconds / 100)); // ~10 minutes

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);

        Assert.Equal(FsrsState.Review, card.State);
        Assert.Null(card.Step);
        Assert.True(Math.Round((card.Due - createdAt).TotalSeconds / 3600) >= 24); // Over a day
    }

    [Fact]
    public void LearningSteps_AgainRating_ShouldResetToFirstStep()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var createdAt = DateTime.UtcNow;
        var card = CreateNewCard();

        Assert.Equal(FsrsState.Learning, card.State);
        Assert.Equal(0, card.Step);

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Again, card.Due);

        Assert.Equal(FsrsState.Learning, card.State);
        Assert.Equal(0, card.Step);
        Assert.Equal(6, Math.Round((card.Due - createdAt).TotalSeconds / 10)); // ~1 minute
    }

    [Fact]
    public void LearningSteps_HardRating_ShouldStayAtSameStep()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var createdAt = DateTime.UtcNow;
        var card = CreateNewCard();

        Assert.Equal(FsrsState.Learning, card.State);
        Assert.Equal(0, card.Step);

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Hard, card.Due);

        Assert.Equal(FsrsState.Learning, card.State);
        Assert.Equal(0, card.Step);
        Assert.Equal(33, Math.Round((card.Due - createdAt).TotalSeconds / 10)); // ~5.5 minutes
    }

    [Fact]
    public void LearningSteps_EasyRating_ShouldSkipToReview()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var createdAt = DateTime.UtcNow;
        var card = CreateNewCard();

        Assert.Equal(FsrsState.Learning, card.State);
        Assert.Equal(0, card.Step);

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Easy, card.Due);

        Assert.Equal(FsrsState.Review, card.State);
        Assert.Null(card.Step);
        Assert.True(Math.Round((card.Due - createdAt).TotalSeconds / 86400) >= 1); // At least 1 day
    }

    [Fact]
    public void NoLearningSteps_ShouldSkipDirectlyToReview()
    {
        var scheduler = new FsrsScheduler(learningSteps: [], enableFuzzing: false);
        var card = CreateNewCard();

        Assert.Empty(scheduler.LearningSteps);

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Again, DateTime.UtcNow);

        Assert.Equal(FsrsState.Review, card.State);
        var interval = (card.Due - card.LastReview!.Value).Days;
        Assert.True(interval >= 1);
    }

    [Fact]
    public void Relearning_AgainRating_ShouldStayAtFirstStep()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var card = CreateRelearningCard(scheduler);

        Assert.Equal(FsrsState.Relearning, card.State);
        Assert.Equal(0, card.Step);

        var prevDue = card.Due;
        (card, _) = scheduler.ReviewCard(card, FsrsRating.Again, card.Due);

        Assert.Equal(FsrsState.Relearning, card.State);
        Assert.Equal(0, card.Step);
        Assert.Equal(10, Math.Round((card.Due - prevDue).TotalSeconds / 60)); // 10 minutes
    }

    [Fact]
    public void Relearning_GoodRating_ShouldReturnToReview()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var card = CreateRelearningCard(scheduler);

        var prevDue = card.Due;
        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);

        Assert.Equal(FsrsState.Review, card.State);
        Assert.Null(card.Step);
        Assert.True(Math.Round((card.Due - prevDue).TotalSeconds / 3600) >= 24); // At least 1 day
    }

    [Fact]
    public void NoRelearningSteps_ShouldStayInReview()
    {
        var scheduler = new FsrsScheduler(relearningSteps: [], enableFuzzing: false);
        var card = CreateNewCard();

        Assert.Empty(scheduler.RelearningSteps);

        // Progress to Review state
        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, DateTime.UtcNow);
        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);

        Assert.Equal(FsrsState.Review, card.State);

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Again, card.Due);

        Assert.Equal(FsrsState.Review, card.State);
        var interval = (card.Due - card.LastReview!.Value).Days;
        Assert.True(interval >= 1);
    }

    private static FsrsCard CreateRelearningCard(FsrsScheduler scheduler)
    {
        var card = CreateNewCard();

        // Progress to Review state
        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);
        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);
        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);

        // Move to Relearning
        (card, _) = scheduler.ReviewCard(card, FsrsRating.Again, card.Due);

        return card;
    }

    [Fact]
    public void ReviewCard_NonUtcDateTime_ShouldThrowException()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var card = CreateNewCard();
        var nonUtcDateTime = new DateTime(2022, 11, 29, 12, 30, 0, DateTimeKind.Local);

        var exception = Assert.Throws<ArgumentException>(() =>
                                                             scheduler.ReviewCard(card, FsrsRating.Good, nonUtcDateTime));

        Assert.Contains("UTC", exception.Message);
    }

    [Fact]
    public void ReviewCard_UtcDateTime_ShouldSetCorrectTimezone()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var card = CreateNewCard();

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, DateTime.UtcNow);

        Assert.Equal(DateTimeKind.Utc, card.Due.Kind);
        Assert.Equal(DateTimeKind.Utc, card.LastReview!.Value.Kind);
        Assert.True(card.Due >= card.LastReview);
    }

    [Fact]
    public void StabilityLowerBound_ShouldAlwaysBeAboveMinimum()
    {
        var scheduler = CreateSchedulerWithoutFuzzing();
        var card = CreateNewCard();

        for (int i = 0; i < 1000; i++)
        {
            (card, _) = scheduler.ReviewCard(
                                             card,
                                             FsrsRating.Again,
                                             card.Due.AddDays(1)
                                            );
            Assert.True(card.Stability >= FsrsConstants.StabilityMin);
        }
    }

    [Fact]
    public void CalculateInitialDifficulty_EasierRatings_ShouldProduceLowerDifficulty()
    {
        var againDifficulty = FsrsHelper.CalculateInitialDifficulty(FsrsRating.Again, _defaultParameters);
        var hardDifficulty = FsrsHelper.CalculateInitialDifficulty(FsrsRating.Hard, _defaultParameters);
        var goodDifficulty = FsrsHelper.CalculateInitialDifficulty(FsrsRating.Good, _defaultParameters);
        var easyDifficulty = FsrsHelper.CalculateInitialDifficulty(FsrsRating.Easy, _defaultParameters);

        Assert.True(againDifficulty > hardDifficulty);
        Assert.True(hardDifficulty > goodDifficulty);
        Assert.True(goodDifficulty > easyDifficulty);
    }

    [Fact]
    public void CalculateNextDifficulty_DirectionClampingAndMeanReversion()
    {
        Assert.True(FsrsHelper.CalculateNextDifficulty(5.0, FsrsRating.Again, _defaultParameters) > 5.0);
        Assert.True(FsrsHelper.CalculateNextDifficulty(5.0, FsrsRating.Easy, _defaultParameters) < 5.0);

        Assert.Equal(1.0, FsrsHelper.CalculateNextDifficulty(1.0, FsrsRating.Easy, _defaultParameters), 6);
        var maxDifficulty = FsrsHelper.CalculateNextDifficulty(10.0, FsrsRating.Again, _defaultParameters);
        Assert.InRange(maxDifficulty, 9.5, 10.0);

        var difficulty = 8.0;
        for (int i = 0; i < 10; i++)
            difficulty = FsrsHelper.CalculateNextDifficulty(difficulty, FsrsRating.Good, _defaultParameters);
        Assert.True(difficulty < 8.0);
    }

    [Fact]
    public void ApplyFuzzing_LargeInterval_ShouldProduceReasonableRange()
    {
        var interval = TimeSpan.FromDays(50);
        var maximumInterval = 36500;
        var results = new List<int>();

        // Collect multiple results
        for (int i = 0; i < 1000; i++)
        {
            var fuzzedInterval = FsrsHelper.ApplyFuzzing(interval, maximumInterval);
            results.Add(fuzzedInterval.Days);
        }

        var min = results.Min();
        var max = results.Max();
        var originalDays = interval.Days;

        // Fuzzed values should be within reasonable range of original
        Assert.True(min >= originalDays * 0.8); // At least 80% of original
        Assert.True(max <= originalDays * 1.2); // At most 120% of original
        Assert.True(max > min); // Should have variation
    }

    [Fact]
    public void ApplyFuzzing_ExactThreshold_ShouldHandleBoundaryCorrectly()
    {
        var thresholdInterval = TimeSpan.FromDays(2.5);
        var maximumInterval = 36500;

        var fuzzedInterval = FsrsHelper.ApplyFuzzing(thresholdInterval, maximumInterval);

        // At exactly 2.5 days, should not be fuzzed
        Assert.Equal(thresholdInterval, fuzzedInterval);
    }

    [Fact]
    public void CalculateNextInterval_HigherStability_ShouldProduceLongerInterval()
    {
        var lowStability = 5.0;
        var highStability = 50.0;
        var desiredRetention = 0.9;
        var maximumInterval = 36500;

        var lowInterval = FsrsHelper.CalculateNextInterval(lowStability, desiredRetention, _defaultParameters, maximumInterval);
        var highInterval = FsrsHelper.CalculateNextInterval(highStability, desiredRetention, _defaultParameters, maximumInterval);

        Assert.True(highInterval > lowInterval);
    }

    [Fact]
    public void CalculateNextInterval_HigherDesiredRetention_ShouldProduceShorterInterval()
    {
        var stability = 10.0;
        var lowRetention = 0.8;
        var highRetention = 0.95;
        var maximumInterval = 36500;

        var lowRetentionInterval = FsrsHelper.CalculateNextInterval(stability, lowRetention, _defaultParameters, maximumInterval);
        var highRetentionInterval = FsrsHelper.CalculateNextInterval(stability, highRetention, _defaultParameters, maximumInterval);

        Assert.True(highRetentionInterval < lowRetentionInterval);
    }

    [Fact]
    public void CalculateNextInterval_MaximumInterval_ShouldEnforceLimit()
    {
        var stability = 1000.0; // Very high stability
        var desiredRetention = 0.9;
        var maximumInterval = 100;

        var interval = FsrsHelper.CalculateNextInterval(stability, desiredRetention, _defaultParameters, maximumInterval);

        Assert.Equal(maximumInterval, interval);
    }

    [Fact]
    public void CalculateRetrievability_CardWithoutLastReview_ShouldReturnZero()
    {
        var card = new FsrsCard();

        var retrievability = FsrsHelper.CalculateRetrievability(card);

        Assert.Equal(0, retrievability);
    }

    [Fact]
    public void CalculateRetrievability_LongerTimePassed_ShouldProduceLowerRetrievability()
    {
        var baseDateTime = DateTime.UtcNow;
        var stability = 10.0;

        var cardRecent = new FsrsCard { LastReview = baseDateTime.AddDays(-1), Stability = stability };

        var cardOld = new FsrsCard { LastReview = baseDateTime.AddDays(-10), Stability = stability };

        var recentRetrievability = FsrsHelper.CalculateRetrievability(cardRecent, baseDateTime, _defaultParameters);
        var oldRetrievability = FsrsHelper.CalculateRetrievability(cardOld, baseDateTime, _defaultParameters);

        Assert.True(recentRetrievability > oldRetrievability);
    }

    [Fact]
    public void CalculateRetrievability_HigherStability_ShouldProduceHigherRetrievability()
    {
        var baseDateTime = DateTime.UtcNow;
        var lastReview = baseDateTime.AddDays(-5);

        var cardLowStability = new FsrsCard { LastReview = lastReview, Stability = 5.0 };

        var cardHighStability = new FsrsCard { LastReview = lastReview, Stability = 20.0 };

        var lowStabilityRetrievability = FsrsHelper.CalculateRetrievability(cardLowStability, baseDateTime, _defaultParameters);
        var highStabilityRetrievability = FsrsHelper.CalculateRetrievability(cardHighStability, baseDateTime, _defaultParameters);

        Assert.True(highStabilityRetrievability > lowStabilityRetrievability);
    }

    [Fact]
    public void CalculateRetrievability_SameDayReview_ShouldReturnOne()
    {
        var baseDateTime = DateTime.UtcNow;
        var card = new FsrsCard { LastReview = baseDateTime, Stability = 10.0 };

        var retrievability = FsrsHelper.CalculateRetrievability(card, baseDateTime, _defaultParameters);

        Assert.Equal(1.0, retrievability, 6); // Should be 1.0 (or very close) when no time has passed
    }

    [Fact]
    public void CalculateRetrievability_NegativeElapsedTime_ShouldHandleGracefully()
    {
        var baseDateTime = DateTime.UtcNow;
        var card = new FsrsCard
                   {
                       LastReview = baseDateTime.AddDays(1), // Future date
                       Stability = 10.0
                   };

        var retrievability = FsrsHelper.CalculateRetrievability(card, baseDateTime, _defaultParameters);

        Assert.InRange(retrievability, 0.0, 1.0);
    }

    [Fact]
    public void CalculateRetrievability_CustomParameters_ShouldUseProvided()
    {
        var card = new FsrsCard { LastReview = DateTime.UtcNow.AddDays(-5), Stability = 10.0 };

        var customParameters = new double[21];
        Array.Copy(_defaultParameters, customParameters, 21);
        customParameters[20] = 0.1; // Different decay parameter

        var defaultRetrievability = FsrsHelper.CalculateRetrievability(card, null, _defaultParameters);
        var customRetrievability = FsrsHelper.CalculateRetrievability(card, null, customParameters);

        Assert.NotEqual(defaultRetrievability, customRetrievability);
    }

    [Theory]
    [InlineData(FsrsRating.Again, 1)]
    [InlineData(FsrsRating.Hard, 2)]
    [InlineData(FsrsRating.Good, 3)]
    [InlineData(FsrsRating.Easy, 4)]
    public void CalculateInitialStability_AllRatings_ShouldReturnValidStability(FsrsRating rating, int expectedParameterIndex)
    {
        var stability = FsrsHelper.CalculateInitialStability(rating, _defaultParameters);

        Assert.True(stability >= FsrsConstants.StabilityMin);
        Assert.Equal(_defaultParameters[expectedParameterIndex - 1], stability, 6);
    }

    [Fact]
    public void CalculateInitialStability_ShouldClampToMinimum()
    {
        var parametersWithZero = new double[21];
        parametersWithZero[0] = 0.0; // FsrsRating.Again parameter

        var stability = FsrsHelper.CalculateInitialStability(FsrsRating.Again, parametersWithZero);

        Assert.Equal(FsrsConstants.StabilityMin, stability);
    }

    [Fact]
    public void CalculateNextStability_OrdersRatingsAndRespectsBounds()
    {
        const double difficulty = 5.0;
        const double stability = 10.0;
        const double retrievability = 0.8;

        var again = FsrsHelper.CalculateNextStability(difficulty, stability, retrievability, FsrsRating.Again, _defaultParameters);
        var hard = FsrsHelper.CalculateNextStability(difficulty, stability, retrievability, FsrsRating.Hard, _defaultParameters);
        var good = FsrsHelper.CalculateNextStability(difficulty, stability, retrievability, FsrsRating.Good, _defaultParameters);
        var easy = FsrsHelper.CalculateNextStability(difficulty, stability, retrievability, FsrsRating.Easy, _defaultParameters);

        Assert.InRange(again, FsrsConstants.StabilityMin, stability);
        Assert.True(hard < good);
        Assert.True(good >= stability);
        Assert.True(easy > good);
    }

    // The step-progression tests below are written against Anki's classic 1m/10m + 10m lists.
    public static FsrsScheduler CreateSchedulerWithoutFuzzing()
    {
        return new FsrsScheduler(learningSteps: [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10)],
                                 relearningSteps: [TimeSpan.FromMinutes(10)],
                                 enableFuzzing: false);
    }

    [Fact]
    public void DefaultSteps_AreSingleTenMinuteSteps()
    {
        var scheduler = new FsrsScheduler(enableFuzzing: false);

        Assert.Equal([TimeSpan.FromMinutes(10)], scheduler.LearningSteps);
        Assert.Equal([TimeSpan.FromMinutes(10)], scheduler.RelearningSteps);

        var card = CreateNewCard();
        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);
        Assert.Equal(FsrsState.Review, card.State);
        Assert.Null(card.Step);
    }

    [Fact]
    public void CustomRelearningSteps_AreFollowedInOrder()
    {
        var scheduler = new FsrsScheduler(learningSteps: [TimeSpan.FromMinutes(10)],
                                          relearningSteps: [TimeSpan.FromMinutes(30), TimeSpan.FromHours(1)],
                                          enableFuzzing: false);
        var card = CreateRelearningCard(scheduler);
        Assert.Equal(FsrsState.Relearning, card.State);
        Assert.Equal(30, Math.Round((card.Due - card.LastReview!.Value).TotalMinutes));

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);
        Assert.Equal(FsrsState.Relearning, card.State);
        Assert.Equal(1, card.Step);
        Assert.Equal(60, Math.Round((card.Due - card.LastReview!.Value).TotalMinutes));

        (card, _) = scheduler.ReviewCard(card, FsrsRating.Good, card.Due);
        Assert.Equal(FsrsState.Review, card.State);
        Assert.True((card.Due - card.LastReview!.Value).TotalDays >= 1);
    }

    [Fact]
    public void StepPastShortenedList_GraduatesAndHardDoesNotThrow()
    {
        var scheduler = new FsrsScheduler(learningSteps: [TimeSpan.FromMinutes(10)], enableFuzzing: false);
        var hard = new FsrsCard("u", 1, 0, state: FsrsState.Learning, step: 3) { Due = DateTime.UtcNow };
        var good = new FsrsCard("u", 2, 0, state: FsrsState.Learning, step: 3) { Due = DateTime.UtcNow };

        (hard, _) = scheduler.ReviewCard(hard, FsrsRating.Hard, hard.Due);
        (good, _) = scheduler.ReviewCard(good, FsrsRating.Good, good.Due);

        Assert.Equal(FsrsState.Review, hard.State);
        Assert.Equal(FsrsState.Review, good.State);
    }

    [Theory]
    [InlineData(new int[0], null)]
    [InlineData(new[] { 10 }, null)]
    [InlineData(new[] { 1, 10, 60, 240 }, null)]
    [InlineData(new[] { 10, 5 }, "increase")]
    [InlineData(new[] { 10, 10 }, "increase")]
    [InlineData(new[] { 0 }, "at least 1 minute")]
    [InlineData(new[] { 1440 }, "under 12 hours")]
    [InlineData(new[] { 1, 2, 3, 4, 5 }, "at most 4")]
    public void StepSettings_Validate(int[] minutes, string? expectedError)
    {
        var error = FsrsStepSettings.Validate(minutes, "Learning steps");
        if (expectedError == null) Assert.Null(error);
        else Assert.Contains(expectedError, error);
    }

    public static FsrsCard CreateNewCard()
    {
        return new FsrsCard("", 0, 0);
    }

    public static DateTime GetTestDateTime()
    {
        return new DateTime(2022, 11, 29, 12, 30, 0, DateTimeKind.Utc);
    }

    [Fact]
    public void UserFsrsSettings_GetParameters_DeserialisesCachesAndUpdates()
    {
        var settings = new UserFsrsSettings { ParametersJson = "[0.5, 1.5, 2.5]" };

        var first = settings.GetParametersOnce();
        var second = settings.GetParametersOnce();

        Assert.Equal(new[] { 0.5, 1.5, 2.5 }, first);
        Assert.Same(first, second);

        settings.Parameters = [3.0, 4.0];
        var updated = settings.GetParametersOnce();
        Assert.Equal(new[] { 3.0, 4.0 }, updated);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    public void UserFsrsSettings_GetParameters_ReturnsEmptyForMissingOrInvalidJson(string? json)
    {
        var settings = json is null ? new UserFsrsSettings() : new UserFsrsSettings { ParametersJson = json };

        Assert.Empty(settings.GetParametersOnce());
    }

    [Fact]
    public void Scheduler_CustomParameters_ShouldProduceDifferentStability()
    {
        var customParameters = (double[])FsrsConstants.DefaultParameters.Clone();
        customParameters[2] = 5.0;

        var defaultScheduler = CreateSchedulerWithoutFuzzing();
        var customScheduler = new FsrsScheduler(parameters: customParameters, enableFuzzing: false);
        var reviewDateTime = GetTestDateTime();

        var defaultCard = CreateNewCard();
        var customCard = CreateNewCard();

        (defaultCard, _) = defaultScheduler.ReviewCard(defaultCard, FsrsRating.Good, reviewDateTime);
        (customCard, _) = customScheduler.ReviewCard(customCard, FsrsRating.Good, reviewDateTime);

        Assert.NotEqual(defaultCard.Stability, customCard.Stability);
    }
}
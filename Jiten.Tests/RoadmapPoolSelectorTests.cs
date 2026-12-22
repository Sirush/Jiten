using FluentAssertions;
using Jiten.Core.Data;
using Jiten.Core.Data.Billing;
using Jiten.Core.Services;

namespace Jiten.Tests;

public class RoadmapPoolSelectorTests
{
    private static List<RoadmapPoolDeck> Decks(int count) =>
        Enumerable.Range(1, count).Select(i => new RoadmapPoolDeck(i, MediaType.Anime, DifficultyFamily.Shows, 5.0 * i / count)).ToList();

    /// <summary>Taste falls as the id rises, from 1 to 0.</summary>
    private static Dictionary<int, double> Falling(int count) => Enumerable.Range(1, count).ToDictionary(i => i, i => 1 - (double)i / count);

    private static Dictionary<int, float> Cosines(IReadOnlyDictionary<int, double> scores) => scores.ToDictionary(s => s.Key, s => (float)s.Value);

    private static RoadmapPoolInput Input(int count, int cap, RoadmapCandidateMode mode = RoadmapCandidateMode.CatalogWide,
                                          double lean = 0, Func<int, double>? coverage = null, IReadOnlySet<int>? planning = null,
                                          IReadOnlyDictionary<int, double>? taste = null, IReadOnlyDictionary<int, float>? goal = null) => new()
    {
        Settings = new RoadmapDefinition { CandidateMode = mode, ContentSimilarity = lean, ComprehensionFloor = 0.80 },
        Available = Decks(count),
        Planning = planning ?? new HashSet<int>(),
        Taste = taste ?? new Dictionary<int, double>(),
        GoalSimilarity = goal ?? new Dictionary<int, float>(),
        Coverage = coverage,
        Cap = cap
    };

    [Fact]
    public void Select_KeepsEveryReadableTitle_WhenTheyFitTheCap()
    {
        var readable = new HashSet<int> { 3, 250, 777, 999 };

        var picked = RoadmapPoolSelector.Select(Input(1000, 100, coverage: id => readable.Contains(id) ? 0.9 : 0.1));

        picked.Should().HaveCount(100).And.OnlyHaveUniqueItems().And.Contain(readable);
    }

    [Fact]
    public void Select_FillsTheRest_WithTheTitlesNearestTheFloor()
    {
        var picked = RoadmapPoolSelector.Select(Input(1000, 100, coverage: id => id <= 50 ? 0.9 : 0.7 - id / 10000.0));

        picked.Should().BeEquivalentTo(Enumerable.Range(1, 100));
    }

    [Fact]
    public void Select_ReservesRoomForTitlesEarlierStepsCouldUnlock()
    {
        var picked = RoadmapPoolSelector.Select(Input(1000, 100, coverage: id => id <= 900 ? 0.9 : 0.6));

        picked.Should().HaveCount(100);
        picked.Count(id => id > 900).Should().Be((int)(100 * RoadmapPoolSelector.LockedShare));
    }

    [Fact]
    public void Select_CountsTitlesJustUnderTheFloorAsReadable_BecauseStoredCoverageLags()
    {
        var picked = RoadmapPoolSelector.Select(Input(1000, 100, coverage: id => id == 500 ? 0.76 : id <= 20 ? 0.9 : 0.2));

        picked.Should().Contain(500);
    }

    [Fact]
    public void Select_ListOnly_NeverReachesOutsideTheList()
    {
        var input = Input(1000, 100, RoadmapCandidateMode.ListOnly, planning: new HashSet<int> { 5, 600, 5000 },
                          taste: Falling(1000), goal: Cosines(Falling(1000)));

        RoadmapPoolSelector.Select(input).Should().BeEquivalentTo([5, 600]);
    }

    [Fact]
    public void Select_ListOnly_WithNothingPlanned_IsEmptyRatherThanTheWholeCatalogue()
    {
        RoadmapPoolSelector.Select(Input(1000, 100, RoadmapCandidateMode.ListOnly)).Should().BeEmpty();
    }

    [Fact]
    public void Select_Seeded_KeepsPlannedTitlesAheadOfSimilarOnes()
    {
        var planning = new HashSet<int> { 990, 991 };

        var picked = RoadmapPoolSelector.Select(Input(1000, 100, RoadmapCandidateMode.Seeded, planning: planning,
                                                      taste: Falling(1000), coverage: _ => 0.9));

        picked.Should().HaveCount(100).And.Contain(planning);
        picked.Where(id => !planning.Contains(id)).Should().BeEquivalentTo(Enumerable.Range(1, 98));
    }

    [Fact]
    public void Scope_Seeded_LeavesDissimilarTitlesOut_UntilTheUserAsksForSomethingDifferent()
    {
        var similar = RoadmapPoolSelector.Scope(Input(1000, 100, RoadmapCandidateMode.Seeded, taste: Falling(1000)));
        var different = RoadmapPoolSelector.Scope(Input(1000, 100, RoadmapCandidateMode.Seeded, lean: -1, taste: Falling(1000)));

        similar.Should().HaveCount(200);
        similar.Max(d => d.DeckId).Should().Be(200);
        different.Should().HaveCount(1000);
    }

    [Theory]
    [InlineData(RoadmapCandidateMode.Seeded)]
    [InlineData(RoadmapCandidateMode.CatalogWide)]
    public void Select_LeaningAway_YieldsALessSimilarPoolThanLeaningTowards(RoadmapCandidateMode mode)
    {
        var taste = Falling(1000);
        double Mean(double lean) => RoadmapPoolSelector.Select(Input(1000, 100, mode, lean, taste: taste)).Average(id => taste[id]);

        Mean(-3).Should().BeLessThan(Mean(-1));
        Mean(-1).Should().BeLessThan(Mean(1));
    }

    private static RoadmapPoolInput GoalInput(IReadOnlyList<RoadmapPoolDeck> decks, IReadOnlyDictionary<int, long> yield,
                                              int cap, Func<int, double>? coverage = null, double lean = 0,
                                              IReadOnlyDictionary<int, double>? taste = null, IReadOnlySet<int>? planning = null) => new()
    {
        Settings = new RoadmapDefinition { CandidateMode = RoadmapCandidateMode.CatalogWide, ContentSimilarity = lean, ComprehensionFloor = 0.80 },
        Available = decks,
        Taste = taste ?? new Dictionary<int, double>(),
        Planning = planning ?? new HashSet<int>(),
        GoalYield = yield,
        Coverage = coverage,
        Cap = cap
    };

    [Fact]
    public void Select_WithAGoal_LoadsBothTheFastestTeachersAndTheRichestOnes()
    {
        // 1-500: an hour each, best per hour. 501-1000: 200 hours each, teaching far more in total.
        var decks = Enumerable.Range(1, 1000)
                              .Select(i => new RoadmapPoolDeck(i, MediaType.Novel, DifficultyFamily.Novels, 3, i <= 500 ? 1 : 200)).ToList();
        var yield = decks.ToDictionary(d => d.DeckId, d => d.DeckId <= 500 ? 100L : 1000L);

        var picked = RoadmapPoolSelector.Select(GoalInput(decks, yield, 100));

        picked.Should().HaveCount(100).And.OnlyHaveUniqueItems();
        picked.Count(id => id <= 500).Should().Be(50);
    }

    [Fact]
    public void Select_WithAGoal_KeepsReadableTitlesToStartFrom_AndLeavesOutThoseTeachingNothing()
    {
        // The richest titles are all out of reach today; without the readable ones the route could not begin.
        var yield = Enumerable.Range(1, 990).ToDictionary(i => i, i => (long)i);

        var picked = RoadmapPoolSelector.Select(GoalInput(Decks(1000), yield, 100, id => id <= 30 ? 0.9 : 0.5));

        picked.Should().HaveCount(100).And.Contain(Enumerable.Range(1, 30)).And.Contain(990);
        picked.Should().NotContain(id => id > 990);
    }

    [Fact]
    public void Select_WithAGoal_PrefersTheUsersKindOfTitle_AndTheOnesTheyPlanned()
    {
        var decks = Decks(1000);
        var yield = decks.ToDictionary(d => d.DeckId, _ => 100L);

        var picked = RoadmapPoolSelector.Select(GoalInput(decks, yield, 100, lean: 1.5, taste: Falling(1000), planning: new HashSet<int> { 999 }));

        picked.Should().BeEquivalentTo(Enumerable.Range(1, 99).Append(999));
    }

    [Fact]
    public void Select_WithAGoalNoTitleTeaches_StillLoadsTitles_SoTheRunCanSayTheGoalIsReady()
    {
        RoadmapPoolSelector.Select(GoalInput(Decks(1000), new Dictionary<int, long>(), 100)).Should().HaveCount(100);
    }

    [Fact]
    public void Scope_Seeded_IsNarrowerThanEverything_EvenWhenEveryTitleFitsTheCap()
    {
        int Scoped(int available) => RoadmapPoolSelector.Scope(Input(available, 1500, RoadmapCandidateMode.Seeded, taste: Falling(available))).Count;

        Scoped(1000).Should().Be(200);
        Scoped(400).Should().Be(RoadmapPoolSelector.MinSimilar);
        Scoped(100).Should().Be(100);
    }

    [Fact]
    public void Scope_Seeded_StillAddsSimilarTitles_ToAListLongerThanTheirShare()
    {
        var planning = Enumerable.Range(601, 300).ToHashSet();

        var scope = RoadmapPoolSelector.Scope(Input(1000, 1500, RoadmapCandidateMode.Seeded, planning: planning, taste: Falling(1000)));

        scope.Select(d => d.DeckId).Should().BeEquivalentTo(Enumerable.Range(1, 200).Concat(planning));
    }

    [Fact]
    public void Scope_Seeded_AddsTitlesCloseToTheGoal()
    {
        // The goal resembles exactly what the user's history does not.
        var nearGoal = Cosines(Falling(1000)).ToDictionary(p => p.Key, p => -p.Value);

        var scope = RoadmapPoolSelector.Scope(Input(1000, 100, RoadmapCandidateMode.Seeded, taste: Falling(1000), goal: nearGoal));

        scope.Select(d => d.DeckId).Should().OnlyHaveUniqueItems().And.Contain(Enumerable.Range(901, 100));
    }

    [Fact]
    public void LeaningSample_StaysInRange_WithoutRepeats_AtAnyLean()
    {
        var ordered = Enumerable.Range(0, 1000).ToList();

        foreach (var lean in new[] { 0, 0.5, 1, 3 })
        foreach (var take in new[] { 1, 100, 999, 1000 })
            RoadmapPoolSelector.LeaningSample(ordered, take, lean).Should().HaveCount(take).And.OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(200_000, 0L, 4.2, 20.0)]
    [InlineData(200_000, 7_200_000L, 4.2, 2.0)]
    [InlineData(0, 0L, 4.2, 0.0)]
    [InlineData(200_000, 0L, -1.0, 10.0)]
    public void Hours_UsesTimedSpeechFirst_ThenTheSpeedForTheTitlesDifficulty(int characters, long speech, double difficulty, double expected)
    {
        int[] speeds = [30000, 25000, 20000, 15000, 10000, 5000];

        RoadmapLength.Hours(characters, speech, difficulty, speeds).Should().BeApproximately(expected, 1e-9);
    }
}

using FluentAssertions;
using Jiten.Core.Data;
using Jiten.Core.Services;

namespace Jiten.Tests;

public class RoadmapTasteTests
{
    private const int Romance = 1;
    private const int Crime = 2;

    private static RoadmapTasteTitle Title(int id, MediaType type, params int[] tags) => new(id, type, tags.Select(RoadmapTaste.TagKey).ToArray());

    private static IReadOnlyDictionary<int, float> NoVocabulary(IReadOnlyCollection<int> read) => new Dictionary<int, float>();

    [Fact]
    public void Score_WithNothingRead_IsEmpty()
    {
        RoadmapTaste.Score([Title(1, MediaType.Anime)], [], NoVocabulary).Should().BeEmpty();
    }

    [Fact]
    public void Score_RanksTheMediaTypesAndGenresTheUserReads_AboveTheOthers()
    {
        var titles = new[]
        {
            Title(1, MediaType.VisualNovel, Romance), Title(2, MediaType.VisualNovel, Crime),
            Title(3, MediaType.Drama, Romance), Title(4, MediaType.Drama, Crime)
        };

        var taste = RoadmapTaste.Score(titles, [Title(90, MediaType.VisualNovel, Romance), Title(91, MediaType.VisualNovel, Romance)], NoVocabulary);

        taste[1].Should().Be(1);
        taste[4].Should().Be(0);
        taste[3].Should().BeGreaterThan(taste[4]);
        taste[2].Should().BeGreaterThan(taste[4]);
    }

    [Fact]
    public void Score_VocabularySeparatesTitlesThatAreOtherwiseAlike()
    {
        var titles = new[] { Title(1, MediaType.Novel), Title(2, MediaType.Novel), Title(3, MediaType.Novel) };

        var taste = RoadmapTaste.Score(titles, [Title(90, MediaType.Novel)], _ => new Dictionary<int, float> { [1] = -0.2f, [2] = 0.1f, [3] = 0.6f });

        taste.Should().BeEquivalentTo(new Dictionary<int, double> { [1] = 0, [2] = 0.5, [3] = 1 });
    }

    [Fact]
    public void Score_WithTwoSeparateTastes_PrefersEitherOneToABlendOfThem()
    {
        var titles = new[] { Title(1, MediaType.Anime, Romance), Title(2, MediaType.Anime, Crime), Title(3, MediaType.Anime, Romance, Crime), Title(4, MediaType.Anime, 9) };
        var read = Enumerable.Range(90, 4).Select(i => Title(i, MediaType.Anime, Romance)).Concat(Enumerable.Range(100, 4).Select(i => Title(i, MediaType.Anime, Crime)));

        var taste = RoadmapTaste.Score(titles, read.ToList(), NoVocabulary);

        taste[1].Should().BeGreaterThan(taste[3]);
        taste[2].Should().BeGreaterThan(taste[3]);
        taste[3].Should().BeGreaterThan(taste[4]);
    }

    [Fact]
    public void Score_ComparesVocabularyWithinTheMediaType_OnceEnoughOfItWasRead()
    {
        var read = Enumerable.Range(90, 3).Select(i => Title(i, MediaType.Anime)).Concat(Enumerable.Range(100, 3).Select(i => Title(i, MediaType.Drama))).ToList();
        IReadOnlyDictionary<int, float> Vocabulary(IReadOnlyCollection<int> ids) =>
            ids.Count == 3 && ids.Contains(90) ? new Dictionary<int, float> { [1] = 0.9f, [2] = 0.1f } : new Dictionary<int, float> { [1] = 0.1f, [2] = 0.9f };

        var taste = RoadmapTaste.Score([Title(1, MediaType.Anime), Title(2, MediaType.Anime)], read, Vocabulary);

        taste[1].Should().Be(1);
    }

    [Fact]
    public void Score_ATitleWithoutGenresOrTags_RanksBetweenAMatchAndAMismatch()
    {
        var titles = new[] { Title(1, MediaType.Novel, Romance), Title(2, MediaType.Novel), Title(3, MediaType.Novel, Crime) };

        var taste = RoadmapTaste.Score(titles, [Title(90, MediaType.Novel, Romance)], NoVocabulary);

        taste[2].Should().BeGreaterThan(taste[3]).And.BeLessThan(taste[1]);
    }

    private static readonly RoadmapTasteTitle[] Catalogue =
        Enumerable.Range(1, 40).Select(i => Title(i, MediaType.Anime, i % 4 == 0 ? Romance : i % 4 == 1 ? Crime : 10 + i)).ToArray();

    private static List<RoadmapTasteTitle> Read(int from, int count, int tag) => Enumerable.Range(from, count).Select(i => Title(i, MediaType.Anime, tag)).ToList();

    private static List<int> GroupSizes(List<RoadmapTasteTitle> read) => RoadmapTaste.Groups(read, Catalogue, (_, _) => 0).Select(g => g.Count).ToList();

    [Fact]
    public void Groups_KeepsOneTasteWhole_AndSeparatesTwo()
    {
        GroupSizes(Read(100, 8, Romance)).Should().Equal(8);
        GroupSizes([.. Read(100, 8, Romance), .. Read(200, 5, Crime)]).Should().Equal(8, 5);
    }

    [Fact]
    public void Groups_ACoupleOfOddTitles_AreNotATasteOfTheirOwn()
    {
        GroupSizes([.. Read(100, 8, Romance), .. Read(200, 2, Crime)]).Should().Equal(10);
    }

    [Fact]
    public void Groups_PlacesEveryTitle_WhenTheHistoryIsTooLongToCompareInFull()
    {
        GroupSizes([.. Read(1000, 450, Romance), .. Read(2000, 150, Crime)]).Should().Equal(450, 150);
    }

    [Fact]
    public void Balance_SharesPicksInProportionToWhatWasRead()
    {
        var balance = new RoadmapTasteBalance([9, 3], 1.5);
        var picks = new int[2];

        for (var i = 0; i < 8; i++)
        {
            var group = balance.Weight(0) >= balance.Weight(1) ? 0 : 1;
            balance.Pick(group);
            picks[group]++;
        }

        picks.Should().Equal(6, 2);
    }

    [Fact]
    public void Balance_FollowsTheSharesLessClosely_WhenThePlanBarelyLeans()
    {
        double AfterOnePick(double lean)
        {
            var balance = new RoadmapTasteBalance([6, 6], lean);
            balance.Pick(0);
            return balance.Weight(0);
        }

        AfterOnePick(0.1).Should().BeInRange(0.9, 1);
        AfterOnePick(0.75).Should().BeGreaterThan(AfterOnePick(1.5));
        AfterOnePick(3).Should().Be(AfterOnePick(1.5));
    }

    [Fact]
    public void Balance_LeavesOneTaste_UnknownTitles_AndNeutralPlansAlone()
    {
        var single = new RoadmapTasteBalance([12], 1.5);
        single.Pick(0);
        single.Weight(0).Should().Be(1);

        var neutral = new RoadmapTasteBalance([6, 6], 0);
        neutral.Pick(0);
        neutral.Weight(0).Should().Be(1);
        new RoadmapTasteBalance([6, 6], 1.5).Weight(-1).Should().Be(1);
    }

    [Fact]
    public void Weight_FollowsTheSetting_AndStaysFiniteAtTheEnds()
    {
        RoadmapTaste.Weight(0.9, 0).Should().Be(1);
        RoadmapTaste.Weight(RoadmapTaste.Neutral, 3).Should().Be(1);
        RoadmapTaste.Weight(0.9, 1.5).Should().BeGreaterThan(1);
        RoadmapTaste.Weight(0.9, -1.5).Should().BeLessThan(1);
        RoadmapTaste.Weight(1, 3).Should().BeInRange(1, 1000);
        RoadmapTaste.Weight(0, 3).Should().BeInRange(0.001, 1);
    }
}

using FluentAssertions;
using Jiten.Api.Helpers;
using Jiten.Core.Data.JMDict;

namespace Jiten.Tests;

public class KanjiReadingGroupsTests
{
    [Fact]
    public void ReadingBases_MapsSoundChangesToTheirReading()
    {
        var bases = KanjiReadingDecomposer.ReadingBases(["イチ", "イツ"], ["ひと", "ひと.つ"]);

        bases["いっ"].Should().Be("いち");
        bases["びと"].Should().Be("ひと");
        bases["いち"].Should().Be("いち");
        bases.Should().NotContainKey("いっつ");
    }

    [Fact]
    public void ReadingBases_KeepsAReadingThatIsAlsoAnotherReadingsSoundChange()
    {
        var bases = KanjiReadingDecomposer.ReadingBases(["ハ", "バ"], []);

        bases["ば"].Should().Be("ば");
        bases["ぱ"].Should().Be("は");
    }

    [Fact]
    public void MergeSoundChanges_FoldsVariantsIntoTheBaseGroupInFrequencyOrder()
    {
        var groups = new List<ReadingWordGroup>
        {
            new("いっ", 2, [new RankedForm(1, 0, 50), new RankedForm(2, 0, 0)]),
            new("いち", 1, [new RankedForm(3, 0, 10)]),
            new("ひと", 1, [new RankedForm(4, 0, 5)]),
            new("ついたち", 1, [new RankedForm(5, 0, 900)])
        };
        var bases = KanjiReadingDecomposer.ReadingBases(["イチ"], ["ひと"]);

        var merged = KanjiWordRanking.MergeSoundChanges(groups, bases);

        merged.Select(g => g.Reading).Should().Equal("いち", "ついたち", "ひと");
        merged[0].TotalWords.Should().Be(3);
        merged[0].Words.Select(w => w.WordId).Should().Equal(3, 1, 2);
    }
}

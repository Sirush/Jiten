using FluentAssertions;
using Jiten.Api.Helpers;

namespace Jiten.Tests;

public class KanjiCommonWordsTests
{
    private static ReadingWordGroup Group(string reading, params (int WordId, int Rank)[] words) =>
        new(reading, words.Length, words.Select(w => new RankedForm(w.WordId, 0, w.Rank)).ToArray());

    [Fact]
    public void CommonWords_TakesOnePerReadingBeforeASecondFromAnyReading()
    {
        var groups = new[] { Group("しん", (1, 10), (2, 20), (3, 30)), Group("もり", (4, 500)) };

        var picks = KanjiWordRanking.CommonWords(null, groups, _ => false, 3);

        picks.Select(w => w.WordId).Should().Equal(1, 4, 2);
    }

    [Fact]
    public void CommonWords_PutsTheLeadFirstAndNeverRepeatsIt()
    {
        var groups = new[] { Group("しん", (1, 10), (2, 20)), Group("もり", (4, 500)) };

        var picks = KanjiWordRanking.CommonWords((2, 0), groups, _ => false, 3);

        picks.Select(w => (w.WordId, w.FrequencyRank)).Should().Equal((2, 20), (1, 10), (4, 500));
    }

    [Fact]
    public void CommonWords_SkipsExcludedAndUnrankedWords()
    {
        var groups = new[] { Group("しん", (1, 10), (2, 0), (3, 30)) };

        var picks = KanjiWordRanking.CommonWords((1, 0), groups, id => id == 1, 3);

        picks.Select(w => w.WordId).Should().Equal(3);
    }

    [Fact]
    public void CommonWords_CoversAnotherReadingOnlyWithAFrequentWord()
    {
        var groups = new[] { Group("しん", (1, 10), (2, 20), (3, 30)), Group("てい", (4, 25_000)) };

        var picks = KanjiWordRanking.CommonWords(null, groups, _ => false, 3);

        picks.Select(w => w.WordId).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void CommonWords_LeavesSlotsEmptyRatherThanListARareWord()
    {
        var groups = new[] { Group("しょう", (1, 14_000), (2, 43_000), (3, 81_000)) };

        var picks = KanjiWordRanking.CommonWords(null, groups, _ => false, 3);

        picks.Select(w => w.WordId).Should().Equal(1, 2);
    }

    [Theory]
    [InlineData("お邪魔", "邪魔")]
    [InlineData("ご飯", "飯")]
    [InlineData("御中", "中")]
    [InlineData("邪魔", "邪魔")]
    [InlineData("御", "御")]
    public void WithoutHonorificPrefix_DropsALeadingHonorific(string text, string expected) =>
        KanjiWordRanking.WithoutHonorificPrefix(text).Should().Be(expected);
}

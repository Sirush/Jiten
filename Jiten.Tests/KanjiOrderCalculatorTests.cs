using FluentAssertions;
using Jiten.Core.Data.JMDict;

namespace Jiten.Tests;

public class KanjiOrderCalculatorTests
{
    private static Kanji K(string character, short? grade, int? frequencyRank, short strokes = 5) =>
        new() { Character = character, Grade = grade, FrequencyRank = frequencyRank, StrokeCount = strokes };

    private static KanjiComponent Part(string kanji, string component, string? original = null) =>
        new() { KanjiCharacter = kanji, Component = component, Original = original };

    private static string Ordered(Dictionary<string, int> order) => string.Concat(order.OrderBy(o => o.Value).Select(o => o.Key));

    [Fact]
    public void Compute_PutsEveryComponentBeforeTheKanjiBuiltFromIt()
    {
        var kanji = new[] { K("時", 2, 25), K("寺", 2, 1192), K("日", 1, 1), K("土", 1, 300), K("寸", 6, 2000) };
        var components = new[] { Part("時", "日"), Part("時", "寺"), Part("時", "土"), Part("時", "寸"), Part("寺", "土"), Part("寺", "寸") };

        Ordered(KanjiOrderCalculator.Compute(kanji, components)).Should().Be("日土寸寺時");
    }

    [Fact]
    public void Compute_RareComponentIsPulledForwardInsteadOfHoldingTheKanjiBack()
    {
        var kanji = new[] { K("曜", 2, 900), K("隹", null, 6322), K("日", 1, 1), K("週", 2, 500), K("鬱", 8, 2000) };
        var components = new[] { Part("曜", "日"), Part("曜", "隹") };

        Ordered(KanjiOrderCalculator.Compute(kanji, components)).Should().Be("日週隹曜鬱");
    }

    [Fact]
    public void Compute_OriginalFormOfAVariantCountsAsAComponent()
    {
        var kanji = new[] { K("休", 1, 600), K("人", 1, 5), K("木", 1, 300) };
        var components = new[] { Part("休", "亻", "人"), Part("休", "木") };

        Ordered(KanjiOrderCalculator.Compute(kanji, components)).Should().Be("人木休");
    }

    [Fact]
    public void Compute_CycleAndSelfReferenceStillRankEveryKanjiOnce()
    {
        var kanji = new[] { K("甲", 3, 10), K("乙", 3, 20), K("丙", 3, 30) };
        var components = new[] { Part("甲", "乙"), Part("乙", "甲"), Part("丙", "丙") };

        var order = KanjiOrderCalculator.Compute(kanji, components);

        order.Values.Should().BeEquivalentTo([1, 2, 3]);
    }

    [Fact]
    public void Compute_UnrankedKanjiSortAfterRankedOnesOfTheSameGrade()
    {
        var kanji = new[] { K("乙", null, null, 1), K("甲", null, 0, 2), K("丙", null, 4000, 9) };

        Ordered(KanjiOrderCalculator.Compute(kanji, [])).Should().Be("丙乙甲");
    }
}

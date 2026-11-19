using FluentAssertions;
using Jiten.Core.Data.JMDict;

namespace Jiten.Tests;

public class KanjiAnchorWordGeneratorTests
{
    private static Kanji K(string character, string[] on, string[] kun) =>
        new() { Character = character, OnReadings = [..on], KunReadings = [..kun] };

    private static KanjiAnchorWordGenerator.Candidate C(string kanji, string text, string reading, int rank, string pos = "n") =>
        new(kanji, reading, text.GetHashCode(), 0, text, rank, pos.Split(','), pos.Split(','));

    private static string? Pick(Kanji kanji, params KanjiAnchorWordGenerator.Candidate[] candidates) =>
        KanjiAnchorWordGenerator.Pick(kanji, candidates)?.Text;

    [Fact]
    public void Pick_StandaloneKunWordBeatsAMoreFrequentCompound()
    {
        var kanji = K("夫", ["フ", "フウ", "ブ"], ["おっと", "それ"]);

        Pick(kanji, C("夫", "大丈夫", "ぶ", 102, "adj-na"), C("夫", "夫", "おっと", 2159)).Should().Be("夫");
    }

    [Fact]
    public void Pick_VerbWithOkuriganaBeatsACompound()
    {
        var kanji = K("食", ["ショク", "ジキ"], ["く.う", "た.べる"]);

        Pick(kanji, C("食", "食事", "しょく", 900, "n,vs"), C("食", "食べる", "た", 1100, "v1,vt")).Should().Be("食べる");
    }

    [Fact]
    public void Pick_AffixIsNotTreatedAsAStandaloneWord()
    {
        var kanji = K("化", ["カ", "ケ"], ["ば.ける"]);

        Pick(kanji, C("化", "化", "か", 2128, "suf"), C("化", "変化", "か", 2500, "n,vs")).Should().Be("変化");
    }

    [Fact]
    public void Pick_ReadingTheKanjiDoesNotHaveEarnsNoStandaloneBonus()
    {
        var kanji = K("漢", ["カン"], []);

        Pick(kanji, C("漢", "漢", "おとこ", 17230), C("漢", "漢字", "かん", 7586)).Should().Be("漢字");
    }

    [Fact]
    public void Pick_HonorificPrefixedFormLosesToTheBareWord()
    {
        var kanji = K("前", ["ゼン"], ["まえ"]);

        Pick(kanji, C("前", "お前", "まえ", 101, "pn"), C("前", "前", "まえ", 106)).Should().Be("前");
    }

    [Fact]
    public void Pick_RareStandaloneWordLosesToACommonCompound()
    {
        var kanji = K("威", ["イ"], ["おど.す"]);

        Pick(kanji, C("威", "威す", "おど", 60000, "v5s,vt"), C("威", "威力", "い", 4344)).Should().Be("威力");
    }

    [Fact]
    public void Pick_SkipsNamesAndFormsWithDigits()
    {
        var kanji = K("個", ["コ", "カ"], []);

        Pick(kanji, C("個", "１個", "こ", 10), C("個", "個山", "こ", 20, "surname"), C("個", "個人", "こ", 2417)).Should().Be("個人");
        Pick(kanji, C("個", "個山", "こ", 20, "place")).Should().BeNull();
    }
}

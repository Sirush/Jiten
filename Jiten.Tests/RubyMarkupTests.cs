using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Xunit;

namespace Jiten.Tests;

public class RubyMarkupTests
{
    [Theory]
    [InlineData("食[た]べる", "たべる")]
    [InlineData("候ふ[そうろう]", "そうろう")]
    [InlineData("御[おん]入[い]り候ふ[そうろう]", "おんいりそうろう")]
    [InlineData("何[なん]カ[か]月[げつ]", "なんかげつ")]
    [InlineData("何[なん]ヶ[か]月[げつ]", "なんかげつ")]
    [InlineData("β[ベータ]カロテン", "ベータカロテン")]
    [InlineData("食べ物[もの]", null)]
    public void KanaFromRubyTextReadsEveryBase(string ruby, string? expected)
    {
        RubyTextHelper.KanaFromRubyText(ruby).Should().Be(expected);
    }

    [Theory]
    [InlineData("候ふ", "そうろう", "候ふ[そうろう]")]
    [InlineData("御入り候ふ", "おんいりそうろう", "御入[おんい]り候ふ[そうろう]")]
    [InlineData("崇まふ", "あがまう", "崇まふ[あがまう]")]
    [InlineData("言ふ方無し", "いうかたなし", "言ふ[いう]方無[かたな]し")]
    [InlineData("一口商ひ", "ひとくちあきない", "一口商ひ[ひとくちあきない]")]
    [InlineData("萌ゑ", "もえ", "萌ゑ[もえ]")]
    [InlineData("候ふ", "さぶらう", "候ふ[さぶらう]")]
    [InlineData("元どうり", "もとどおり", null)]
    [InlineData("大ちゅき", "だいすき", null)]
    [InlineData("花は桜木人は武士", "はなはさくらぎ、ひとはぶし", null)]
    public void HistoricalSpellingsPutTheReadingOverTheirKana(string text, string kana, string? expected)
    {
        RubyTextHelper.GuessHistoricalRubyText(text, kana).Should().Be(expected);
    }

    [Fact]
    public void EnrichFormsFillsHistoricalSpellingsAndPrefersAPlainGuess()
    {
        List<JmDictWordForm> forms =
        [
            Form(0, "候ふ", JmDictFormType.KanjiForm), Form(1, "土ふまず", JmDictFormType.KanjiForm),
            Form(2, "そうろう", JmDictFormType.KanaForm), Form(3, "つちふまず", JmDictFormType.KanaForm)
        ];

        RubyTextHelper.EnrichForms(forms);

        forms[0].RubyText.Should().Be("候ふ[そうろう]");
        forms[1].RubyText.Should().Be("土[つち]ふまず");
    }

    [Fact]
    public void SentenceFuriganaCoversTheKanaInsideABase()
    {
        SentenceFurigana.Align("御入り候ふ", "御[おん]入[い]り候ふ[そうろう]").Should().Equal((0, 1, "おん"), (1, 1, "い"), (3, 2, "そうろう"));
        SentenceFurigana.Align("何カ月", "何[なん]カ[か]月[げつ]").Should().Equal((0, 1, "なん"), (1, 1, "か"), (2, 1, "げつ"));
    }

    [Theory]
    [InlineData("候ふ[そうろう]", " 候ふ[そうろう]")]
    [InlineData("御[おん]入[い]り候ふ[そうろう]", " 御[おん]入[い]り 候ふ[そうろう]")]
    [InlineData("何[なん]カ[か]月[げつ]", " 何[なん]カ[か]月[げつ]")]
    [InlineData("食べ物[もの]", "食べ 物[もの]")]
    public void AnkiFuriganaSpacesBasesWithKana(string ruby, string expected)
    {
        DeckDownloadService.ToAnkiFurigana(ruby).Should().Be(expected);
    }

    [Theory]
    [InlineData("候ふ[そうろう]", "そうろう")]
    [InlineData("何[なん]カ[か]月[げつ]", "なんかげつ")]
    [InlineData("鋏", "")]
    [InlineData("食べ物[もの]", "べもの")]
    public void DownloadReadingNeverRepeatsTheKanaOfABase(string ruby, string expected)
    {
        DeckDownloadService.KanaReading(ruby).Should().Be(expected);
    }

    [Fact]
    public void TtsReadsTheWholeBase()
    {
        TtsService.RubyToTtsKana("御[おん]入[い]り候ふ[そうろう]").Should().Be("おんいりそうろう");
        TtsService.RubyToTtsKana("〆[しめ]切[きり]").Should().Be("しめきり");
    }

    [Fact]
    public void RedundancyLinksAHistoricalSpellingToItsKana()
    {
        List<JmDictWordForm> forms = [Form(0, "候ふ", JmDictFormType.KanjiForm), Form(1, "そうろう", JmDictFormType.KanaForm)];
        RubyTextHelper.EnrichForms(forms);

        RedundancyGraphHelper.BuildEdges(forms).Should().Contain(((byte)0, (byte)1));
    }

    private static JmDictWordForm Form(short readingIndex, string text, JmDictFormType type) =>
        new() { WordId = 1, ReadingIndex = readingIndex, Text = text, RubyText = text, FormType = type };
}

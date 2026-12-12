using FluentAssertions;
using Jiten.Parser;
using Xunit;

namespace Jiten.Tests;

public class FuriganaOffsetMapTests
{
    private static (string Annotated, string Clean, FuriganaOffsetMap Map) Build(string annotated)
    {
        var (clean, hints) = FuriganaHintExtractor.Extract(annotated);
        return (annotated, clean, new FuriganaOffsetMap(hints));
    }

    [Theory]
    [InlineData("{漢字'かんじ}を{勉強'べんきょう}する")]
    [InlineData("窓が{開'あ}いた。")]
    [InlineData("{羚'かも}{羊'しか}を見た")]
    [InlineData("お{取'と}り{寄'よ}せ")]
    [InlineData("ふりがなのない文")]
    public void EveryCleanCharacter_MapsToItselfInTheAnnotatedText(string annotated)
    {
        var (_, clean, map) = Build(annotated);

        for (int i = 0; i < clean.Length; i++)
            annotated[map.ToAnnotated(i)].Should().Be(clean[i], $"clean offset {i}");
    }

    [Fact]
    public void WholeBaseSpan_StaysInsideTheBraces()
    {
        var (annotated, _, map) = Build("{漢字'かんじ}を読む");

        var (start, end) = map.ToAnnotated(0, 2);

        annotated[start..end].Should().Be("漢字");
    }

    [Fact]
    public void SpanAcrossBaseAndOkurigana_HoldsTheMarkupBetweenThem()
    {
        var (annotated, _, map) = Build("窓が{開'あ}いた。");

        var (start, end) = map.ToAnnotated(2, 5);

        annotated[start..end].Should().Be("開'あ}いた");
    }

    [Fact]
    public void SpanAcrossTwoHints_StartsAndEndsOnBaseCharacters()
    {
        var (annotated, _, map) = Build("{羚'かも}{羊'しか}を見た");

        var (start, end) = map.ToAnnotated(0, 2);

        annotated[start..end].Should().Be("羚'かも}{羊");
    }

    [Fact]
    public void PlainSpanAfterAHint_SkipsTheReading()
    {
        var (annotated, _, map) = Build("{彼女'かのじょ}の家");

        var (start, end) = map.ToAnnotated(2, 3);

        annotated[start..end].Should().Be("の");
        start.Should().Be(annotated.LastIndexOf('の'));
    }

    [Fact]
    public void NoHints_LeavesOffsetsUnchanged()
    {
        var map = new FuriganaOffsetMap([]);

        map.ToAnnotated(3, 7).Should().Be((3, 7));
    }
}

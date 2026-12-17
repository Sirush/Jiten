using FluentAssertions;
using Jiten.Api.Helpers;

namespace Jiten.Tests;

public class TokenPositionHelperTests
{
    [Fact]
    public void ExactMatch_ReturnsPositionAndTokenLength()
    {
        var (pos, len) = TokenPositionHelper.FindTokenInSource("じゃない", "ない", 0);
        pos.Should().Be(2);
        len.Should().Be(2);
    }

    [Fact]
    public void ExactMatch_RespectsStartFrom()
    {
        var source = "ないものはない";
        var (pos, len) = TokenPositionHelper.FindTokenInSource(source, "ない", 3);
        pos.Should().Be(5);
        len.Should().Be(2);
    }

    [Fact]
    public void FuzzyMatch_SkipsInternalChoonpu()
    {
        var (pos, len) = TokenPositionHelper.FindTokenInSource("じゃなーい", "ない", 0);
        pos.Should().Be(2);
        len.Should().Be(3, "source span includes the skipped ー");
    }

    [Fact]
    public void FuzzyMatch_SkipsSpacesInsideAMergedToken()
    {
        var (pos, len) = TokenPositionHelper.FindTokenInSource("彼は頭  が痛い。", "頭が痛い", 0);
        pos.Should().Be(2);
        len.Should().Be(6, "source span includes the skipped spaces");
    }

    [Fact]
    public void FuzzyMatch_SkipsMultipleChoonpu()
    {
        var (pos, len) = TokenPositionHelper.FindTokenInSource("なーーい", "ない", 0);
        pos.Should().Be(0);
        len.Should().Be(4, "source span includes both skipped ー");
    }

    [Fact]
    public void NoMatch_ReturnsNegativeOne()
    {
        var (pos, len) = TokenPositionHelper.FindTokenInSource("こんにちは", "ない", 0);
        pos.Should().Be(-1);
        len.Should().Be(0);
    }

    [Fact]
    public void FuzzyMatch_DoesNotSkipNonChoonpuCharacters()
    {
        // ー is the only character that gets skipped; other characters should not be ignored
        var (pos, _) = TokenPositionHelper.FindTokenInSource("なXい", "ない", 0);
        pos.Should().Be(-1);
    }

    [Fact]
    public void ExactMatch_TakesPriorityOverLeadingChoonpu()
    {
        // "ーない" contains an exact match for "ない" at index 1, so the exact path wins
        var (pos, len) = TokenPositionHelper.FindTokenInSource("ーない", "ない", 0);
        pos.Should().Be(1);
        len.Should().Be(2);
    }

    [Fact]
    public void ExactMatch_EmptyToken()
    {
        var (pos, len) = TokenPositionHelper.FindTokenInSource("何か", "", 0);
        pos.Should().Be(0);
        len.Should().Be(0);
    }

    [Fact]
    public void FuzzyMatch_StartFromMiddle()
    {
        var source = "なーいXXなーい";
        var (pos, len) = TokenPositionHelper.FindTokenInSource(source, "ない", 4);
        pos.Should().Be(5);
        len.Should().Be(3);
    }

    [Theory]
    [InlineData("とんでもねえ", "とんでもない", 0, 6)]
    [InlineData("しょうがねえ", "しょうがない", 0, 6)]
    [InlineData("来イ", "来い", 0, 2)]
    [InlineData("見せぇ", "見さい", 0, 3)]
    [InlineData("切断された頚動脈から", "頸動脈", 5, 3)] // PreprocessText normalizes 頚 → 頸
    public void ReversePreprocessing_MapsNormalizedTokenBackToSource(string source, string token, int expectedPos, int expectedLen)
    {
        var (pos, len) = TokenPositionHelper.FindTokenInSource(source, token, 0);
        pos.Should().Be(expectedPos);
        len.Should().Be(expectedLen);
    }

    [Fact]
    public void FuzzyMatch_SkipsEllipsis()
    {
        var (pos, len) = TokenPositionHelper.FindTokenInSource("襲撃……されて", "襲撃されて", 0);
        pos.Should().Be(0);
        len.Should().Be(7, "source span includes the skipped ……");
    }

    [Fact]
    public void FuzzyMatch_SkipsLineBreakInsideMergedToken()
    {
        // The analyser tokenises across line breaks, so ことに\nなりまして comes back as one token
        var source = "喫茶店しようということに\nなりまして";
        var (pos, len) = TokenPositionHelper.FindTokenInSource(source, "ことになりまして", 0);
        pos.Should().Be(9);
        len.Should().Be(9, "source span includes the skipped newline");
    }

    [Fact]
    public void FuzzyMatch_SkipsCarriageReturnLineFeed()
    {
        var source = "ことに\r\nなりまして";
        var (pos, len) = TokenPositionHelper.FindTokenInSource(source, "ことになりまして", 0);
        pos.Should().Be(0);
        len.Should().Be(10, "source span includes the skipped \\r\\n");
    }

    [Fact]
    public void FuzzyMatch_DoesNotStartOnASkippedCharacter()
    {
        // Anchoring on the token's first character keeps the leading newline out of the span,
        // which would otherwise report the token as starting in the previous paragraph
        var source = "まして\nほたるんは";
        var (pos, len) = TokenPositionHelper.FindTokenInSource(source, "ほたるんは", 0);
        pos.Should().Be(4);
        len.Should().Be(5);
    }
}

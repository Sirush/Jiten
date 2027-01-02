using FluentAssertions;
using Jiten.Parser.Scoring;

namespace Jiten.Tests;

public class KanaScriptDifferenceTests
{
    [Theory]
    [InlineData("ねこ", "ネコ", true)]
    [InlineData("ネこ", "ねコ", true)]
    [InlineData("ゔゝゞ", "ヴヽヾ", true)]
    [InlineData("食べる", "食ベル", true)]
    [InlineData("人", "会", false)]
    [InlineData("会", "人", false)]
    [InlineData("ねこ", "ねこた", false)]
    [InlineData("ねこ", "ネカ", false)]
    public void IsPureKanaScriptDifference_OnlyAcceptsKanaPairs(string a, string b, bool expected) =>
        KanaScoringHelpers.IsPureKanaScriptDifference(a, b).Should().Be(expected);
}

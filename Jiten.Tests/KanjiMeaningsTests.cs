using FluentAssertions;
using Jiten.Api.Helpers;

namespace Jiten.Tests;

public class KanjiMeaningsTests
{
    [Theory]
    [InlineData("kettle lid radical (no. 8)", "kettle lid")]
    [InlineData("net radical variant (no. 122)", "net")]
    [InlineData("clothing radical (no. 145", "clothing")]
    [InlineData("katakana no radical (no. 4)", "katakana no")]
    [InlineData("radical number 9", "radical number 9")]
    [InlineData("variant of radical 125", "variant of radical 125")]
    [InlineData("water", "water")]
    public void RadicalLabel_KeepsTheNameOfARadicalNote(string meaning, string expected)
    {
        KanjiMeanings.RadicalLabel(meaning).Should().Be(expected);
    }

    [Theory]
    [InlineData("one radical (no.1)", true)]
    [InlineData("radical number 9", true)]
    [InlineData("(kokuji)", true)]
    [InlineData("radical (chem)", false)]
    [InlineData("root", false)]
    public void IsNote_SpotsKanjidicNotes(string meaning, bool expected)
    {
        KanjiMeanings.IsNote(meaning).Should().Be(expected);
    }
}

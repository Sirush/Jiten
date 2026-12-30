using System.Reflection;
using FluentAssertions;
using Jiten.Core.Data;
using Jiten.Parser;

namespace Jiten.Tests;

public class WordInfoEditTests
{
    [Fact]
    public void Copy_CarriesEveryProperty()
    {
        var source = new WordInfo();
        var writable = typeof(WordInfo).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.SetMethod != null).ToList();
        foreach (var property in writable)
            property.SetValue(source, NonDefaultValue(property.PropertyType));

        var copy = new WordInfo(source);

        foreach (var property in writable)
            property.GetValue(copy).Should().Be(property.GetValue(source), $"{property.Name} must survive a copy");
    }

    [Fact]
    public void Recut_MakesTheNewSurfaceItsOwnLemma_AndInheritsTheRest()
    {
        var source = Token("美しくも", 10, 14).PinTo(1);
        source.PartOfSpeechSection1 = PartOfSpeechSection.Common;
        source.IsPersonNameContext = true;

        var cut = source.Recut("美しく", "", pos: PartOfSpeech.IAdjective, end: source.At(3));

        cut.Should().BeEquivalentTo(new
        {
            Text = "美しく", DictionaryForm = "美しく", NormalizedForm = "美しく", Reading = "", StartOffset = 10, EndOffset = 13,
            PartOfSpeech = PartOfSpeech.IAdjective, PartOfSpeechSection1 = PartOfSpeechSection.Common, IsPersonNameContext = true,
            PreMatchedWordId = 1
        });
        source.Text.Should().Be("美しくも");
    }

    [Fact]
    public void Recut_NormalisesToTheLemma_UnlessGiven()
    {
        var source = Token("した", 0, 2);

        source.Recut("し", "シ", lemma: "する").NormalizedForm.Should().Be("する");
        source.Recut("し", "シ", lemma: "する", normalized: "為る").NormalizedForm.Should().Be("為る");
    }

    [Fact]
    public void WithSurface_KeepsTheLemma()
    {
        var source = Token("出", 0, 1);
        source.DictionaryForm = "出る";
        source.NormalizedForm = "出る";

        var extended = source.WithSurface("出た", "デタ", end: 2);

        extended.Text.Should().Be("出た");
        extended.DictionaryForm.Should().Be("出る");
        extended.NormalizedForm.Should().Be("出る");
        extended.EndOffset.Should().Be(2);
    }

    [Fact]
    public void Offsets_StayUnknown_WhenTheTokenHasNone()
    {
        var word = new WordInfo { Text = "たわけ" };

        word.At(1).Should().Be(-1);
        word.FromEnd(1).Should().Be(-1);
    }

    [Fact]
    public void Absorb_ExtendsOverTheNextToken()
    {
        var word = Token("食べ", 0, 2).Absorb(Token("ば", 2, 3));

        word.Text.Should().Be("食べば");
        word.StartOffset.Should().Be(0);
        word.EndOffset.Should().Be(3);
    }

    [Fact]
    public void PinTo_ReplacesTheEarlierPinAsAWhole()
    {
        var word = Token("目", 0, 1).PinTo(1, 2, ["past"], PinGuards.Compounds | PinGuards.MisparseGates);
        word.HardPinned.Should().BeTrue();
        word.PinnedByRewriteRule.Should().BeTrue();

        word.PinTo(5);

        word.PreMatchedWordId.Should().Be(5);
        word.PreMatchedReadingIndex.Should().BeNull();
        word.PreMatchedConjugations.Should().BeNull();
        word.HardPinned.Should().BeFalse();
        word.PinnedByRewriteRule.Should().BeFalse();
        word.Pin!.Source.Should().Be(nameof(PinTo_ReplacesTheEarlierPinAsAWhole));

        word.PinTo(null);
        word.Pin.Should().BeNull();
    }

    [Fact]
    public void Repinning_ACopy_LeavesTheOriginal()
    {
        var word = Token("目", 0, 1).PinTo(1);

        new WordInfo(word).PinTo(2);

        word.PreMatchedWordId.Should().Be(1);
    }

    [Fact]
    public void ShapedBy_NamesTheLastStageThatChangedTheSurface()
    {
        var sudachi = new WordInfo { Text = "食べ" };

        sudachi.Recut("食べ", "タベ", source: "Repin").ShapedBy.Should().BeNull("the surface did not change");
        sudachi.Recut("食", "タ", source: "Split").SetText("食べる", "Merge").ShapedBy.Should().Be("Merge");
        new WordInfo(sudachi).Absorb(new WordInfo { Text = "た" }).ShapedBy
            .Should().Be(nameof(ShapedBy_NamesTheLastStageThatChangedTheSurface));
    }

    private static WordInfo Token(string text, int start, int end) =>
        WordInfo.Fresh(text, text, PartOfSpeech.Noun, start, end);

    private static object NonDefaultValue(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return "値";
        if (type == typeof(bool)) return true;
        if (type == typeof(int)) return 7;
        if (type == typeof(WordPin)) return new WordPin { WordId = 7 };
        if (type == typeof((int, byte))) return (7, (byte)3);
        if (type == typeof(WordChoice)) return new WordChoice(WordChoiceKind.Context, "rule");
        if (type.IsEnum) return Enum.GetValues(type).GetValue(3)!;
        throw new NotSupportedException($"Add a sample value for {type}");
    }
}

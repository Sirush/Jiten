using System.Text;
using FluentAssertions;
using Jiten.Api.Helpers;
using Jiten.Api.Services;

namespace Jiten.Parser.Tests;

public class ImportTextDecoderTests
{
    private const string Words = "食べる,たべる\n飲む,のむ\n図書館,としょかん\n";

    private static readonly Encoding ShiftJis = CodePagesEncodingProvider.Instance.GetEncoding(932)!;

    [Fact]
    public void Decode_ReadsUtf8() =>
        ImportTextDecoder.Decode(Encoding.UTF8.GetBytes(Words)).Should().Be(Words);

    [Fact]
    public void Decode_ReadsUtf16WithByteOrderMark() =>
        ImportTextDecoder.Decode([..Encoding.Unicode.GetPreamble(), ..Encoding.Unicode.GetBytes(Words)]).Should().Be(Words);

    [Fact]
    public void Decode_ReadsShiftJis() =>
        ImportTextDecoder.Decode(ShiftJis.GetBytes(Words)).Should().Be(Words);

    [Fact]
    public void Decode_KeepsUtf8WhenOneCharacterIsDamaged()
    {
        var text = string.Concat(Enumerable.Repeat(Words, 50));
        byte[] bytes = [..Encoding.UTF8.GetBytes(text), 0xFF];

        ImportTextDecoder.Decode(bytes).Should().StartWith(text);
    }

    [Fact]
    public void Decode_RejectsUnknownEncoding()
    {
        var act = () => ImportTextDecoder.Decode([0xFF, 0xFF, 0x80, 0xFF]);

        act.Should().Throw<ImportFileException>().WithMessage("*UTF-8*");
    }

    [Fact]
    public void Decode_RejectsEucJpInsteadOfReadingItAsShiftJis()
    {
        var eucJp = CodePagesEncodingProvider.Instance.GetEncoding(20932)!.GetBytes(Words);

        var act = () => ImportTextDecoder.Decode(eucJp);

        act.Should().Throw<ImportFileException>();
    }

    [Fact]
    public void LimitFullText_ReportsOnlyTextThatWasCut()
    {
        var atLimit = new string('あ', DeckImportService.MaxFullTextChars);

        DeckImportService.LimitFullText(atLimit).Should().Be((atLimit, (int?)null));
        DeckImportService.LimitFullText(atLimit + "い").Should().Be((atLimit, (int?)DeckImportService.MaxFullTextChars));
    }
}

using System.Globalization;
using System.Text;

namespace Jiten.Api.Helpers;

/// <summary>The message is shown to the user as is.</summary>
public class ImportFileException(string message, Exception? inner = null) : Exception(message, inner);

public static class ImportTextDecoder
{
    public const string UnsupportedEncodingMessage = "The text encoding of this file is not supported. Save the file as UTF-8 and try again.";

    private const int ShiftJisCodePage = 932;
    private const char ReplacementChar = '\uFFFD';
    private const int MaxReplacementPercent = 1;

    private static readonly Encoding StrictShiftJis =
        CodePagesEncodingProvider.Instance.GetEncoding(ShiftJisCodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    public static async Task<string> DecodeAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return Decode(buffer.ToArray());
    }

    /// <summary>Tolerates a few invalid bytes in UTF-8, so one damaged character does not reject or re-interpret a whole file.</summary>
    public static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();

        var replacements = text.Count(c => c == ReplacementChar);
        if (replacements == 0) return text;

        var nonAscii = text.Count(c => !char.IsAscii(c));
        if (replacements * 100L <= nonAscii * (long)MaxReplacementPercent) return text;

        try
        {
            var shiftJis = StrictShiftJis.GetString(bytes);
            if (LooksLikeShiftJis(shiftJis)) return shiftJis;
        }
        catch (DecoderFallbackException ex)
        {
            throw new ImportFileException(UnsupportedEncodingMessage, ex);
        }

        throw new ImportFileException(UnsupportedEncodingMessage);
    }

    /// <summary>Code page 932 decodes almost any bytes: undefined ones become control or private-use characters, and EUC-JP becomes mostly half-width katakana.</summary>
    private static bool LooksLikeShiftJis(string text)
    {
        var nonAscii = 0;
        var halfWidthKatakana = 0;
        foreach (var c in text)
        {
            if (char.IsAscii(c)) continue;
            if (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.PrivateUse) return false;
            nonAscii++;
            if (c is >= '\uFF61' and <= '\uFF9F') halfWidthKatakana++;
        }

        return halfWidthKatakana * 2 <= nonAscii;
    }
}

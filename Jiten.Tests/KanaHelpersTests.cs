using FluentAssertions;
using Jiten.Core;
using WanaKanaShaapu;
using Xunit;

namespace Jiten.Tests;

public class KanaHelpersTests
{
    // IsAllKana replaces WanaKana.IsKana on the parse hot path; it must agree on every BMP char.
    [Fact]
    public void IsAllKanaMatchesWanaKanaForEveryChar()
    {
        var mismatches = new List<string>();
        for (int i = 0; i <= 0xFFFF; i++)
        {
            char c = (char)i;
            if (char.IsSurrogate(c)) continue;
            var s = c.ToString();
            if (WanaKana.IsKana(s) != JapaneseTextHelper.IsAllKana(s))
                mismatches.Add($"U+{i:X4}");
        }

        mismatches.Should().BeEmpty(string.Join(",", mismatches));
    }

    // HiraganaToKatakana replaces WanaKana.ToKatakana for kana-only surfaces of up to three chars;
    // single chars and every pair in the kana blocks must agree.
    [Fact]
    public void HiraganaToKatakanaMatchesWanaKanaOnKanaInput()
    {
        var mismatches = new List<string>();
        for (int i = 0x3040; i <= 0x30FF; i++)
        {
            var single = ((char)i).ToString();
            if (WanaKana.ToKatakana(single) != JapaneseTextHelper.HiraganaToKatakana(single))
                mismatches.Add(single);
            for (int j = 0x3040; j <= 0x30FF; j++)
            {
                var pair = new string([(char)i, (char)j]);
                if (WanaKana.ToKatakana(pair) != JapaneseTextHelper.HiraganaToKatakana(pair))
                    mismatches.Add(pair);
            }
        }

        mismatches.Should().BeEmpty(string.Join(",", mismatches.Take(40)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("かな")]
    [InlineData("カナ")]
    [InlineData("かナー")]
    [InlineData("か・な")]
    [InlineData("かn")]
    [InlineData("漢字")]
    [InlineData("ゝゞ")]
    [InlineData("ｶﾅ")]
    public void IsAllKanaMatchesWanaKanaForStrings(string s)
    {
        JapaneseTextHelper.IsAllKana(s).Should().Be(WanaKana.IsKana(s));
    }

    private const string Alphabet = "aiueonkstchyrgdbpwzjxlAKSTN' .,!?-~()「」。、ーっッんンかカきキゃャヶヮをヲ漢字ａＡ１1・…";

    [Fact]
    public void ConversionMatchesWanaKana()
    {
        var random = new Random(20261209);
        var mismatches = new List<string>();

        for (var n = 0; n < 50_000; n++)
        {
            var s = new string(Enumerable.Range(0, random.Next(1, 9)).Select(_ => Alphabet[random.Next(Alphabet.Length)]).ToArray());

            foreach (var lvm in new[] { true, false })
                if (ResultOrExceptionName(() => WanaKana.ToHiragana(s, new DefaultOptions { ConvertLongVowelMark = lvm }))
                    != ResultOrExceptionName(() => JapaneseTextHelper.ToHiraganaKeepingSmallKana(s, lvm)))
                    mismatches.Add($"hiragana {s}/{lvm}");

            if (ResultOrExceptionName(() => WanaKana.ToKatakana(s)) != ResultOrExceptionName(() => JapaneseTextHelper.ToKatakana(s)))
                mismatches.Add($"katakana {s}");
        }

        mismatches.Should().BeEmpty(string.Join(" | ", mismatches.Take(30)));
    }

    [Theory]
    [InlineData("ℝ.", "ℝ。")]
    [InlineData("ka ℝ, ka", "か ℝ、 か")]
    [InlineData("ℂℝ!", "ℂℝ！")]
    [InlineData("ℝ", "ℝ")]
    public void ConversionKeepsUppercaseLettersWithoutALowercaseForm(string input, string hiragana)
    {
        JapaneseTextHelper.ToHiraganaKeepingSmallKana(input).Should().Be(hiragana);
        JapaneseTextHelper.ToHiragana(input, convertLongVowelMark: false).Should().Be(hiragana);
        JapaneseTextHelper.ToKatakana(input).Should().Be(WanaKana.ToKatakana(hiragana, new DefaultOptions { PassRomaji = true }));
    }

    [Fact]
    public void ConvertsTextOfAnyLength()
    {
        JapaneseTextHelper.ToHiraganaKeepingSmallKana(string.Concat(Enumerable.Repeat("konnichiha, ", 20_000)))
                          .Should().Be(string.Concat(Enumerable.Repeat("こんにちは、 ", 20_000)));
        JapaneseTextHelper.ToHiraganaKeepingSmallKana(string.Concat(Enumerable.Repeat("ka", 20_000)))
                          .Should().Be(new string('か', 20_000));
        JapaneseTextHelper.ToHiraganaKeepingSmallKana(string.Concat(Enumerable.Repeat("ℝka", 1_000)) + "!")
                          .Should().Be(string.Concat(Enumerable.Repeat("ℝか", 1_000)) + "！");
    }

    private static string ResultOrExceptionName(Func<string> convert)
    {
        try
        {
            return convert();
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }
}

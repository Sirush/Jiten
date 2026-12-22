using System.Text;
using System.Text.RegularExpressions;

namespace Jiten.Core.Data.JMDict;

public static class RubyTextHelper
{
    private const string BaseCharPattern = @"(?:[㐀-䶿一-鿿\uF900-﫿０-ｚ々〆〇〻ヵヶ]|[\uD840-\uD8BF][\uDC00-\uDFFF])";

    /// <summary>The text a reading covers: kanji plus any kana written before the bracket (候ふ[そうろう]), or one counter kana or symbol (カ[か]月). Must match RUBY_BASE in rubyMarkup.ts.</summary>
    public const string BasePattern = $@"(?:{BaseCharPattern}+[぀-ヿ]*|[カケ\u0370-\u03FF\u2E80-\u2EFF\u337B-\u337E㋿○◎△〃〒〼＆ℓ⌀])";

    private static readonly Dictionary<char, char> HistoricalKana = new()
    {
        ['は'] = 'わ', ['ひ'] = 'い', ['ふ'] = 'う', ['へ'] = 'え', ['ほ'] = 'お', ['ゐ'] = 'い', ['ゑ'] = 'え'
    };

    private static bool IsBaseChar(char ch) => ch is not ('[' or ']') && (!JapaneseTextHelper.IsKana(ch) || ch is 'ヵ' or 'ヶ');

    /// <summary>Index of the bracket closing off the ruby base that starts at <paramref name="start"/>, or -1 when none starts there.</summary>
    public static int FindBaseEnd(string rubyText, int start)
    {
        var end = start;
        while (end < rubyText.Length && IsBaseChar(rubyText[end])) end++;

        if (end > start)
            while (end < rubyText.Length && JapaneseTextHelper.IsKana(rubyText[end])) end++;
        else if (end < rubyText.Length && rubyText[end] is 'カ' or 'ケ')
            end++;

        return end > start && end < rubyText.Length && rubyText[end] == '[' ? end : -1;
    }

    /// <summary>Where the kana that belong to the ruby base begin in the text before a bracket (1 for 候ふ); the text's length when the base has none.</summary>
    public static int BaseKanaStart(ReadOnlySpan<char> textBeforeBracket)
    {
        var start = textBeforeBracket.Length;
        while (start > 0 && !IsBaseChar(textBeforeBracket[start - 1])) start--;
        return start == 0 ? textBeforeBracket.Length : start;
    }

    public static string? GuessRubyText(string kanjiText, string kanaText)
    {
        var chars = kanjiText.ToCharArray();
        var kana = kanaText.ToCharArray();

        int prefixKana = 0;
        while (prefixKana < chars.Length && prefixKana < kana.Length
               && JapaneseTextHelper.IsKana(chars[prefixKana]) && JapaneseTextHelper.KanaEqual(chars[prefixKana], kana[prefixKana]))
            prefixKana++;

        int suffixKana = 0;
        while (suffixKana < chars.Length - prefixKana
               && suffixKana < kana.Length - prefixKana
               && JapaneseTextHelper.IsKana(chars[chars.Length - 1 - suffixKana])
               && JapaneseTextHelper.KanaEqual(chars[chars.Length - 1 - suffixKana], kana[kana.Length - 1 - suffixKana]))
            suffixKana++;

        var midKanji = chars.AsSpan(prefixKana, chars.Length - prefixKana - suffixKana);
        var midKana = kana.AsSpan(prefixKana, kana.Length - prefixKana - suffixKana);

        if (midKanji.Length == 0 || midKana.Length == 0) return null;

        var kanjiRuns = new List<(int Start, int End)>();
        int i = 0;
        while (i < midKanji.Length)
        {
            if (!JapaneseTextHelper.IsKana(midKanji[i]))
            {
                int start = i;
                while (i < midKanji.Length && !JapaneseTextHelper.IsKana(midKanji[i])) i++;
                kanjiRuns.Add((start, i));
            }
            else
            {
                i++;
            }
        }

        if (kanjiRuns.Count == 0) return null;

        if (kanjiRuns.Count == 1 && !midKanji.ToArray().Any(JapaneseTextHelper.IsKana))
        {
            var prefix = new string(chars, 0, prefixKana);
            var suffix = suffixKana > 0 ? new string(chars, chars.Length - suffixKana, suffixKana) : "";
            var kanjiPart = new string(midKanji);
            var reading = new string(midKana);
            return $"{prefix}{kanjiPart}[{reading}]{suffix}";
        }

        var kanaSegments = new List<string>();
        for (int j = 0; j < midKanji.Length; j++)
        {
            if (JapaneseTextHelper.IsKana(midKanji[j]))
            {
                if (kanaSegments.Count == 0 || !JapaneseTextHelper.IsKana(midKanji[j - 1]))
                    kanaSegments.Add("");
                kanaSegments[^1] += midKanji[j];
            }
        }

        var midKanaStr = new string(midKana.ToArray().Select(JapaneseTextHelper.KatakanaToHiragana).ToArray());
        var parts = new List<string>();
        var remaining = midKanaStr;
        bool valid = true;
        foreach (var sep in kanaSegments)
        {
            var normalizedSep = new string(sep.Select(JapaneseTextHelper.KatakanaToHiragana).ToArray());
            int idx = remaining.IndexOf(normalizedSep, StringComparison.Ordinal);
            if (idx == -1) { valid = false; break; }
            parts.Add(remaining[..idx]);
            remaining = remaining[(idx + normalizedSep.Length)..];
        }
        if (valid) parts.Add(remaining);

        if (!valid || parts.Count != kanjiRuns.Count) return null;
        if (parts.Any(p => p.Length == 0)) return null;

        var sb = new StringBuilder();
        sb.Append(chars, 0, prefixKana);
        int runIdx = 0;
        for (int j = 0; j < midKanji.Length; j++)
        {
            if (!JapaneseTextHelper.IsKana(midKanji[j]))
            {
                if (runIdx < kanjiRuns.Count && j == kanjiRuns[runIdx].Start)
                {
                    var kanjiPart = new string(midKanji.Slice(kanjiRuns[runIdx].Start, kanjiRuns[runIdx].End - kanjiRuns[runIdx].Start));
                    sb.Append($"{kanjiPart}[{parts[runIdx]}]");
                    j = kanjiRuns[runIdx].End - 1;
                    runIdx++;
                }
            }
            else
            {
                sb.Append(midKanji[j]);
            }
        }
        if (suffixKana > 0)
            sb.Append(chars, chars.Length - suffixKana, suffixKana);
        return sb.ToString();
    }

    /// <summary>Ruby for a pre-reform spelling whose okurigana is not read as written: 候ふ with そうろう gives 候ふ[そうろう].</summary>
    public static string? GuessHistoricalRubyText(string kanjiText, string kanaText)
    {
        if (!kanjiText.Skip(1).Any(HistoricalKana.ContainsKey) || !kanaText.All(JapaneseTextHelper.IsKana)) return null;

        var runs = new List<(int Start, int End)>();
        var pattern = new StringBuilder("^");
        for (var i = 0; i < kanjiText.Length;)
        {
            var start = i;
            while (i < kanjiText.Length && !JapaneseTextHelper.IsKana(kanjiText[i])) i++;
            if (i > start)
            {
                runs.Add((start, i));
                pattern.Append("(.+?)");
                continue;
            }

            var kana = JapaneseTextHelper.KatakanaToHiragana(kanjiText[i++]);
            pattern.Append('[').Append(kana);
            if (runs.Count > 0 && HistoricalKana.TryGetValue(kana, out var modern)) pattern.Append(modern);
            pattern.Append(']');
        }

        var reading = new string(kanaText.Select(JapaneseTextHelper.KatakanaToHiragana).ToArray());
        var match = Regex.Match(reading, pattern.Append('$').ToString());
        if (runs.Count == 0 || !match.Success) return null;

        var sb = new StringBuilder(kanjiText[..runs[0].Start]);
        for (var r = 0; r < runs.Count; r++)
        {
            var (start, end) = runs[r];
            var group = match.Groups[r + 1];
            var readingEnd = group.Index + group.Length;
            var kanaEnd = r + 1 < runs.Count ? runs[r + 1].Start : kanjiText.Length;

            var covered = 0;
            for (var k = 0; k < kanaEnd - end; k++)
                if (JapaneseTextHelper.KatakanaToHiragana(kanjiText[end + k]) != reading[readingEnd + k]) covered = k + 1;

            sb.Append(kanjiText, start, end - start + covered)
              .Append('[').Append(reading, group.Index, group.Length + covered).Append(']')
              .Append(kanjiText, end + covered, kanaEnd - end - covered);
        }

        return sb.ToString();
    }

    /// <summary>Reading of a ruby-annotated surface: 食[た]べる gives たべる. Null when any base character lacks ruby.</summary>
    public static string? KanaFromRubyText(string? rubyText)
    {
        if (string.IsNullOrEmpty(rubyText)) return null;

        var sb = new StringBuilder();
        var i = 0;
        while (i < rubyText.Length)
        {
            var baseEnd = FindBaseEnd(rubyText, i);
            if (baseEnd < 0)
            {
                if (!JapaneseTextHelper.IsKana(rubyText[i])) return null;
                sb.Append(rubyText[i++]);
                continue;
            }

            var close = rubyText.IndexOf(']', baseEnd + 1);
            if (close < 0) return null;

            sb.Append(rubyText, baseEnd + 1, close - baseEnd - 1);
            i = close + 1;
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }

    /// <summary>Kana reading of this specific form, falling back to the word's lowest-index kana form when its ruby can't be parsed.</summary>
    public static string FormReading(JmDictWordForm form, IEnumerable<JmDictWordForm> wordForms)
    {
        if (form.FormType == JmDictFormType.KanaForm) return form.Text;
        return KanaFromRubyText(form.RubyText)
               ?? wordForms.Where(f => f.FormType == JmDictFormType.KanaForm).MinBy(f => f.ReadingIndex)?.Text
               ?? form.Text;
    }

    private static string? FindBestGuess(JmDictWordForm kanjiForm, IEnumerable<JmDictWordForm> allForms)
    {
        var kanaForms = allForms
            .Where(f => f.FormType == JmDictFormType.KanaForm)
            .OrderBy(f => f.ReadingIndex)
            .ToList();
        if (kanaForms.Count == 0) return null;

        var sameIndex = kanaForms.FirstOrDefault(f => f.ReadingIndex == kanjiForm.ReadingIndex);
        if (sameIndex != null)
        {
            var guess = GuessRubyText(kanjiForm.Text, sameIndex.Text);
            if (guess != null) return guess;
        }

        foreach (var kf in kanaForms)
        {
            if (kf == sameIndex) continue;
            var guess = GuessRubyText(kanjiForm.Text, kf.Text);
            if (guess != null) return guess;
        }

        return kanaForms.Select(kf => GuessHistoricalRubyText(kanjiForm.Text, kf.Text)).FirstOrDefault(guess => guess != null);
    }

    private static bool NeedsRubyInference(JmDictWordForm form)
        => form.FormType == JmDictFormType.KanjiForm && !form.RubyText.Contains('[');

    public static void EnrichForms(Dictionary<(int, short), JmDictWordForm> forms)
    {
        var byWord = forms.Values.GroupBy(f => f.WordId);
        foreach (var group in byWord)
        {
            var allForms = group.ToList();
            foreach (var form in allForms)
            {
                if (!NeedsRubyInference(form)) continue;
                var guess = FindBestGuess(form, allForms);
                if (guess != null) form.RubyText = guess;
            }
        }
    }

    public static void EnrichForms(List<JmDictWordForm> forms)
    {
        var byWord = forms.GroupBy(f => f.WordId);
        foreach (var group in byWord)
        {
            var allForms = group.ToList();
            foreach (var form in allForms)
            {
                if (!NeedsRubyInference(form)) continue;
                var guess = FindBestGuess(form, allForms);
                if (guess != null) form.RubyText = guess;
            }
        }
    }
}

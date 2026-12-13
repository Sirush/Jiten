using Jiten.Core.Data.JMDict;

namespace Jiten.Parser.Scoring;

internal static class FuriganaHintScorer
{
    private const int MatchBonus = 500;

    public static int Score(FormCandidate candidate, string? hintHiragana, string? surface = null)
    {
        if (hintHiragana is null) return 0;

        foreach (var form in candidate.Word.Forms)
        {
            if (form.FormType != JmDictFormType.KanaForm) continue;

            var formHiragana = KanaScoringHelpers.ToNormalizedHiragana(form.Text, convertLongVowelMark: false);
            if (MatchesReading(formHiragana, hintHiragana) || MatchesInflected(candidate.Form.Text, formHiragana, surface, hintHiragana))
                return MatchBonus;
        }

        return 0;
    }

    private static bool MatchesReading(string formHiragana, string hintHiragana) =>
        formHiragana == hintHiragana || KanaNormalizer.MatchesIgnoringKanaSize(formHiragana, hintHiragana);

    /// <summary>A hint on an inflected token reads its surface (あいた for 開いた), so only the stems are compared and the ending must be the one written.</summary>
    private static bool MatchesInflected(string dictionaryText, string dictionaryHiragana, string? surface, string hintHiragana)
    {
        if (surface is null) return false;

        int okurigana = 0;
        while (okurigana < dictionaryText.Length && okurigana < dictionaryHiragana.Length
               && dictionaryText[^(okurigana + 1)] == dictionaryHiragana[^(okurigana + 1)])
            okurigana++;
        if (okurigana == 0 || okurigana == dictionaryText.Length) return false;

        int stemLength = dictionaryText.Length - okurigana;
        if (!surface.AsSpan().StartsWith(dictionaryText.AsSpan(0, stemLength), StringComparison.Ordinal)) return false;

        var ending = KanaScoringHelpers.ToNormalizedHiragana(surface[stemLength..], convertLongVowelMark: false);
        if (!hintHiragana.EndsWith(ending, StringComparison.Ordinal)) return false;

        return MatchesReading(dictionaryHiragana[..^okurigana], hintHiragana[..^ending.Length]);
    }
}

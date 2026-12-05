using System.Text.RegularExpressions;

namespace Jiten.Api.Helpers;

public static partial class KanjiMeanings
{
    /// <summary>Drops the notes KANJIDIC lists as meanings ("one radical (no.1)", "(kokuji)"); a kanji with nothing else keeps them.</summary>
    public static List<string> WithoutNotes(IReadOnlyCollection<string> meanings)
    {
        var real = meanings.Where(m => !IsNote(m)).ToList();
        return real.Count > 0 ? real : meanings.ToList();
    }

    public static bool IsNote(string meaning) => RadicalName().IsMatch(meaning) || BracketedNote().IsMatch(meaning);

    /// <summary>The name inside a radical note ("kettle lid radical (no. 8)" gives "kettle lid"); other text comes back unchanged.</summary>
    public static string RadicalLabel(string meaning)
    {
        var label = RadicalSuffix().Replace(meaning, "").Trim();
        return label.Length < 2 || label.EndsWith(" of", StringComparison.Ordinal) ? meaning : label;
    }

    [GeneratedRegex(@"\s*\bradical\b(\s+variant)?\s*(\((no\.?\s*)?\d+\)?|\d+)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex RadicalSuffix();

    [GeneratedRegex(@"\bradical\b.*\(no?\b|\bradical (number )?\d", RegexOptions.IgnoreCase)]
    private static partial Regex RadicalName();

    [GeneratedRegex(@"^\s*\([^()]*\)\s*$")]
    private static partial Regex BracketedNote();
}

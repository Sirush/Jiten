using System.Text;
using Jiten.Core;

namespace Jiten.Api.Helpers;

public static class KanjiCharacters
{
    public const string SingleRequiredError = "Send a single kanji character.";

    public static bool IsSingle(string? character)
        => character is { Length: 1 } && !char.IsSurrogate(character[0])
           || character is { Length: 2 } && char.IsSurrogatePair(character[0], character[1]);

    /// <summary>The kanji of a text in order of first appearance.</summary>
    public static IEnumerable<string> In(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!JapaneseTextHelper.IsKanji(rune)) continue;
            var character = rune.ToString();
            if (seen.Add(character))
                yield return character;
        }
    }
}

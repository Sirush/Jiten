using Jiten.Core.Data.JMDict;

namespace Jiten.Parser.Tests.Integration;

/// <summary>The JLPT level the KANJIDIC import writes for a kanji, so seeded rows hold what a real database holds.</summary>
public static class TestKanji
{
    private static readonly Dictionary<string, short> JlptLevels = KanjiScaleGroups.JlptLevels();

    public static short? JlptLevelOf(string character) => JlptLevels.TryGetValue(character, out var level) ? level : null;
}

namespace Jiten.Core.Data.User;

public enum KanjiDeckOrder : short
{
    ComponentOrder = 0,
    Grade = 1,
    FrequencyRank = 2,
    Jlpt = 3,
    ListOrder = 4,
    Occurrences = 5,

    /// <summary>The scale's own sequence: its groups in order, and each group's kanji in the list's order.</summary>
    Curriculum = 6,
    StrokeCount = 7
}

public enum KanjiDeckSource : short
{
    All = 0,
    Jouyou = 1,
    Jlpt = 2,
    Grade = 3,
    Media = 4,
    List = 5,
    Kanken = 6,
    WaniKani = 7,
    Rtk = 8,
    Klc = 9,
    Tmw = 10
}

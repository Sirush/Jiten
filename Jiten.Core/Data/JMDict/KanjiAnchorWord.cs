namespace Jiten.Core.Data.JMDict;

public enum KanjiAnchorWordSource
{
    Auto = 0,
    Curated = 1,

    /// <summary>Checked in a review pass; kept on regeneration like a curated row.</summary>
    Reviewed = 2
}

/// <summary>The one word a kanji is taught through.</summary>
public class KanjiAnchorWord
{
    public string KanjiCharacter { get; set; } = "";
    public int WordId { get; set; }
    public byte ReadingIndex { get; set; }
    public KanjiAnchorWordSource Source { get; set; }
    public string? Notes { get; set; }
}

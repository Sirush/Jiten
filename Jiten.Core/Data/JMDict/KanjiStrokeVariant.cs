namespace Jiten.Core.Data.JMDict;

/// <summary>An alternative KanjiVG drawing of a kanji: another stroke order, or its handwritten (Kaisho) form.</summary>
public class KanjiStrokeVariant
{
    public string Character { get; set; } = "";

    /// <summary>The KanjiVG file suffix, e.g. "HzFst", "Kaisho", "KaishoVtLst".</summary>
    public string Variant { get; set; } = "";

    public List<string> Paths { get; set; } = [];
    public List<string> StrokeTypes { get; set; } = [];
}

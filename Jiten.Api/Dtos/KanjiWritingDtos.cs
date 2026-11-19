namespace Jiten.Api.Dtos;

public class KanjiWritingPromptDto
{
    public string Character { get; set; } = "";
    public List<string> Meanings { get; set; } = [];
    public List<string> OnReadings { get; set; } = [];
    public List<string> KunReadings { get; set; } = [];
    public KanjiWritingReferenceDto Reference { get; set; } = new();
    public List<KanjiWritingVariantDto> Variants { get; set; } = [];

    /// <summary>Look-alike kanji the drawing is tested against, so that 玉 written without its dot is read as 王.</summary>
    public List<KanjiWritingConfusableDto> Confusables { get; set; } = [];
    public KanjiWritingWordDto? ExampleWord { get; set; }
}

public class KanjiWritingConfusableDto
{
    public string Character { get; set; } = "";
    public List<string> Paths { get; set; } = [];
    public List<string> StrokeTypes { get; set; } = [];
}

public class KanjiWritingReferenceDto
{
    public List<string> Paths { get; set; } = [];

    /// <summary>KanjiVG stroke class per stroke, parallel to Paths; "" when the source has none.</summary>
    public List<string> StrokeTypes { get; set; } = [];

    /// <summary>Stroke number label positions, flattened as x0, y0, x1, y1, ...</summary>
    public List<float> NumberPositions { get; set; } = [];
}

public class KanjiWritingVariantDto
{
    /// <summary>The KanjiVG file suffix, e.g. "HzFst" or "Kaisho".</summary>
    public string Name { get; set; } = "";
    public List<string> Paths { get; set; } = [];
    public List<string> StrokeTypes { get; set; } = [];
}

public class KanjiWritingWordDto
{
    public int WordId { get; set; }
    public byte ReadingIndex { get; set; }
    public string Text { get; set; } = "";
    public string Reading { get; set; } = "";

    /// <summary>UTF-16 index in Text of the first occurrence of the kanji.</summary>
    public int KanjiStart { get; set; }
    public string? Gloss { get; set; }
}

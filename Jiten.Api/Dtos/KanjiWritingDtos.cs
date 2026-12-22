namespace Jiten.Api.Dtos;

public class KanjiWritingPromptDto
{
    public string Character { get; set; } = "";
    public List<string> Meanings { get; set; } = [];
    public List<string> OnReadings { get; set; } = [];
    public List<string> KunReadings { get; set; } = [];
    public int StrokeCount { get; set; }

    /// <summary>Null for a kanji without KanjiVG data, which only the learner can grade.</summary>
    public KanjiWritingReferenceDto? Reference { get; set; }
    public List<KanjiWritingVariantDto> Variants { get; set; } = [];

    /// <summary>Look-alike kanji the drawing is tested against, so that 玉 written without its dot is read as 王.</summary>
    public List<KanjiWritingConfusableDto> Confusables { get; set; } = [];
    public KanjiWritingWordDto? ExampleWord { get; set; }
}

public abstract class KanjiWritingStrokesDto
{
    public List<string> Paths { get; set; } = [];

    /// <summary>KanjiVG stroke class per stroke, parallel to Paths; "" when the source has none.</summary>
    public List<string> StrokeTypes { get; set; } = [];
}

public class KanjiWritingConfusableDto : KanjiWritingStrokesDto
{
    public string Character { get; set; } = "";
}

public class KanjiWritingReferenceDto : KanjiWritingStrokesDto
{
    /// <summary>Stroke number label positions, flattened as x0, y0, x1, y1, ...</summary>
    public List<float> NumberPositions { get; set; } = [];
}

public class KanjiWritingVariantDto : KanjiWritingStrokesDto
{
    /// <summary>The KanjiVG file suffix, e.g. "HzFst" or "Kaisho".</summary>
    public string Name { get; set; } = "";
}

public record KanjiWritingWordDto
{
    public int WordId { get; set; }
    public byte ReadingIndex { get; set; }
    public string Text { get; set; } = "";
    public string Reading { get; set; } = "";

    /// <summary>UTF-16 index in Text of the first occurrence of the kanji.</summary>
    public int KanjiStart { get; set; }
    public string? Gloss { get; set; }
}

public class KanjiWritingBoxDto
{
    public string Character { get; set; } = "";

    /// <summary>UTF-16 index of the kanji in the word's text.</summary>
    public int Index { get; set; }
}

public class KanjiWritingWordItemDto
{
    public int WordId { get; set; }
    public byte ReadingIndex { get; set; }
    public string Text { get; set; } = "";
    public string Reading { get; set; } = "";
    public string? Gloss { get; set; }

    /// <summary>Every kanji of the word, in writing order.</summary>
    public List<KanjiWritingBoxDto> Kanji { get; set; } = [];
}

public class KanjiWritingWordPageDto
{
    public List<KanjiWritingWordItemDto> Items { get; set; } = [];

    /// <summary>Offset to ask the next page with; null when no words are left.</summary>
    public int? NextOffset { get; set; }
}

public class KanjiWritingSentenceDto
{
    public long SentenceId { get; set; }
    public string Text { get; set; } = "";

    /// <summary>UTF-16 span in Text of the word as it is inflected in the sentence.</summary>
    public int WordStart { get; set; }
    public int WordLength { get; set; }

    /// <summary>That span in kana.</summary>
    public string Reading { get; set; } = "";
}

public class KanjiCardSentenceDto : KanjiWritingSentenceDto
{
    /// <summary>The dictionary form asked for, which for a saved sentence is the word it was saved under.</summary>
    public KanjiWritingWordDto Word { get; set; } = new();

    /// <summary>One of the user's own example sentences; SentenceId is then the negated UserExampleSentenceId.</summary>
    public bool IsSaved { get; set; }
}

public class KanjiWritingDeckDto
{
    public int DeckId { get; set; }
    public string OriginalTitle { get; set; } = "";
    public string? RomajiTitle { get; set; }
    public string? EnglishTitle { get; set; }
}

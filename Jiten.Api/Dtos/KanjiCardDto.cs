using Jiten.Core.Data.FSRS;

namespace Jiten.Api.Dtos;

public class KanjiCardContentDto
{
    public string Character { get; set; } = "";
    public List<string> Meanings { get; set; } = [];
    public List<string> OnReadings { get; set; } = [];
    public List<string> KunReadings { get; set; } = [];
    public short StrokeCount { get; set; }
    public short? Grade { get; set; }
    /// <summary>Modern JLPT level, 5 = N5; the kanji dictionary endpoints still return KANJIDIC2's four-level value.</summary>
    public short? JlptLevel { get; set; }
    public List<KanjiCardComponentDto> Components { get; set; } = [];
    public KanjiNestedRadicalDto? NestedRadical { get; set; }

    /// <summary>Words containing the kanji that the user has learned (Young or better), grouped by the kanji's reading in them.</summary>
    public List<KanjiReadingWordsDto> KnownWords { get; set; } = [];

    /// <summary>Frequent words with the kanji that the user has not learned, the anchor word first.</summary>
    public List<WordSummaryDto> CommonWords { get; set; } = [];
}

public class KanjiCardComponentDto : KanjiComponentDto
{
    public bool Known { get; set; }
}

public class KanjiCardStateDto
{
    /// <summary>Null when the kanji has no card.</summary>
    public CardStateDto? Card { get; set; }
}

public class StudyKanjiCardDto
{
    public CardType CardType { get; set; } = CardType.Kanji;
    public long CardId { get; set; }
    public string Character { get; set; } = "";
    public int State { get; set; }
    public bool IsNewCard { get; set; }
    /// <summary>Current due date, echoed back by the client to undo a bury.</summary>
    public DateTime? Due { get; set; }
    public DateTime? LastReview { get; set; }
    public int Lapses { get; set; }
    public bool IsLeech { get; set; }
    public KanjiCardContentDto Kanji { get; set; } = new();
    public IntervalPreviewDto? IntervalPreview { get; set; }

    public string? SourceDeckName { get; set; }

    /// <summary>The deck kanji this new card was added for as a component; null for a kanji of the deck's own source.</summary>
    public string? ComponentOf { get; set; }

    /// <summary>A new word locked by the kanji gate until this kanji is learned; null for a kanji that comes from a deck.</summary>
    public string? NeededFor { get; set; }

    /// <summary>The user's own short note for the kanji, shown before the flip.</summary>
    public string? CardNote { get; set; }
}

public class KanjiGateListDto
{
    public KanjiGate Gate { get; set; }
    public int LockedWords { get; set; }
    public int TotalKanji { get; set; }
    public List<KanjiGateEntryDto> Kanji { get; set; } = [];
}

public class KanjiGateEntryDto
{
    public string Character { get; set; } = "";

    /// <summary>"new" for a kanji without a card, "learning" for one whose card is below the gate's tier.</summary>
    public string State { get; set; } = "";

    public int WordCount { get; set; }
    public List<string> Words { get; set; } = [];
}

public class ComponentGateListDto
{
    public ComponentGate Gate { get; set; }
    public int LockedWords { get; set; }
    public int TotalComponents { get; set; }
    public List<ComponentGateEntryDto> Components { get; set; } = [];
}

public class ComponentGateEntryDto
{
    public int WordId { get; set; }
    public byte ReadingIndex { get; set; }
    public string Text { get; set; } = "";

    /// <summary>"new" for a word without a card, "learning" for one that is tracked below the gate's tier.</summary>
    public string State { get; set; } = "";

    public int WordCount { get; set; }
    public List<string> Words { get; set; } = [];
}

public class RecentKanjiReviewDto
{
    public string Character { get; set; } = "";
    public int Rating { get; set; }
    public DateTime ReviewDateTime { get; set; }
    public int? ReviewDuration { get; set; }
    public int CardState { get; set; }
}

namespace Jiten.Core.Data.User;

public class UserStudyDeck
{
    public int UserStudyDeckId { get; set; }
    public string UserId { get; set; } = default!;
    public int? DeckId { get; set; }
    public StudyDeckType DeckType { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int SortOrder { get; set; }
    public int DownloadType { get; set; }
    public int Order { get; set; }
    public int MinFrequency { get; set; }
    public int MaxFrequency { get; set; }
    public float? TargetPercentage { get; set; }
    public int? MinOccurrences { get; set; }
    public int? MaxOccurrences { get; set; }
    public bool IsActive { get; set; } = true;
    public bool ExcludeKana { get; set; }
    public bool StartFromKnown { get; set; }

    public int? MinGlobalFrequency { get; set; }
    public int? MaxGlobalFrequency { get; set; }
    public string? PosFilter { get; set; }

    /// <summary>Frequency source for a GlobalDynamic deck; both null means the site-wide ranking.</summary>
    public MediaType? FrequencyMediaType { get; set; }

    public long? FrequencyListId { get; set; }

    public MediaGroupKind? GroupKind { get; set; }

    /// <summary>Franchise id, series id, or the line's anchor deck id.</summary>
    public int? GroupId { get; set; }

    /// <summary>JSON int[] of media types; null means every type.</summary>
    public string? GroupMediaTypes { get; set; }

    /// <summary>JSON int[] of deck ids.</summary>
    public string? GroupExcludedDeckIds { get; set; }

    public KanjiDeckOrder? KanjiOrder { get; set; }
    public KanjiDeckSource? KanjiSource { get; set; }

    /// <summary>JSON int[] of the media deck ids a Media-source kanji deck draws from.</summary>
    public string? KanjiSourceDeckIds { get; set; }

    /// <summary>First group of the Jlpt (5 = N5) or Grade source, in the practice page's group order; a To before From means From alone.</summary>
    public short? KanjiRangeFrom { get; set; }

    public short? KanjiRangeTo { get; set; }

    /// <summary>Lets the All source keep kanji with no grade, JLPT level or frequency rank.</summary>
    public bool KanjiIncludeRare { get; set; }

    /// <summary>Teaches the graded or JLPT kanji a deck kanji is built from just before it, even from outside the deck's source.</summary>
    public bool KanjiIncludeComponents { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<UserStudyDeckWord> Words { get; set; } = new();
    public List<UserStudyDeckKanji> KanjiList { get; set; } = new();
}

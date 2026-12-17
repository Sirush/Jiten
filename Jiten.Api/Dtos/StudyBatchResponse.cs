using System.Text.Json.Serialization;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;

namespace Jiten.Api.Dtos;

public class StudyBatchResponse
{
    public string SessionId { get; set; } = "";
    /// <summary>Each item is a <see cref="StudyCardDto"/> or, in kanji and interleaved sessions, a <see cref="StudyKanjiCardDto"/>, told apart by its cardType (absent on word items).</summary>
    public List<object> Cards { get; set; } = new();
    public int NewCardsRemaining { get; set; }
    public int ReviewsRemaining { get; set; }
    public int NewCardsToday { get; set; }
    public int ReviewsToday { get; set; }
    public DateTime ServerTime { get; set; }

    /// <summary>The mode the batch was built for; absent on word sessions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public StudySessionMode Mode { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter<StudySessionMode>))]
public enum StudySessionMode
{
    Words = 0,
    Kanji = 1,
    Interleaved = 2,
}

public class StudyCardDto
{
    public long CardId { get; set; }
    public int WordId { get; set; }
    public byte ReadingIndex { get; set; }
    public int State { get; set; }
    public bool IsNewCard { get; set; }
    /// <summary>Current due date, echoed back by the client to undo a bury.</summary>
    public DateTime? Due { get; set; }
    public DateTime? LastReview { get; set; }
    public int Lapses { get; set; }
    public bool IsLeech { get; set; }
    public string WordText { get; set; } = "";
    public string WordTextPlain { get; set; } = "";
    public string Reading { get; set; } = "";
    public List<StudyReadingDto> Readings { get; set; } = new();
    public List<StudyDefinitionDto> Definitions { get; set; } = new();
    public string[] PartsOfSpeech { get; set; } = Array.Empty<string>();
    public int[]? PitchAccents { get; set; }
    public int FrequencyRank { get; set; }
    public StudyExampleSentenceDto? ExampleSentence { get; set; }
    public IntervalPreviewDto? IntervalPreview { get; set; }
    public List<StudyDeckOccurrenceDto>? DeckOccurrences { get; set; }
    public string? SourceDeckName { get; set; }

    /// <summary>A new word locked by the component gate until this word is learned; null for a word that comes from a deck.</summary>
    public string? NeededFor { get; set; }

    public SmartDeckReasonDto? SmartReason { get; set; }
    public List<string>? ConfusableReadings { get; set; }

    /// <summary>The user's own short note for the word, shown before the flip by default.</summary>
    public string? CardNote { get; set; }
}

public class StudyDeckOccurrenceDto
{
    public int DeckId { get; set; }
    public string OriginalTitle { get; set; } = "";
    public string? RomajiTitle { get; set; }
    public string? EnglishTitle { get; set; }
    public int Occurrences { get; set; }
    public string? ParentOriginalTitle { get; set; }
    public string? ParentRomajiTitle { get; set; }
    public string? ParentEnglishTitle { get; set; }
}

/// <summary>Names are pinned because the review endpoint caches this through plain System.Text.Json for idempotent replays.</summary>
public class IntervalPreviewDto
{
    [JsonPropertyName("againSeconds")]
    public int AgainSeconds { get; set; }

    [JsonPropertyName("hardSeconds")]
    public int HardSeconds { get; set; }

    [JsonPropertyName("goodSeconds")]
    public int GoodSeconds { get; set; }

    [JsonPropertyName("easySeconds")]
    public int EasySeconds { get; set; }

    /// <summary>True when the grade keeps the card on a learning or relearning step; the client re-queues only these in-session.</summary>
    [JsonPropertyName("hardIsStep")]
    public bool HardIsStep { get; set; }

    [JsonPropertyName("goodIsStep")]
    public bool GoodIsStep { get; set; }

    [JsonPropertyName("easyIsStep")]
    public bool EasyIsStep { get; set; }

    public static IntervalPreviewDto From(IReadOnlyDictionary<FsrsRating, FsrsPreviewOutcome> outcomes) => new()
    {
        AgainSeconds = (int)outcomes[FsrsRating.Again].Interval.TotalSeconds,
        HardSeconds = (int)outcomes[FsrsRating.Hard].Interval.TotalSeconds,
        GoodSeconds = (int)outcomes[FsrsRating.Good].Interval.TotalSeconds,
        EasySeconds = (int)outcomes[FsrsRating.Easy].Interval.TotalSeconds,
        HardIsStep = outcomes[FsrsRating.Hard].IsStep,
        GoodIsStep = outcomes[FsrsRating.Good].IsStep,
        EasyIsStep = outcomes[FsrsRating.Easy].IsStep,
    };
}

public class StudyReadingDto
{
    public string Text { get; set; } = "";
    public string RubyText { get; set; } = "";
    public int ReadingIndex { get; set; }
    public int FormType { get; set; }
}

public class StudyDefinitionDto
{
    public int Index { get; set; }
    public string[] Meanings { get; set; } = Array.Empty<string>();
    public string[] PartsOfSpeech { get; set; } = Array.Empty<string>();
}

public class StudyExampleSentenceDto
{
    public long SentenceId { get; set; }
    public string Text { get; set; } = "";
    public int WordPosition { get; set; }
    public int WordLength { get; set; }
    public StudyExampleSourceDto? SourceDeck { get; set; }
    public StudyExampleSourceDto? SourceParent { get; set; }
    public bool IsCustom { get; set; }
    public string? CustomSource { get; set; }
    public string? CustomText { get; set; }

    /// <summary>Every other content word is known</summary>
    public bool IsIPlusOne { get; set; }

    /// <summary>Null for custom sentences and for corpus sentences parsed before token spans existed.</summary>
    public List<SentenceFuriganaDto>? Furigana { get; set; }

    /// <summary>Every word with the caller's states, for colouring; null for custom sentences.</summary>
    public List<SentenceWordDto>? Words { get; set; }
}

public class StudyExampleSourceDto
{
    public int DeckId { get; set; }
    public string OriginalTitle { get; set; } = "";
    public string? RomajiTitle { get; set; }
    public string? EnglishTitle { get; set; }
    public int MediaType { get; set; }
}

public class CardExamplesRequest
{
    public List<WordPair> Pairs { get; set; } = new();
    public class WordPair
    {
        public int WordId { get; set; }
        public byte ReadingIndex { get; set; }
    }
}

public class WordExampleSentencesRequest
{
    public int WordId { get; set; }
    public int ReadingIndex { get; set; }
    public List<int> ExcludedDeckIds { get; set; } = new();
    public ExampleSentenceSorting Sorting { get; set; } = ExampleSentenceSorting.Random;
    public float MinDifficulty { get; set; }
    public float MaxDifficulty { get; set; } = 0.5f;
    public bool Descending { get; set; }
    public int Take { get; set; } = 3;
    public bool ReadableFirst { get; set; }
}

public class CardExamplesResponse
{
    public Dictionary<string, StudyExampleSentenceDto> Examples { get; set; } = new();
}

public class StudyDeckDto
{
    public int UserStudyDeckId { get; set; }
    public StudyDeckType DeckType { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int? DeckId { get; set; }
    public string Title { get; set; } = "";
    public string? RomajiTitle { get; set; }
    public string? EnglishTitle { get; set; }
    public string? CoverName { get; set; }
    public int MediaType { get; set; }
    public int SortOrder { get; set; }
    public int DownloadType { get; set; }
    public int Order { get; set; }
    public int MinFrequency { get; set; }
    public int MaxFrequency { get; set; }
    public float? TargetPercentage { get; set; }
    public bool StartFromKnown { get; set; }
    public int? MinOccurrences { get; set; }
    public int? MaxOccurrences { get; set; }
    public bool ExcludeKana { get; set; }
    public int? MinGlobalFrequency { get; set; }
    public int? MaxGlobalFrequency { get; set; }
    public string? PosFilter { get; set; }
    public int? FrequencyMediaType { get; set; }
    public long? FrequencyListId { get; set; }
    public string? FrequencySourceName { get; set; }
    public int TotalWords { get; set; }
    public int UnseenCount { get; set; }
    public int LearningCount { get; set; }
    public int ReviewCount { get; set; }
    public int YoungCount { get; set; }
    public int MatureCount { get; set; }
    public int MasteredCount { get; set; }
    public int BlacklistedCount { get; set; }
    public int SuspendedCount { get; set; }
    public int DueReviewCount { get; set; }
    public bool IsActive { get; set; }
    public string? Warning { get; set; }
    public bool Building { get; set; }
    public DateTime? LastRebuiltAt { get; set; }
    public int? ParentDeckId { get; set; }
    public string? ParentTitle { get; set; }
    public string? ParentRomajiTitle { get; set; }
    public string? ParentEnglishTitle { get; set; }
    public string? ParentCoverName { get; set; }
    public MediaGroupKind? GroupKind { get; set; }
    public int? GroupId { get; set; }

    /// <summary>Franchise or series titles, a line's anchor titles; null when the group no longer exists.</summary>
    public MediaGroupTitlesDto? GroupTitles { get; set; }

    public int? GroupFranchiseId { get; set; }

    /// <summary>Null means every media type.</summary>
    public List<int>? GroupMediaTypes { get; set; }

    public List<int>? GroupExcludedDeckIds { get; set; }

    /// <summary>Up to three covers of the group's decks, front cover first.</summary>
    public List<string>? GroupCoverNames { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KanjiDeckOrder? KanjiOrder { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KanjiDeckSource? KanjiSource { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public short? KanjiRangeFrom { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public short? KanjiRangeTo { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? KanjiIncludeRare { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? KanjiIncludeComponents { get; set; }

    /// <summary>Component kanji from outside the deck's source that the user still has to learn; counted in the unseen total, not in the deck total.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? KanjiComponentCount { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? KanjiSourceDeckIds { get; set; }

    /// <summary>The media decks of <see cref="KanjiSourceDeckIds"/> that still exist.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<KanjiSourceDeckDto>? KanjiSourceDecks { get; set; }
}

public class KanjiSourceDeckDto
{
    public int DeckId { get; set; }
    public string OriginalTitle { get; set; } = "";
    public string? RomajiTitle { get; set; }
    public string? EnglishTitle { get; set; }
    public string? CoverName { get; set; }
    public int MediaType { get; set; }
}


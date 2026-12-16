using System.Text.Json.Serialization;

namespace Jiten.Api.Dtos;

public class DueSummaryDto
{
    public int ReviewsDue { get; set; }
    public int NewCardsAvailable { get; set; }
    public int ReviewsToday { get; set; }
    public int NewCardsToday { get; set; }
    public int ReviewBudgetLeft { get; set; }
    public DateTime? NextReviewAt { get; set; }
    public bool HasStudyDecks { get; set; }

    /// <summary>New cards are held back until the due reviews fit the daily limit; set on each type's own summary, never on an interleaved total.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NewCardsPaused { get; set; }

    /// <summary>New words the kanji gate locks, over every active deck; absent when none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LockedWords { get; set; }

    /// <summary>Kanji those locked words wait for, whether or not they have a card yet.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LockedBehindKanji { get; set; }

    /// <summary>New words the component gate locks, over every active deck; absent when none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ComponentLockedWords { get; set; }

    /// <summary>Component words those locked words wait for, whether or not they have a card yet.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LockedBehindWords { get; set; }

    /// <summary>Kanji without a card that the gate adds to the new kanji, before any daily limit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int GateKanji { get; set; }

    /// <summary>The decks today's new cards come from, set only while a gate is on: a deck with unlearned words can then feed none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? NewCardDeckIds { get; set; }

    /// <summary>Kanji study is turned on in the study settings; absent when false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasKanji { get; set; }

    /// <summary>The mode these counts cover; absent for words.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public StudySessionMode SessionMode { get; set; }

    /// <summary>Each type's own summary in an interleaved summary, whose totals sum them; each type keeps its own review budget.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DueSummaryDto? Words { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DueSummaryDto? Kanji { get; set; }
}

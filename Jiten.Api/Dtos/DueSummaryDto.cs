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

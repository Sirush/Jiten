using System.Text.Json.Serialization;

namespace Jiten.Core.Data.FSRS;

public class FsrsExportDto
{
    public required DateTime ExportDate { get; set; }
    public required string UserId { get; set; }
    public required int TotalCards { get; set; }
    public required int TotalReviews { get; set; }
    public List<FsrsCardExportDto> Cards { get; set; } = [];

    /// <summary>Bulk writes the cards' <see cref="FsrsCardExportDto.SourceBatchId"/> refer to. Absent in backups taken before provenance was recorded.</summary>
    public List<CardBatchExportDto>? Batches { get; set; }

    /// <summary>Removed cards and their kept history. Absent in backups taken before the archive existed.</summary>
    public List<FsrsCardArchiveExportDto>? Archive { get; set; }

    /// <summary>Kanji cards with their logs. Written only when the user has kanji cards, so word-only backups keep their shape.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FsrsKanjiCardExportDto>? KanjiCards { get; set; }

    /// <summary>Removed kanji cards and their kept history. Written only when there are any.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FsrsKanjiCardArchiveExportDto>? KanjiArchive { get; set; }

    /// <summary>
    /// Per-day activity counters behind the heatmap and streaks. Derived data, but carried so a restore
    /// reproduces the same heatmap rather than one recomputed under a different study timezone.
    /// </summary>
    public List<UserReviewDailyExportDto>? ReviewActivity { get; set; }

    /// <summary>
    /// Custom example sentences the user wrote or saved, for every word they attached one to, whether or not that
    /// word is still in the collection. Absent in backups taken before they were carried.
    /// </summary>
    public List<UserExampleSentenceExportDto>? CustomSentences { get; set; }

    /// <summary>Per-word notes the user wrote, carried for every word regardless of card state.</summary>
    public List<UserCustomMeaningExportDto>? CustomMeanings { get; set; }

    /// <summary>Per-kanji keywords and notes, carried for every kanji regardless of card state. Written only when there are any.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<UserKanjiNoteExportDto>? KanjiNotes { get; set; }
}

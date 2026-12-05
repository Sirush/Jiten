using Jiten.Core.Data.FSRS;

namespace Jiten.Api.Dtos;

public class ArchivedKanjiCardDto
{
    public string Character { get; set; } = "";
    public List<string> Meanings { get; set; } = [];

    public DateTime ArchivedAt { get; set; }
    public CardArchiveReason Reason { get; set; }

    public FsrsState State { get; set; }
    public int ReviewCount { get; set; }
    public DateTime? FirstReview { get; set; }
    public DateTime? LastReview { get; set; }
    public int Lapses { get; set; }

    /// <summary>The stored history holds fewer reviews than <see cref="ReviewCount"/>.</summary>
    public bool HistoryTruncated { get; set; }
}

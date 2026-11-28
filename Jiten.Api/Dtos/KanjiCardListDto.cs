using Jiten.Core.Data.FSRS;

namespace Jiten.Api.Dtos;

public class KanjiCardListItemDto
{
    public long CardId { get; set; }
    public string Character { get; set; } = "";
    public FsrsState State { get; set; }
    public DateTime Due { get; set; }
    public DateTime? LastReview { get; set; }

    /// <summary>Days until recall falls to 90%; null on a card that has never been scheduled.</summary>
    public double? Stability { get; set; }
    public double? Difficulty { get; set; }
    public int Lapses { get; set; }
    public DateTime CreatedAt { get; set; }

    public IReadOnlyList<string> Meanings { get; set; } = [];
    public short? Grade { get; set; }
    /// <summary>Modern JLPT level, 5 = N5; the kanji dictionary endpoints still return KANJIDIC2's four-level value.</summary>
    public short? JlptLevel { get; set; }
}

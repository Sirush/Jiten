using System.ComponentModel.DataAnnotations;
using Jiten.Core.Data.FSRS;

namespace Jiten.Api.Dtos.Requests;

public class KanjiCardRequest
{
    [MaxLength(2)]
    public string Character { get; set; } = "";
}

public class KanjiReviewRequest
{
    [MaxLength(2)]
    public string Character { get; set; } = "";
    public FsrsRating Rating { get; set; }
    [Range(0, 60_000)]
    public int? ReviewDuration { get; set; }
    public string? SessionId { get; set; }
    [MaxLength(64)]
    public string? ClientRequestId { get; set; }
}

public class SetKanjiStateRequest
{
    [MaxLength(2)]
    public string Character { get; set; } = "";
    public required string State { get; set; }

    /// <summary>Due date to put back when undoing a bury. Ignored unless it precedes the card's current due date.</summary>
    public DateTime? RestoreDue { get; set; }
}

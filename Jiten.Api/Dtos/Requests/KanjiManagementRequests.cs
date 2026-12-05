using System.ComponentModel.DataAnnotations;
using Jiten.Api.Enums;

namespace Jiten.Api.Dtos.Requests;

public class KanjiCardListRequest : CardFilter, ILapseRangeFilter
{
    public int? MinLapses { get; set; }
    public int? MaxLapses { get; set; }

    /// <summary>due, lastReview, stability, difficulty, lapses, created, state or character.</summary>
    public string SortBy { get; set; } = "due";
    public SortOrder SortOrder { get; set; } = SortOrder.Ascending;

    /// <summary>Kanji in the text match those characters; otherwise matches a meaning, or an on or kun reading, containing the text.</summary>
    [MaxLength(100)]
    public string? Search { get; set; }

    [Range(0, int.MaxValue)]
    public int Offset { get; set; }
    public int Limit { get; set; } = 50;
}

public class KanjiMassActionRequest : MassActionRequest, ILapseRangeFilter
{
    public int? MinLapses { get; set; }
    public int? MaxLapses { get; set; }
}

public class BulkSetKanjiStateRequest
{
    public required List<string> Characters { get; set; }
    public required string State { get; set; }
}

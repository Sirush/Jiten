using System.ComponentModel.DataAnnotations;
using Jiten.Core.Data.FSRS;

namespace Jiten.Api.Dtos.Requests;

public class RestoreArchivedKanjiRequest
{
    [MaxLength(2000)]
    public List<string> Characters { get; set; } = [];

    /// <summary>Restores every archived kanji instead of <see cref="Characters"/>, optionally narrowed by <see cref="Reason"/>.</summary>
    public bool All { get; set; }
    public CardArchiveReason? Reason { get; set; }
}

public class ForgetArchivedKanjiRequest
{
    /// <summary>Empty means every archived kanji, optionally narrowed by <see cref="Reason"/>.</summary>
    [MaxLength(2000)]
    public List<string> Characters { get; set; } = [];
    public CardArchiveReason? Reason { get; set; }
}

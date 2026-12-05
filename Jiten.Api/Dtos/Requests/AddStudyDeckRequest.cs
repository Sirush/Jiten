using System.ComponentModel.DataAnnotations;
using Jiten.Core.Data;
using Jiten.Core.Data.User;

namespace Jiten.Api.Dtos.Requests;

public class AddStudyDeckRequest
{
    public StudyDeckType DeckType { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }

    public int? DeckId { get; set; }
    [Range(1, 6)]
    public int DownloadType { get; set; } = 1;
    [Range(1, 6)]
    public int Order { get; set; } = 2;
    [Range(0, int.MaxValue)]
    public int MinFrequency { get; set; }
    [Range(0, int.MaxValue)]
    public int MaxFrequency { get; set; }
    [Range(0f, 100f)]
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

    public MediaGroupKind? GroupKind { get; set; }

    /// <summary>Franchise id, series id, or the line's anchor deck id.</summary>
    public int? GroupId { get; set; }

    /// <summary>Media types a media group deck keeps; null or empty keeps every type.</summary>
    public List<int>? GroupMediaTypes { get; set; }

    public List<int>? GroupExcludedDeckIds { get; set; }

    public KanjiDeckOrder? KanjiOrder { get; set; }
    public KanjiDeckSource? KanjiSource { get; set; }
    public short? KanjiRangeFrom { get; set; }
    public short? KanjiRangeTo { get; set; }
    public bool? KanjiIncludeRare { get; set; }
    public bool? KanjiIncludeComponents { get; set; }
    public List<int>? KanjiSourceDeckIds { get; set; }

    /// <summary>Initial kanji of a list deck, added with the same rules as the batch-add endpoint, in the same save as the deck.</summary>
    public List<string>? KanjiCharacters { get; set; }

    public string? KanjiText { get; set; }
}

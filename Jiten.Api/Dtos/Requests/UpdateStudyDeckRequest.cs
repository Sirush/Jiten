using System.ComponentModel.DataAnnotations;
using Jiten.Core.Data.User;

namespace Jiten.Api.Dtos.Requests;

public class UpdateStudyDeckRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    /// <summary>Word decks only; null keeps the stored value.</summary>
    [Range(1, 6)]
    public int? DownloadType { get; set; }

    /// <summary>Word decks only; null keeps the stored value.</summary>
    [Range(1, 6)]
    public int? Order { get; set; }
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

    /// <summary>Media types a media group deck keeps; null or empty keeps every type.</summary>
    public List<int>? GroupMediaTypes { get; set; }
    public List<int>? GroupExcludedDeckIds { get; set; }

    /// <summary>Kanji deck settings; null keeps the stored value.</summary>
    public KanjiDeckOrder? KanjiOrder { get; set; }
    public KanjiDeckSource? KanjiSource { get; set; }
    public short? KanjiRangeFrom { get; set; }
    public short? KanjiRangeTo { get; set; }
    public bool? KanjiIncludeRare { get; set; }
    public bool? KanjiIncludeComponents { get; set; }

    /// <summary>Replaces the media decks of a kanji deck; null keeps them.</summary>
    public List<int>? KanjiSourceDeckIds { get; set; }
}

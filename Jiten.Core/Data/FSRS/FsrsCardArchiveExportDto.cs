using System.Text.Json.Serialization;

namespace Jiten.Core.Data.FSRS;

public class FsrsCardArchiveExportDto : FsrsArchiveScheduleExportDto
{
    [JsonPropertyName("w")]
    public required int WordId { get; set; }

    [JsonPropertyName("r")]
    public required byte ReadingIndex { get; set; }

    [JsonPropertyName("ci")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte? CoveringReadingIndex { get; set; }

    /// <summary>Surface of the archived form, written only when the backup was asked to carry word text. Ignored on import.</summary>
    [JsonPropertyName("t")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; set; }

    /// <summary>Kana reading of <see cref="Text"/>, absent when no reading could be resolved. Ignored on import.</summary>
    [JsonPropertyName("k")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reading { get; set; }

    /// <summary>Surface of <see cref="CoveringReadingIndex"/>. Ignored on import.</summary>
    [JsonPropertyName("ct")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CoveringText { get; set; }
}

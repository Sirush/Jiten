using System.Text.Json.Serialization;

namespace Jiten.Core.Data.FSRS;

public class FsrsCardExportDto : FsrsCardScheduleExportDto
{
    [JsonPropertyName("w")]
    public required int WordId { get; set; }

    [JsonPropertyName("r")]
    public required byte ReadingIndex { get; set; }

    /// <summary>Surface of the exported form, written only when the backup was asked to carry word text. Ignored on import.</summary>
    [JsonPropertyName("t")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; set; }

    /// <summary>Kana reading of <see cref="Text"/>, absent when no reading could be resolved. Ignored on import.</summary>
    [JsonPropertyName("k")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reading { get; set; }
}

using System.Text.Json.Serialization;

namespace Jiten.Core.Data.FSRS;

public class FsrsKanjiCardExportDto : FsrsCardScheduleExportDto
{
    [JsonPropertyName("c")]
    public required string Character { get; set; }
}

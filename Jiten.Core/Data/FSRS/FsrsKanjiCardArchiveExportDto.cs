using System.Text.Json.Serialization;

namespace Jiten.Core.Data.FSRS;

public class FsrsKanjiCardArchiveExportDto : FsrsArchiveScheduleExportDto
{
    [JsonPropertyName("c")]
    public required string Character { get; set; }
}

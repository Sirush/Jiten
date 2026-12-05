using System.Text.Json.Serialization;

namespace Jiten.Core.Data.FSRS;

public abstract class FsrsCardScheduleExportDto
{
    [JsonPropertyName("s")]
    [JsonRequired]
    public FsrsState State { get; set; }

    [JsonPropertyName("sp")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Step { get; set; }

    [JsonPropertyName("st")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Stability { get; set; }

    [JsonPropertyName("d")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Difficulty { get; set; }

    /// <summary>FSRS-7 fast-trace stability; absent under FSRS-6 and in older backups, where import replays it from the logs.</summary>
    [JsonPropertyName("sf")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? StabilityFast { get; set; }

    [JsonPropertyName("du")]
    [JsonRequired]
    public long Due { get; set; }

    [JsonPropertyName("lr")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? LastReview { get; set; }

    [JsonPropertyName("ca")]
    public long CreatedAt { get; set; }

    /// <summary>Absent in backups taken before provenance was recorded; import files those under one fresh restore batch.</summary>
    [JsonPropertyName("src")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CardSource? Source { get; set; }

    [JsonPropertyName("b")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SourceBatchId { get; set; }

    [JsonPropertyName("l")]
    public List<FsrsReviewLogExportDto> ReviewLogs { get; set; } = [];
}

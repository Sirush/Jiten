using System.Text.Json.Serialization;

namespace Jiten.Core.Data.FSRS;

public class UserKanjiNoteExportDto
{
    [JsonPropertyName("c")]
    public required string Character { get; set; }

    [JsonPropertyName("k")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Keyword { get; set; }

    [JsonPropertyName("m")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; set; }

    /// <summary>The short note shown on the study card.</summary>
    [JsonPropertyName("n")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardNote { get; set; }

    [JsonPropertyName("ca")]
    public long CreatedAt { get; set; }

    [JsonPropertyName("ua")]
    public long UpdatedAt { get; set; }
}

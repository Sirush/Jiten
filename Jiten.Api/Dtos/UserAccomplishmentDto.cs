using Jiten.Core.Data;

namespace Jiten.Api.Dtos;

public class UserAccomplishmentDto
{
    public MediaType? MediaType { get; set; }
    public int CompletedDeckCount { get; set; }
    public int CompletedUnitCount { get; set; }
    public long TotalCharacterCount { get; set; }
    public long UnfinishedCharacterCount { get; set; }
    public long TotalWordCount { get; set; }
    public int UniqueWordCount { get; set; }
    public int UniqueWordUsedOnceCount { get; set; }
    public int UniqueKanjiCount { get; set; }
    public DateTimeOffset LastComputedAt { get; set; }
}

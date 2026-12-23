using Jiten.Core.Data;

namespace Jiten.Api.Dtos.Requests;

public class BatchFrequencyRanksRequest
{
    /// <summary>[wordId, readingIndex] pairs.</summary>
    public required List<int[]> Words { get; set; }

    /// <summary>Media type whose ranking to use; omitted means the site-wide ranking.</summary>
    public MediaType? MediaType { get; set; }

    /// <summary>One of the caller's own saved frequency lists, instead of a media type.</summary>
    public long? FrequencyListId { get; set; }
}

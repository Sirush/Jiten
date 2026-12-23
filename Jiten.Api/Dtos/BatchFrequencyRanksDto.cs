namespace Jiten.Api.Dtos;

public class BatchFrequencyRanksDto
{
    /// <summary>One rank per requested word, in request order; 0 means the form has no rank in the chosen ranking.</summary>
    public required List<int> Ranks { get; set; }
}

namespace Jiten.Api.Dtos;

public class UserCustomMeaningDto
{
    public int WordId { get; set; }
    public string? Text { get; set; }
    public string? CardNote { get; set; }
}

public class UpsertUserCustomMeaningRequest
{
    /// <summary>Null leaves the stored text unchanged.</summary>
    public string? Text { get; set; }

    /// <summary>Null leaves the stored note unchanged; empty removes it.</summary>
    public string? CardNote { get; set; }
}

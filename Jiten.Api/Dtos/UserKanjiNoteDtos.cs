namespace Jiten.Api.Dtos;

public class UserKanjiNoteDto
{
    public string Character { get; set; } = "";
    public string? Keyword { get; set; }
    public string? Text { get; set; }
    public string? CardNote { get; set; }
}

public class UpsertUserKanjiNoteRequest
{
    public string? Keyword { get; set; }
    public string? Text { get; set; }

    public string? CardNote { get; set; }
}

using System.Text.Json.Serialization;

namespace Jiten.Api.Dtos;

public class UserCustomMeaningDto
{
    public int WordId { get; set; }
    public string? Text { get; set; }
    public string? CardNote { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter<WordNoteField>))]
public enum WordNoteField
{
    Meaning,
    CardNote
}

public class MovableWordNoteDto
{
    public int WordId { get; set; }

    /// <summary>The word's first form with its furigana; null when the word left the dictionary.</summary>
    public string? Reading { get; set; }

    public required string Text { get; set; }
}

public class MovableWordNotesResponse
{
    public required List<MovableWordNoteDto> Notes { get; set; }

    /// <summary>Words with both notes filled in, which a move leaves alone.</summary>
    public int BothFilled { get; set; }
}

public class MoveWordNotesRequest
{
    public WordNoteField To { get; set; }
    public List<int> WordIds { get; set; } = [];
}

public class UpsertUserCustomMeaningRequest
{
    /// <summary>Null leaves the stored text unchanged.</summary>
    public string? Text { get; set; }

    /// <summary>Null leaves the stored note unchanged; empty removes it.</summary>
    public string? CardNote { get; set; }
}

namespace Jiten.Core.Data.User;

public class UserKanjiNote
{
    public const int KeywordMaxLength = 40;
    public const int TextMaxLength = 500;

    public int UserKanjiNoteId { get; set; }
    public string UserId { get; set; } = default!;
    public required string KanjiCharacter { get; set; }

    /// <summary>Stands in for the dictionary meaning wherever the kanji is named. At least one of this and <see cref="Text"/> is set.</summary>
    public string? Keyword { get; set; }

    public string? Text { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

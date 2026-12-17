namespace Jiten.Core.Data.User;

public class UserKanjiNote
{
    public const int KeywordMaxLength = 40;
    public const int TextMaxLength = 500;
    public const int CardNoteMaxLength = UserCustomMeaning.CardNoteMaxLength;

    public int UserKanjiNoteId { get; set; }
    public string UserId { get; set; } = default!;
    public required string KanjiCharacter { get; set; }

    /// <summary>Stands in for the dictionary meaning wherever the kanji is named. At least one of this, <see cref="Text"/> and <see cref="CardNote"/> is set.</summary>
    public string? Keyword { get; set; }

    public string? Text { get; set; }

    /// <summary>Short note shown on the front of the study card.</summary>
    public string? CardNote { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

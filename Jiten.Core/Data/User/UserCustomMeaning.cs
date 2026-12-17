namespace Jiten.Core.Data.User;

public class UserCustomMeaning
{
    public const int TextMaxLength = 500;
    public const int CardNoteMaxLength = 200;

    public int UserCustomMeaningId { get; set; }
    public string UserId { get; set; } = default!;
    public int WordId { get; set; }

    /// <summary>At least one of this and <see cref="CardNote"/> is set.</summary>
    public string? Text { get; set; }

    /// <summary>Short note with its own block in the card layout, shown before the flip by default.</summary>
    public string? CardNote { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

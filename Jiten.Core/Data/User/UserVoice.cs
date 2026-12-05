namespace Jiten.Core.Data.User;

/// <summary>A deleted voice keeps its row for a fixed period, to name the account behind its watermark number.</summary>
public class UserVoice
{
    public const int NameMaxLength = 40;
    public const int MaxPerUser = 10;

    /// <summary>How many voices one account may keep in any 30 days.</summary>
    public const int MaxKeptPerMonth = 20;

    public int UserVoiceId { get; set; }

    /// <summary>Null while the voice is a draft: a voice is kept exactly when it has a number.</summary>
    public int? Number { get; set; }

    public DateTime? KeptAt { get; set; }

    public string UserId { get; set; } = default!;
    public string Name { get; set; } = "";
    public int ClipCount { get; set; }
    public double DurationSeconds { get; set; }

    /// <summary>When the owner confirmed the voice is theirs or theirs to use.</summary>
    public DateTime ConsentedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeletedAt { get; set; }
}

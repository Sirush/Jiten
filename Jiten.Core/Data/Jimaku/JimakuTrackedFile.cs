using System.ComponentModel.DataAnnotations;

namespace Jiten.Core.Data.Jimaku;

/// <summary>
/// Per-file ledger under a source. A file is decided once, so a held or ignored file is never downloaded again.
/// </summary>
public class JimakuTrackedFile
{
    public const int MaxFileNameLength = 500;
    public const int MaxEpisodeTitleLength = 200;

    public int SourceDeckId { get; set; }

    [MaxLength(MaxFileNameLength)]
    public string FileName { get; set; } = string.Empty;

    [MaxLength(2000)]
    public string Url { get; set; } = string.Empty;

    public long Size { get; set; }

    public DateTimeOffset? SourceModifiedAt { get; set; }

    /// <summary>Number read from the file name or entered by an admin; orders the subdecks, never shown as the episode title</summary>
    public double? EpisodeNumber { get; set; }

    /// <summary>The number was entered by an admin, so checks no longer read it from the file name</summary>
    public bool EpisodeNumberManual { get; set; }

    /// <summary>Subdeck title entered by an admin; null titles the episode by its position</summary>
    [MaxLength(MaxEpisodeTitleLength)]
    public string? EpisodeTitle { get; set; }

    public JimakuFileStatus Status { get; set; }

    /// <summary>Machine-prefixed detail (duplicate: ..., gap: ..., over: ..., unnumbered: ..., archive: ..., error: ...)</summary>
    [MaxLength(500)]
    public string? HoldReason { get; set; }

    /// <summary>Null for an episode that was already in the deck when tracking started and could not be matched by name</summary>
    public int? ChildDeckId { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    public JimakuSource Source { get; set; } = null!;
}

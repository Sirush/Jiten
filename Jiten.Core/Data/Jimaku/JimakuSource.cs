using System.ComponentModel.DataAnnotations;

namespace Jiten.Core.Data.Jimaku;

/// <summary>
/// An anime or drama deck that follows one Jimaku entry and ingests each matching subtitle file as an episode subdeck.
/// </summary>
public class JimakuSource
{
    public int DeckId { get; set; }

    public Deck Deck { get; set; } = null!;

    public int JimakuEntryId { get; set; }

    public const int MaxFilePatternLength = 2000;

    /// <summary>Case-insensitive whole-name match where each run of * stands for any text; one pattern per line</summary>
    [MaxLength(MaxFilePatternLength)]
    public string FilePattern { get; set; } = string.Empty;

    public int? AnilistId { get; set; }

    /// <summary>Jimaku encoding, e.g. tv:1234</summary>
    [MaxLength(32)]
    public string? TmdbId { get; set; }

    /// <summary>TMDB seasons the deck covers; empty takes the whole show</summary>
    public List<int> TmdbSeasons { get; set; } = [];

    /// <summary>Total episodes reported by AniList or TMDB at the last check</summary>
    public int? ExpectedEpisodes { get; set; }

    /// <summary>Admin correction that wins over <see cref="ExpectedEpisodes"/></summary>
    public int? ExpectedEpisodesOverride { get; set; }

    public int? AiredEpisodes { get; set; }

    public bool FinishedAiring { get; set; }

    public DateTimeOffset? LastCheckedAt { get; set; }

    /// <summary>Last check that ingested at least one episode</summary>
    public DateTimeOffset? LastSyncedAt { get; set; }

    public DateTimeOffset NextCheckAt { get; set; }

    public bool SyncEnabled { get; set; } = true;

    /// <summary>Set when tracking stopped by itself because every expected episode was ingested</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    public int ConsecutiveFailures { get; set; }

    [MaxLength(1000)]
    public string? LastError { get; set; }

    public List<JimakuTrackedFile> Files { get; set; } = [];

    public int? EffectiveExpectedEpisodes => ExpectedEpisodesOverride ?? ExpectedEpisodes;
}

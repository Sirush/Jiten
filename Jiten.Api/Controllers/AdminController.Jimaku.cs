using Hangfire;
using Jiten.Api.Jobs;
using Jiten.Api.Services;
using Jiten.Core.Data;
using Jiten.Core.Data.Jimaku;
using Jiten.Core.Data.Providers.Jimaku;
using Jiten.Core.Jimaku;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Controllers;

public partial class AdminController
{
    private static readonly TimeSpan JimakuPreviewCacheDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan JimakuCatalogueCacheDuration = TimeSpan.FromHours(1);
    private const int JimakuRecentDays = 10;
    private const int MaxJimakuCatalogueRows = 1000;

    [HttpGet("jimaku-trackers/search")]
    public async Task<IActionResult> SearchJimakuEntries([FromQuery] string query, [FromQuery] JimakuKind kind,
                                                         [FromServices] JimakuClient client)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2)
            return BadRequest(new { Message = "Enter at least two characters." });

        try
        {
            var entries = new List<JimakuEntry>();
            foreach (var anime in JimakuSections(kind))
                entries.AddRange(await client.SearchAsync(query.Trim(), anime));

            return Ok(entries.Where(e => JimakuTriageService.IsOfKind(e, kind))
                             .Take(30)
                             .Select(e => new { e.Id, e.Name, e.JapaneseName, e.EnglishName, e.LastModified }));
        }
        catch (HttpRequestException ex)
        {
            return JimakuUnreachable(ex);
        }
    }

    /// <summary>Untracked entries with a recent upload, sorted into views by airing state and by presence on Jiten.</summary>
    [HttpGet("jimaku-trackers/recent")]
    public async Task<IActionResult> GetRecentJimakuEntries([FromQuery] JimakuKind kind, [FromServices] JimakuClient client,
                                                            [FromServices] JimakuTriageService triage,
                                                            [FromServices] IMemoryCache cache)
    {
        List<JimakuEntry> untracked;
        try
        {
            untracked = await LoadUntrackedJimakuEntriesAsync(kind, "jimaku-recent", JimakuPreviewCacheDuration, cache,
                                                              anime => client.RecentAsync(anime, DateTimeOffset.UtcNow.AddDays(-JimakuRecentDays)));
        }
        catch (HttpRequestException ex)
        {
            return JimakuUnreachable(ex);
        }

        var result = await triage.TriageAsync(untracked);
        return Ok(new { result.Pending, Entries = result.Entries.Select(ToJimakuRow) });
    }

    /// <summary>
    /// Every untracked entry on Jimaku, whatever its age, one listing at a time. With ids only those entries come
    /// back, so a page can fill in rows it already shows; limit 0 returns the counts alone.
    /// </summary>
    [HttpGet("jimaku-trackers/catalogue")]
    public async Task<IActionResult> GetJimakuCatalogue([FromQuery] JimakuKind kind, [FromQuery] string? view, [FromQuery] string? query,
                                                        [FromQuery] int? yearFrom, [FromQuery] int? yearTo, [FromQuery] int limit,
                                                        [FromQuery] int[]? ids,
                                                        [FromServices] JimakuClient client,
                                                        [FromServices] JimakuTriageService triage,
                                                        [FromServices] IMemoryCache cache)
    {
        List<JimakuEntry> untracked;
        try
        {
            untracked = await LoadUntrackedJimakuEntriesAsync(kind, "jimaku-catalogue", JimakuCatalogueCacheDuration, cache,
                                                              anime => client.RecentAsync(anime, DateTimeOffset.UnixEpoch));
        }
        catch (HttpRequestException ex)
        {
            return JimakuUnreachable(ex);
        }

        var filter = new JimakuCatalogueFilter(view, query, yearFrom, yearTo, Math.Clamp(limit, 0, MaxJimakuCatalogueRows),
                                               ids is { Length: > 0 } ? ids.ToHashSet() : null);
        var result = await triage.CatalogueAsync(untracked, filter);
        return Ok(new { result.Pending, result.Counts, Entries = result.Entries.Select(ToJimakuRow) });
    }

    private async Task<List<JimakuEntry>> LoadUntrackedJimakuEntriesAsync(JimakuKind kind, string cacheKey, TimeSpan lifetime, IMemoryCache cache,
                                                                          Func<bool, Task<List<JimakuEntry>>> load)
    {
        var entries = new List<JimakuEntry>();
        foreach (var anime in JimakuSections(kind))
        {
            entries.AddRange((await cache.GetOrCreateAsync($"{cacheKey}:{anime}", async cacheEntry =>
            {
                cacheEntry.AbsoluteExpirationRelativeToNow = lifetime;
                return await load(anime);
            }))!);
        }

        var tracked = (await dbContext.JimakuSources.Select(s => s.JimakuEntryId).ToListAsync()).ToHashSet();
        return entries.Where(e => JimakuTriageService.IsOfKind(e, kind) && !tracked.Contains(e.Id)).DistinctBy(e => e.Id).ToList();
    }

    /// <summary>Values of Jimaku's anime filter that hold entries of the kind.</summary>
    private static bool[] JimakuSections(JimakuKind kind) => kind switch
    {
        JimakuKind.Anime => [true],
        JimakuKind.Drama => [false],
        _ => [true, false]
    };

    private static object ToJimakuRow(JimakuTriageEntry e) => new
    {
        e.Id,
        e.Name,
        e.JapaneseName,
        e.EnglishName,
        e.LastModified,
        e.Hidden,
        View = e.View.ToString(),
        e.Airing,
        e.AiringKnown,
        e.Year,
        e.Deck,
        e.DeckIncomplete,
        e.Request
    };

    private ObjectResult JimakuUnreachable(HttpRequestException ex) =>
        StatusCode(StatusCodes.Status502BadGateway, new { Message = "Jimaku could not be reached.", Details = ex.Message });

    [HttpPut("jimaku-trackers/hidden/{jimakuId:int}")]
    public async Task<IActionResult> HideJimakuEntry(int jimakuId)
    {
        if (!await dbContext.JimakuHiddenEntries.AnyAsync(h => h.JimakuEntryId == jimakuId))
        {
            dbContext.JimakuHiddenEntries.Add(new JimakuHiddenEntry { JimakuEntryId = jimakuId, HiddenAt = DateTimeOffset.UtcNow });
            await dbContext.SaveChangesAsync();
        }

        return NoContent();
    }

    [HttpDelete("jimaku-trackers/hidden/{jimakuId:int}")]
    public async Task<IActionResult> UnhideJimakuEntry(int jimakuId)
    {
        await dbContext.JimakuHiddenEntries.Where(h => h.JimakuEntryId == jimakuId).ExecuteDeleteAsync();
        return NoContent();
    }

    /// <summary>
    /// What a pattern would do to an entry today, without writing anything. The entry is cached so typing a
    /// pattern costs Jimaku one listing, not one per keystroke. With autoTarget the deck found for the entry becomes
    /// the target when none is given.
    /// </summary>
    [HttpGet("jimaku-trackers/preview")]
    public async Task<IActionResult> PreviewJimakuTracker([FromQuery] int jimakuId, [FromQuery] string? pattern, [FromQuery] int? deckId,
                                                          [FromQuery] int[]? tmdbSeasons, [FromQuery] int? expectedEpisodes,
                                                          [FromQuery] bool autoTarget,
                                                          [FromServices] JimakuClient client,
                                                          [FromServices] JimakuTriageService triage,
                                                          [FromServices] JimakuAiringCache airingCache,
                                                          [FromServices] EpisodeAiringLookup airingLookup,
                                                          [FromServices] IMemoryCache cache)
    {
        JimakuEntrySnapshot? snapshot;
        try
        {
            snapshot = await LoadJimakuEntryAsync(jimakuId, client, cache);
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { Message = "Jimaku could not be reached.", Details = ex.Message });
        }

        if (snapshot == null)
            return NotFound(new { Message = $"Jimaku has no entry {jimakuId}." });

        var entry = snapshot.Entry;
        var mediaType = JimakuTriageService.MediaTypeOf(entry);

        var seasons = (tmdbSeasons ?? []).Distinct().Order().ToList();
        var show = await airingCache.GetOneAsync(entry);
        var airing = entry.Flags.Anime && entry.AnilistId != null
            ? show?.Episodes
            : await cache.GetOrCreateAsync($"jimaku-airing:{jimakuId}:{string.Join(',', seasons)}", async cacheEntry =>
            {
                cacheEntry.AbsoluteExpirationRelativeToNow = JimakuPreviewCacheDuration;
                return entry.TmdbId != null ? await airingLookup.TmdbAsync(entry.TmdbId, seasons) : null;
            });

        var trackedDeckId = await dbContext.JimakuSources.Where(s => s.JimakuEntryId == jimakuId)
                                           .Select(s => (int?)s.DeckId)
                                           .FirstOrDefaultAsync();

        var existingDeck = (await triage.FindDecksAsync([entry])).GetValueOrDefault(entry.Id);
        if (existingDeck is { SeasonUncertain: true } && show is { SeasonNumber: null })
            existingDeck = existingDeck with { SeasonUncertain = false };

        if (autoTarget && deckId == null && existingDeck is { SeasonUncertain: false })
            deckId = existingDeck.DeckId;

        var targetDeck = deckId is { } id
            ? await dbContext.Decks.AsNoTracking()
                             .Where(d => d.DeckId == id)
                             .Select(d => new
                             {
                                 d.DeckId,
                                 d.OriginalTitle,
                                 d.MediaType,
                                 d.ParentDeckId,
                                 d.CharacterCount,
                                 IsTracked = dbContext.JimakuSources.Any(s => s.DeckId == d.DeckId),
                                 Children = d.Children.Select(c => c.OriginalFileName).ToList()
                             })
                             .FirstOrDefaultAsync()
            : null;
        if (deckId != null && targetDeck == null)
            return NotFound(new { Message = $"There is no deck {deckId}." });

        var inDeck = targetDeck?.Children.OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];
        var expected = expectedEpisodes ?? airing?.Total;

        var groups = JimakuPatternSuggester.Suggest(snapshot.Files, inDeck, seasons.Count > 0 ? null : expected);

        var patternValid = JimakuFilePattern.IsValid(pattern);
        var alreadyIngested = patternValid && targetDeck != null
            ? JimakuSyncPlanner.MatchExisting(pattern!, snapshot.Files, inDeck, targetDeck.Children.Count)
            : [];
        var ingestedNames = alreadyIngested.Select(x => x.File.Name).ToHashSet(StringComparer.Ordinal);
        var ledger = alreadyIngested.Select(x => new JimakuLedgerEntry(x.File.Name, JimakuFileStatus.Imported, x.Episode)).ToList();
        var planned = patternValid ? JimakuSyncPlanner.Plan(pattern!, snapshot.Files, ledger, expected) : [];
        var decisions = planned.ToDictionary(d => d.File.Name, StringComparer.Ordinal);
        var regex = patternValid ? JimakuFilePattern.Compile(pattern!) : null;

        var position = targetDeck?.Children.Count ?? 0;
        var positionByName = planned.Where(d => d.Status == JimakuFileStatus.Queued)
                                    .ToDictionary(d => d.File.Name, _ => ++position, StringComparer.Ordinal);

        var files = snapshot.Files
                            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                            .Select(f =>
                            {
                                var decision = decisions.GetValueOrDefault(f.Name);
                                return new
                                {
                                    f.Name,
                                    f.Size,
                                    f.ModifiedAt,
                                    Matched = regex?.IsMatch(f.Name) == true,
                                    InDeck = ingestedNames.Contains(f.Name) || inDeck.Contains(f.Name),
                                    Episode = decision?.Episode,
                                    Position = positionByName.TryGetValue(f.Name, out var p) ? p : (int?)null,
                                    Status = decision?.Status.ToString(),
                                    decision?.HoldReason
                                };
                            })
                            .ToList();

        return Ok(new
        {
            Entry = new
            {
                entry.Id,
                entry.Name,
                entry.JapaneseName,
                entry.EnglishName,
                MediaType = mediaType.ToString(),
                IsMovie = entry.Flags.Movie,
                entry.AnilistId,
                entry.TmdbId
            },
            Airing = airing,
            TrackedDeckId = trackedDeckId,
            ExistingDeck = existingDeck == null ? null : new { existingDeck.DeckId, existingDeck.OriginalTitle, existingDeck.SeasonUncertain },
            TargetDeck = targetDeck == null
                ? null
                : new
                {
                    targetDeck.DeckId,
                    targetDeck.OriginalTitle,
                    MediaType = targetDeck.MediaType.ToString(),
                    IsSubdeck = targetDeck.ParentDeckId != null,
                    targetDeck.IsTracked,
                    EpisodeCount = targetDeck.Children.Count,
                    HoldsTextDirectly = targetDeck.Children.Count == 0 && targetDeck.CharacterCount > 0,
                    NamedEpisodeCount = inDeck.Count
                },
            Groups = groups,
            PatternValid = patternValid,
            Files = files
        });
    }

    [HttpPost("jimaku-trackers")]
    public async Task<IActionResult> AddJimakuTracker([FromBody] AddJimakuTrackerRequest model,
                                                      [FromServices] JimakuClient client,
                                                      [FromServices] IMemoryCache cache)
    {
        var pattern = JimakuFilePattern.Normalise(model.Pattern);
        if (!JimakuFilePattern.IsValid(pattern))
            return BadRequest(new { Message = "Each pattern needs some text besides the wildcards." });
        if (pattern.Length > JimakuSource.MaxFilePatternLength)
            return BadRequest(new { Message = $"The patterns are longer than {JimakuSource.MaxFilePatternLength} characters in total." });
        if (model.TmdbSeasons.Any(s => s < 1) || model.ExpectedEpisodes is < 1)
            return BadRequest(new { Message = "The season and the episode count must be at least 1." });

        if (await dbContext.JimakuSources.AnyAsync(s => s.JimakuEntryId == model.JimakuId))
            return Conflict(new { Message = "This Jimaku entry is already tracked." });

        var tmdbSeasons = model.TmdbSeasons.Distinct().Order().ToList();
        if (model.DeckId is not { } deckId)
        {
            var createJobId = backgroundJobs.Enqueue<JimakuSyncJob>(
                job => job.Create(model.JimakuId, pattern, tmdbSeasons, model.ExpectedEpisodes));
            logger.LogInformation("Admin queued Jimaku tracker creation for entry {EntryId} (job {JobId})", model.JimakuId, createJobId);
            return Accepted(new { Message = "Deck creation queued.", JobId = createJobId });
        }

        var deck = await dbContext.Decks.Include(d => d.Children).FirstOrDefaultAsync(d => d.DeckId == deckId);
        if (deck == null)
            return NotFound(new { Message = $"There is no deck {deckId}." });
        if (deck.ParentDeckId != null || deck.MediaType is not (MediaType.Anime or MediaType.Drama))
            return BadRequest(new { Message = "Only a top-level anime or drama deck can be tracked." });
        if (deck.Children.Count == 0 && deck.CharacterCount > 0)
            return BadRequest(new { Message = "This deck holds its text directly. Move the text into a subdeck in the media editor first." });
        if (await dbContext.JimakuSources.AnyAsync(s => s.DeckId == deckId))
            return Conflict(new { Message = "This deck already tracks a Jimaku entry." });

        JimakuEntrySnapshot? snapshot;
        try
        {
            snapshot = await LoadJimakuEntryAsync(model.JimakuId, client, cache);
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { Message = "Jimaku could not be reached.", Details = ex.Message });
        }

        if (snapshot == null)
            return NotFound(new { Message = $"Jimaku has no entry {model.JimakuId}." });
        if (snapshot.Entry.Flags.Movie)
            return BadRequest(new { Message = "A film has no further episodes to track." });

        var childIdByFileName = deck.Children.Where(c => c.OriginalFileName != null)
                                    .GroupBy(c => c.OriginalFileName!, StringComparer.Ordinal)
                                    .ToDictionary(g => g.Key, g => g.First().DeckId, StringComparer.Ordinal);
        var alreadyIngested = JimakuSyncPlanner.MatchExisting(pattern, snapshot.Files,
                                                              childIdByFileName.Keys.ToHashSet(StringComparer.Ordinal),
                                                              deck.Children.Count);

        var now = DateTimeOffset.UtcNow;
        var source = new JimakuSource
        {
            DeckId = deckId,
            JimakuEntryId = snapshot.Entry.Id,
            FilePattern = pattern,
            AnilistId = snapshot.Entry.Flags.Anime ? snapshot.Entry.AnilistId : null,
            TmdbId = snapshot.Entry.TmdbId,
            TmdbSeasons = tmdbSeasons,
            ExpectedEpisodesOverride = model.ExpectedEpisodes,
            NextCheckAt = now,
            Files = alreadyIngested.Select(x => new JimakuTrackedFile
            {
                FileName = x.File.Name,
                Url = x.File.Url,
                Size = x.File.Size,
                SourceModifiedAt = x.File.ModifiedAt,
                EpisodeNumber = x.Episode,
                Status = JimakuFileStatus.Imported,
                ChildDeckId = childIdByFileName.TryGetValue(x.File.Name, out var childId) ? childId : null,
                FirstSeenAt = now
            }).ToList()
        };

        dbContext.JimakuSources.Add(source);
        await dbContext.SaveChangesAsync();

        var jobId = backgroundJobs.Enqueue<JimakuSyncJob>(job => job.SyncOne(deckId));
        logger.LogInformation("Admin attached Jimaku entry {EntryId} to deck {DeckId} (job {JobId})", source.JimakuEntryId, deckId, jobId);

        return Ok(new { source.DeckId, AlreadyIngested = alreadyIngested.Count, JobId = jobId });
    }

    [HttpGet("jimaku-trackers")]
    public async Task<IActionResult> GetJimakuTrackers()
    {
        var trackers = await dbContext.JimakuSources.AsNoTracking()
                                      .OrderByDescending(s => s.SyncEnabled)
                                      .ThenBy(s => s.Deck.OriginalTitle)
                                      .Select(s => new
                                      {
                                          s.DeckId,
                                          s.Deck.OriginalTitle,
                                          s.Deck.RomajiTitle,
                                          s.Deck.EnglishTitle,
                                          s.Deck.CoverName,
                                          MediaType = s.Deck.MediaType.ToString(),
                                          s.JimakuEntryId,
                                          s.FilePattern,
                                          s.AnilistId,
                                          s.TmdbId,
                                          s.TmdbSeasons,
                                          s.ExpectedEpisodes,
                                          s.ExpectedEpisodesOverride,
                                          s.AiredEpisodes,
                                          s.FinishedAiring,
                                          Imported = s.Files.Count(f => f.Status == JimakuFileStatus.Imported),
                                          Held = s.Files.Count(f => f.Status == JimakuFileStatus.Held),
                                          Queued = s.Files.Count(f => f.Status == JimakuFileStatus.Queued),
                                          s.SyncEnabled,
                                          s.CompletedAt,
                                          s.LastCheckedAt,
                                          s.LastSyncedAt,
                                          s.NextCheckAt,
                                          s.ConsecutiveFailures,
                                          s.LastError
                                      })
                                      .ToListAsync();

        return Ok(trackers);
    }

    [HttpGet("jimaku-trackers/{deckId:int}/files")]
    public async Task<IActionResult> GetJimakuTrackerFiles(int deckId)
    {
        var pattern = await dbContext.JimakuSources.Where(s => s.DeckId == deckId).Select(s => s.FilePattern).FirstOrDefaultAsync();
        if (pattern == null)
            return NotFound();

        var files = await dbContext.JimakuTrackedFiles.AsNoTracking().Where(f => f.SourceDeckId == deckId).ToListAsync();
        var seasons = JimakuEpisodeNumbers.ReadSeasons(pattern, files.Select(f => f.FileName));
        var severalSeasons = seasons.Values.Distinct().Count() > 1;

        return Ok(files.OrderBy(f => JimakuEpisodeNumbers.SortKey(seasons[f.FileName], f.EpisodeNumber) ?? double.MaxValue)
                       .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase)
                       .Select(f => new
                       {
                           f.FileName,
                           f.Size,
                           f.SourceModifiedAt,
                           Season = severalSeasons ? seasons[f.FileName] : (int?)null,
                           f.EpisodeNumber,
                           f.EpisodeNumberManual,
                           f.EpisodeTitle,
                           Status = f.Status.ToString(),
                           f.HoldReason,
                           f.ChildDeckId,
                           f.FirstSeenAt
                       }));
    }

    [HttpPost("jimaku-trackers/{deckId:int}/sync")]
    public async Task<IActionResult> SyncJimakuTrackerNow(int deckId)
    {
        if (!await dbContext.JimakuSources.AnyAsync(s => s.DeckId == deckId))
            return NotFound();

        var jobId = backgroundJobs.Enqueue<JimakuSyncJob>(job => job.SyncOne(deckId));
        return Accepted(new { Message = "Check queued.", JobId = jobId });
    }

    [HttpPost("jimaku-trackers/{deckId:int}/sync-enabled")]
    public async Task<IActionResult> SetJimakuTrackerSyncEnabled(int deckId, [FromBody] SetWebNovelSyncEnabledRequest model)
    {
        var source = await dbContext.JimakuSources.FirstOrDefaultAsync(s => s.DeckId == deckId);
        if (source == null)
            return NotFound();

        source.SyncEnabled = model.Enabled;
        if (model.Enabled)
        {
            source.CompletedAt = null;
            source.NextCheckAt = DateTimeOffset.UtcNow;
            source.ConsecutiveFailures = 0;
            source.LastError = null;
        }

        await dbContext.SaveChangesAsync();
        return Ok(new { source.DeckId, source.SyncEnabled });
    }

    [HttpPost("jimaku-trackers/{deckId:int}/settings")]
    public async Task<IActionResult> SetJimakuTrackerSettings(int deckId, [FromBody] SetJimakuTrackerSettingsRequest model)
    {
        var pattern = JimakuFilePattern.Normalise(model.Pattern);
        if (!JimakuFilePattern.IsValid(pattern) || pattern.Length > JimakuSource.MaxFilePatternLength)
        {
            return BadRequest(new
            {
                Message = $"Each pattern needs some text besides the wildcards, in at most {JimakuSource.MaxFilePatternLength} characters in total."
            });
        }

        if (model.TmdbSeasons.Any(s => s < 1) || model.ExpectedEpisodes is < 1)
            return BadRequest(new { Message = "The season and the episode count must be at least 1." });

        var source = await dbContext.JimakuSources.Include(s => s.Files).FirstOrDefaultAsync(s => s.DeckId == deckId);
        if (source == null)
            return NotFound();

        var tmdbSeasons = model.TmdbSeasons.Distinct().Order().ToList();
        var patternChanged = !string.Equals(source.FilePattern, pattern, StringComparison.Ordinal);
        if (source.CompletedAt != null &&
            (patternChanged || source.ExpectedEpisodesOverride != model.ExpectedEpisodes || !source.TmdbSeasons.SequenceEqual(tmdbSeasons)))
        {
            source.CompletedAt = null;
            source.SyncEnabled = true;
            source.NextCheckAt = DateTimeOffset.UtcNow;
        }

        if (patternChanged)
        {
            var regex = JimakuFilePattern.Compile(pattern);
            var stale = source.Files.Where(f => f.Status != JimakuFileStatus.Imported && !regex.IsMatch(f.FileName)).ToList();
            dbContext.JimakuTrackedFiles.RemoveRange(stale);
            source.FilePattern = pattern;
        }

        source.TmdbSeasons = tmdbSeasons;
        source.ExpectedEpisodesOverride = model.ExpectedEpisodes;
        await dbContext.SaveChangesAsync();

        return Ok(new { source.DeckId, source.FilePattern, source.TmdbSeasons, source.ExpectedEpisodesOverride });
    }

    /// <summary>Queued approves a held file for the next check; Ignored drops it for good. Imported rows are left alone.</summary>
    [HttpPost("jimaku-trackers/{deckId:int}/files/status")]
    public async Task<IActionResult> SetJimakuTrackedFileStatus(int deckId, [FromBody] SetJimakuTrackedFileStatusRequest model)
    {
        if (!Enum.TryParse<JimakuFileStatus>(model.Status, true, out var status) ||
            status is not (JimakuFileStatus.Queued or JimakuFileStatus.Ignored or JimakuFileStatus.Held))
            return BadRequest(new { Message = "A file can only be approved, ignored or put back on hold." });

        var file = await dbContext.JimakuTrackedFiles.FirstOrDefaultAsync(f => f.SourceDeckId == deckId && f.FileName == model.FileName);
        if (file == null)
            return NotFound();
        if (file.Status == JimakuFileStatus.Imported)
            return Conflict(new { Message = "This file is already in the deck. Delete its subdeck in the media editor instead." });
        if (status == JimakuFileStatus.Queued && JimakuFilePattern.IsArchive(file.FileName))
            return BadRequest(new { Message = "An archive cannot be ingested from here. Add its episodes in the media editor." });

        file.Status = status;
        if (status == JimakuFileStatus.Queued)
            file.HoldReason = null;
        await dbContext.SaveChangesAsync();

        return Ok(new { file.FileName, Status = file.Status.ToString() });
    }

    /// <summary>Corrects what a file will be ingested as. An empty number is read from the file name again at the next check.</summary>
    [HttpPost("jimaku-trackers/{deckId:int}/files/episode")]
    public async Task<IActionResult> SetJimakuTrackedFileEpisode(int deckId, [FromBody] SetJimakuTrackedFileEpisodeRequest model)
    {
        if (model.EpisodeNumber is { } number && number is not (>= 0 and <= 9999))
            return BadRequest(new { Message = "The episode number must be between 0 and 9999." });

        var title = string.IsNullOrWhiteSpace(model.EpisodeTitle) ? null : model.EpisodeTitle.Trim();
        if (title?.Length > JimakuTrackedFile.MaxEpisodeTitleLength)
            return BadRequest(new { Message = $"The title is longer than {JimakuTrackedFile.MaxEpisodeTitleLength} characters." });

        var file = await dbContext.JimakuTrackedFiles.FirstOrDefaultAsync(f => f.SourceDeckId == deckId && f.FileName == model.FileName);
        if (file == null)
            return NotFound();
        if (file.Status == JimakuFileStatus.Imported)
            return Conflict(new { Message = "This file is already in the deck. Edit its subdeck in the media editor instead." });

        if (model.EpisodeNumber != null || file.EpisodeNumberManual)
        {
            file.EpisodeNumber = model.EpisodeNumber is { } entered ? Math.Round(entered, 1) : null;
            file.EpisodeNumberManual = model.EpisodeNumber != null;
        }

        file.EpisodeTitle = title;
        await dbContext.SaveChangesAsync();

        return Ok(new { file.FileName, file.EpisodeNumber, file.EpisodeNumberManual, file.EpisodeTitle });
    }

    /// <summary>Stops tracking; the deck and its episodes stay.</summary>
    [HttpDelete("jimaku-trackers/{deckId:int}")]
    public async Task<IActionResult> DeleteJimakuTracker(int deckId)
    {
        var source = await dbContext.JimakuSources.FirstOrDefaultAsync(s => s.DeckId == deckId);
        if (source == null)
            return NotFound();

        dbContext.JimakuSources.Remove(source);
        await dbContext.SaveChangesAsync();
        logger.LogInformation("Admin stopped tracking Jimaku entry {EntryId} on deck {DeckId}", source.JimakuEntryId, deckId);
        return NoContent();
    }

    private static async Task<JimakuEntrySnapshot?> LoadJimakuEntryAsync(int jimakuId, JimakuClient client, IMemoryCache cache)
    {
        var key = $"jimaku-entry:{jimakuId}";
        if (cache.TryGetValue(key, out JimakuEntrySnapshot? cached))
            return cached;

        var entry = await client.GetEntryAsync(jimakuId);
        if (entry == null)
            return null;

        var files = await client.GetFilesAsync(jimakuId) ?? [];
        var snapshot = new JimakuEntrySnapshot(entry, files.Select(JimakuRemoteFile.From).ToList());
        cache.Set(key, snapshot, JimakuPreviewCacheDuration);
        return snapshot;
    }

    private sealed record JimakuEntrySnapshot(JimakuEntry Entry, List<JimakuRemoteFile> Files);
}

public class AddJimakuTrackerRequest
{
    public required int JimakuId { get; set; }
    public required string Pattern { get; set; }

    /// <summary>Existing deck to keep in sync; empty creates the deck from the matching files</summary>
    public int? DeckId { get; set; }

    /// <summary>TMDB seasons the deck covers; empty for the whole show</summary>
    public List<int> TmdbSeasons { get; set; } = [];
    public int? ExpectedEpisodes { get; set; }
}

public class SetJimakuTrackerSettingsRequest
{
    public required string Pattern { get; set; }
    /// <summary>TMDB seasons the deck covers; empty for the whole show</summary>
    public List<int> TmdbSeasons { get; set; } = [];
    public int? ExpectedEpisodes { get; set; }
}

public class SetJimakuTrackedFileEpisodeRequest
{
    public required string FileName { get; set; }
    public double? EpisodeNumber { get; set; }
    public string? EpisodeTitle { get; set; }
}

public class SetJimakuTrackedFileStatusRequest
{
    public required string FileName { get; set; }
    public required string Status { get; set; }
}

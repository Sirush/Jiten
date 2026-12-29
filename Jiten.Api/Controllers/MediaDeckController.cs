using System.Linq.Expressions;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using AnkiNet;
using Hangfire;
using Jiten.Api.Authorization;
using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Enums;
using Jiten.Api.Helpers;
using Jiten.Api.Jobs;
using Jiten.Api.Services;
using Jiten.Api.Services.Forum;
using Jiten.Api.Telemetry;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Difficulty;
using Jiten.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using WanaKanaShaapu;
using Jiten.Core.Utils;
using Microsoft.AspNetCore.Authorization;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

/// <summary>
/// Endpoints for browsing media decks, vocabulary, downloads and related statistics.
/// </summary>
[ApiController]
[Route("api/media-deck")]
[EnableRateLimiting("fixed")]
[Produces("application/json")]
[SwaggerTag("Media decks and vocabulary")]
public class MediaDeckController(
    JitenDbContext context,
    IDbContextFactory<JitenDbContext> contextFactory,
    UserDbContext userContext,
    ICurrentUserService currentUserService,
    ILogger<MediaDeckController> logger,
    ILoggerFactory loggerFactory,
    IDiscordReportNotifier discordReports,
    IDeckWordResolver deckWordResolver,
    IFrequencySourceResolver frequencySourceResolver,
    IDeckDownloadService downloadService,
    IBackgroundJobClient backgroundJobClient,
    ICoverageJourneyService coverageJourneyService,
    Jiten.Core.Services.DeckVectorService deckVectorService,
    DescriptionSearchService descriptionSearchService,
    MediaTitleSearchService titleSearch,
    IDeckActivityBuffer activityBuffer,
    ISentenceTokenService sentenceTokens,
    IJitenPlusService jitenPlusService,
    SeriesService seriesService,
    ICardBatchService cardBatches,
    IKanjiDeckListService kanjiDeckList,
    IWordMediaLookup wordMedia) : ControllerBase
{

    private class DeckWithOccurrences
    {
        public Deck Deck { get; set; } = null!;
        public int Occurrences { get; set; }
    }
    private async Task ApplyViewerListEntriesAsync(List<DeckDto> dtos)
    {
        if (currentUserService.IsAuthenticated)
            await MediaListEntryHelper.ApplyListEntriesAsync(userContext, context, currentUserService.UserId!, dtos);
    }

    /// <summary>Fills ChildrenDeckCount with one grouped count instead of loading every child row, and DiscussionReplyCount from stored forum topics.</summary>
    private async Task ApplyDeckCountsAsync(List<DeckDto> dtos)
    {
        if (dtos.Count == 0) return;
        var ids = dtos.Select(d => d.DeckId).ToList();
        var counts = await context.Decks.AsNoTracking()
                                  .Where(d => d.ParentDeckId != null && ids.Contains(d.ParentDeckId.Value))
                                  .GroupBy(d => d.ParentDeckId!.Value)
                                  .Select(g => new { ParentDeckId = g.Key, Count = g.Count() })
                                  .ToDictionaryAsync(x => x.ParentDeckId, x => x.Count);
        var replies = await ForumTopicStore.ReplyCountsAsync(context, ForumSubject.Deck, ids);
        foreach (var dto in dtos)
        {
            dto.ChildrenDeckCount = counts.GetValueOrDefault(dto.DeckId);
            dto.DiscussionReplyCount = replies.GetValueOrDefault(dto.DeckId);
        }
    }

    /// <summary>
    /// Returns the IDs of all parent media decks.
    /// </summary>
    /// <returns>List of deck IDs.</returns>
    [HttpGet("get-media-decks-id")]
    [ResponseCache(Duration = 60 * 60)]
    [SwaggerOperation(Summary = "Get IDs of top-level media decks")]
    [ProducesResponseType(typeof(List<int>), StatusCodes.Status200OK)]
    public async Task<List<int>> GetMediaDecksId()
    {
        return await context.Decks.AsNoTracking().Where(d => d.ParentDeckId == null).Select(d => d.DeckId).ToListAsync();
    }

    /// <summary>LastUpdate ignores reparses: they touch every deck at once, which teaches Google to distrust lastmod.</summary>
    [HttpGet("get-media-decks-sitemap")]
    [ResponseCache(Duration = 60 * 60)]
    [SwaggerOperation(Summary = "Get top-level media decks for sitemap generation")]
    [ProducesResponseType(typeof(List<MediaDeckSitemapEntry>), StatusCodes.Status200OK)]
    public async Task<List<MediaDeckSitemapEntry>> GetMediaDecksForSitemap()
    {
        var lastEdits = await context.MetadataEdits.AsNoTracking()
                                     .Where(e => e.AppliedAt != null)
                                     .GroupBy(e => e.Deck!.ParentDeckId ?? e.DeckId)
                                     .Select(g => new { DeckId = g.Key, AppliedAt = g.Max(e => e.AppliedAt!.Value) })
                                     .ToDictionaryAsync(x => x.DeckId, x => x.AppliedAt);

        var decks = await context.Decks.AsNoTracking()
                                 .Where(d => d.ParentDeckId == null)
                                 .Select(d => new { d.DeckId, d.CreationDate, d.CoverName })
                                 .ToListAsync();

        return decks.Select(d =>
        {
            var lastUpdate = d.CreationDate;
            if (lastEdits.TryGetValue(d.DeckId, out var appliedAt))
            {
                var applied = new DateTimeOffset(DateTime.SpecifyKind(appliedAt, DateTimeKind.Utc));
                if (applied > lastUpdate) lastUpdate = applied;
            }

            return new MediaDeckSitemapEntry(d.DeckId, lastUpdate, d.CoverName);
        }).ToList();
    }

    /// <summary>
    /// Returns the deck dto of all parent media decks.
    /// </summary>
    /// <returns>List of decks with titles and ids.</returns>
    [HttpGet("get-media-decks-by-type/{mediaType}")]
    [ResponseCache(Duration = 60 * 60)]
    [SwaggerOperation(Summary = "Get list of top-level media decks by type")]
    [ProducesResponseType(typeof(List<DeckDto>), StatusCodes.Status200OK)]
    public async Task<List<DeckDto>> GetMediaDecksByType(MediaType mediaType)
    {
        var decks = await context.Decks.AsNoTracking().Where(d => d.ParentDeckId == null && d.MediaType == mediaType)
                                 .OrderBy(d => d.RomajiTitle)
                                 .Include(d => d.Links)
                                 .Include(d => d.Titles)
                                 .Include(d => d.DeckDifficulty)
                                 .AsSplitQuery()
                                 .ToListAsync();
        var dtos = decks.Select(deck => new DeckDto(deck)).ToList();
        await seriesService.ApplyRefsAsync(dtos);

        return dtos;
    }

    /// <summary>
    /// Returns slim difficulty-ranked rows for the public media-type hub pages
    /// </summary>
    [HttpGet("get-media-decks-by-type-ranked/{mediaType}")]
    [ResponseCache(Duration = 60 * 60, VaryByQueryKeys = ["page", "descending"])]
    [SwaggerOperation(Summary = "Get difficulty-ranked media decks by type (slim rows)")]
    [ProducesResponseType(typeof(PaginatedResponse<List<DeckRankingRowDto>>), StatusCodes.Status200OK)]
    public async Task<PaginatedResponse<List<DeckRankingRowDto>>> GetMediaDecksByTypeRanked(MediaType mediaType, int page = 1,
                                                                                            bool descending = false)
    {
        const int pageSize = 250;
        page = Math.Max(page, 1);
        // Guards the year extraction: an unset ReleaseDate is stored as -infinity, which date_part(...)::int overflows on.
        var firstKnownReleaseDate = new DateOnly(2, 1, 1);

        var query = context.Decks.AsNoTracking()
                           .Where(d => d.ParentDeckId == null && d.MediaType == mediaType && d.Difficulty > -1);

        var totalItems = await query.CountAsync();

        var ordered = descending
            ? query.OrderByDescending(d => (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                                          + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0))
                   .ThenBy(d => d.DeckId)
            : query.OrderBy(d => (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                                + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0))
                   .ThenBy(d => d.DeckId);

        var rows = await ordered.Skip((page - 1) * pageSize)
                                .Take(pageSize)
                                .Select(d => new DeckRankingRowDto
                                {
                                    DeckId = d.DeckId,
                                    OriginalTitle = d.OriginalTitle,
                                    RomajiTitle = d.RomajiTitle ?? "",
                                    EnglishTitle = d.EnglishTitle ?? "",
                                    Difficulty = (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                                                 + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0),
                                    CharacterCount = d.CharacterCount,
                                    ReleaseYear = d.ReleaseDate >= firstKnownReleaseDate ? d.ReleaseDate.Year : null,
                                })
                                .ToListAsync();

        return new PaginatedResponse<List<DeckRankingRowDto>>(rows, totalItems, pageSize, (page - 1) * pageSize);
    }

    /// <summary>
    /// Returns decks most semantically similar to the given deck, based on precomputed FastText
    /// embedding cosine similarity over content words.
    /// </summary>
    /// <param name="deckId">The deck to find similar media for.</param>
    /// <param name="limit">Maximum number of results (default 10, max 100).</param>
    /// <param name="mediaType">Optional media type filter.</param>
    /// <returns>Ranked list of similar decks with similarity scores.</returns>
    [HttpGet("get-similar-decks/{deckId:int}")]
    [ResponseCache(Duration = 60 * 60, VaryByQueryKeys = ["limit", "mediaType"], VaryByHeader = "Authorization, X-Api-Key")]
    [SwaggerOperation(Summary = "Get semantically-similar media decks")]
    [ProducesResponseType(typeof(List<SimilarDeckDto>), StatusCodes.Status200OK)]
    public async Task<List<SimilarDeckDto>> GetSimilarDecks(int deckId, [FromQuery] int limit = 10, [FromQuery] MediaType? mediaType = null)
    {
        limit = Math.Clamp(limit, 1, 100);

        // Over-fetch when filtering by media type so the filter doesn't starve the result set.
        // The service picks the right similarity strategy (short-regime gating vs pure cosine) itself.
        var fetch = mediaType == null ? limit : Math.Min(limit * 8, 400);
        var sims = await deckVectorService.FindSimilarForAsync(deckId, fetch);
        return await HydrateRankedDecks(sims, limit, mediaType);
    }

    /// <summary>
    /// Natural-language media search: ranks decks by how well their description matches the
    /// query ("slow-burn romance in a rural town", "探偵もの"). A media type named in the query
    /// ("a visual novel about ninja") becomes the filter unless an explicit one is passed.
    /// </summary>
    /// <param name="query">Free-text description of what to find, English or Japanese.</param>
    /// <param name="limit">Maximum number of results (default 20, max 100).</param>
    /// <param name="mediaType">Optional media type filter; overrides a type named in the query.</param>
    [HttpGet("search-by-description")]
    [EnableRateLimiting("heavy")]
    [ResponseCache(Duration = 60 * 10, VaryByQueryKeys = ["query", "limit", "mediaType"], VaryByHeader = "Authorization, X-Api-Key")]
    [SwaggerOperation(Summary = "Search media by describing it")]
    [ProducesResponseType(typeof(DescriptionSearchResponseDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DescriptionSearchResponseDto>> SearchByDescription([FromQuery] string query, [FromQuery] int limit = 20,
                                                                                      [FromQuery] MediaType? mediaType = null)
    {
        query = (query ?? "").Trim();
        if (query.Length is < 2 or > 500)
            return BadRequest("Query must be between 2 and 500 characters.");
        if (!descriptionSearchService.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Description search is not available.");

        limit = Math.Clamp(limit, 1, 100);
        var parsed = DescriptionQueryParser.Parse(query);
        var effectiveType = mediaType ?? parsed.MediaType;
        HashSet<int>? allowed = null;
        if (effectiveType != null)
            allowed = await context.Decks.AsNoTracking()
                                   .Where(d => d.ParentDeckId == null && d.MediaType == effectiveType)
                                   .Select(d => d.DeckId)
                                   .ToHashSetAsync();
        var matches = descriptionSearchService.Search(parsed.Text, limit, allowed);
        var results = await HydrateDescriptionMatches(matches.Select(m => (m.DeckId, m.Score)).ToList());
        return new DescriptionSearchResponseDto
        {
            Query = query,
            SearchedText = parsed.Text,
            DetectedMediaType = parsed.MediaType,
            MediaType = effectiveType,
            Results = results
        };
    }

    /// <summary>Loads the full list-page DeckDto for ranked description matches; the slim card DTO lacks fields the card and table views render.</summary>
    private async Task<List<DescriptionMatchDto>> HydrateDescriptionMatches(List<(int DeckId, float Similarity)> sims)
    {
        if (sims.Count == 0)
            return [];

        var ids = sims.Select(s => s.DeckId).ToList();
        var decks = await context.Decks.AsNoTracking()
                                 .Where(d => ids.Contains(d.DeckId))
                                 .Include(d => d.Links)
                                 .Include(d => d.Titles)
                                 .Include(d => d.DeckGenres)
                                 .Include(d => d.DeckTags)
                                 .ThenInclude(dt => dt.Tag)
                                 .Include(d => d.DeckDifficulty)
                                 .Include(d => d.RelationshipsAsSource)
                                 .ThenInclude(r => r.TargetDeck)
                                 .Include(d => d.RelationshipsAsTarget)
                                 .ThenInclude(r => r.SourceDeck)
                                 .AsSplitQuery()
                                 .ToDictionaryAsync(d => d.DeckId);

        var result = new List<DescriptionMatchDto>(sims.Count);
        foreach (var (deckId, similarity) in sims)
        {
            if (!decks.TryGetValue(deckId, out var deck))
                continue;
            var dto = new DeckDto(deck);
            dto.Relationships = DeckRelationshipDto.FromDeck(deck.RelationshipsAsSource, deck.RelationshipsAsTarget);
            result.Add(new DescriptionMatchDto { Deck = dto, Similarity = similarity });
        }

        var matchedDecks = result.Select(r => r.Deck).ToList();
        await ApplyDeckCountsAsync(matchedDecks);
        await seriesService.ApplyRefsAsync(matchedDecks);

        // Per-user data must not be shared from the response cache.
        if (currentUserService.IsAuthenticated)
        {
            Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            var coverages = await UserCoverageChunkHelper.GetCoverage(userContext, currentUserService.UserId!, result.Select(r => r.Deck.DeckId).ToList());
            coverages.ApplyTo(result.Select(r => r.Deck));
        }

        return result;
    }

    /// <summary>Applies the media-type filter to a ranked candidate list, then loads only the surviving decks.</summary>
    private async Task<List<SimilarDeckDto>> HydrateRankedDecks(List<(int DeckId, float Similarity)> sims, int limit, MediaType? mediaType)
    {
        if (sims.Count == 0)
            return new List<SimilarDeckDto>();

        var candidateIds = sims.Select(s => s.DeckId).ToList();

        // Cheap projection: which candidates pass the media-type filter, without hydrating any graphs.
        var matchingIds = await context.Decks.AsNoTracking()
                                       .Where(d => candidateIds.Contains(d.DeckId) && (mediaType == null || d.MediaType == mediaType))
                                       .Select(d => d.DeckId)
                                       .ToHashSetAsync();

        // Take the top `limit` survivors in similarity order, then hydrate only those decks.
        var finalIds = new List<int>(limit);
        foreach (var s in sims)
        {
            if (!matchingIds.Contains(s.DeckId))
                continue;
            finalIds.Add(s.DeckId);
            if (finalIds.Count >= limit)
                break;
        }

        if (finalIds.Count == 0)
            return new List<SimilarDeckDto>();

        var decks = await context.Decks.AsNoTracking()
                                 .Where(d => finalIds.Contains(d.DeckId))
                                 .Include(d => d.DeckDifficulty)
                                 .ToDictionaryAsync(d => d.DeckId);

        var similarityById = sims.ToDictionary(s => s.DeckId, s => s.Similarity);
        var result = new List<SimilarDeckDto>(finalIds.Count);
        foreach (var id in finalIds)
        {
            if (!decks.TryGetValue(id, out var deck))
                continue;

            result.Add(new SimilarDeckDto { Deck = new DeckCardDto(deck), Similarity = similarityById[id] });
        }

        // Decorate with the viewer's coverage so the frontend can render coverage borders.
        // Per-user data must not be shared from the response cache.
        if (currentUserService.IsAuthenticated)
        {
            Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            var userId = currentUserService.UserId!;
            var coverages = await UserCoverageChunkHelper.GetCoverage(userContext, userId, result.Select(r => r.Deck.DeckId).ToList());
            coverages.ApplyTo(result.Select(r => r.Deck));
        }

        return result;
    }

    /// <summary>
    /// Returns the distinct media types present among a deck's most similar media, so the
    /// frontend type filter can offer every type that actually has results — not just those
    /// that happen to fall in the top unfiltered page.
    /// </summary>
    /// <param name="deckId">The deck to find similar media for.</param>
    /// <returns>Distinct media types available in the similarity candidate pool.</returns>
    [HttpGet("get-similar-deck-types/{deckId:int}")]
    [ResponseCache(Duration = 60 * 60)]
    [SwaggerOperation(Summary = "Get media types available among similar decks")]
    [ProducesResponseType(typeof(List<MediaType>), StatusCodes.Status200OK)]
    public async Task<List<MediaType>> GetSimilarDeckTypes(int deckId)
    {
        // Mirror the over-fetch cap in GetSimilarDecks: a type is selectable iff a filtered
        // query could actually surface it, i.e. it appears within the same candidate pool.
        const int candidatePool = 400;
        var sims = await deckVectorService.FindSimilarForAsync(deckId, candidatePool);
        if (sims.Count == 0)
            return new List<MediaType>();

        var candidateIds = sims.Select(s => s.DeckId).ToList();
        return await context.Decks.AsNoTracking()
                            .Where(d => candidateIds.Contains(d.DeckId))
                            .Select(d => d.MediaType)
                            .Distinct()
                            .ToListAsync();
    }

    /// <summary>
    /// Returns the id of the franchise the deck belongs to, null when it belongs to none.
    /// </summary>
    /// <param name="deckId">The deck whose franchise to return.</param>
    [HttpGet("{deckId:int}/franchise")]
    [ResponseCache(Duration = 300, Location = ResponseCacheLocation.Client)]
    [AllowAnonymous]
    [SwaggerOperation(Summary = "Get the franchise id of a media deck")]
    [ProducesResponseType(typeof(DeckFranchiseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeckFranchiseDto>> GetFranchise(int deckId)
    {
        var dto = await context.Decks.AsNoTracking()
                               .Where(d => d.DeckId == deckId)
                               .Select(d => new DeckFranchiseDto { FranchiseId = d.FranchiseId })
                               .FirstOrDefaultAsync();
        return dto == null ? NotFound() : dto;
    }

    /// <summary>
    /// Returns lightweight media deck suggestions for autocomplete search.
    /// </summary>
    /// <param name="query">Search query (minimum 2 characters).</param>
    /// <param name="limit">Maximum number of results (default 5, max 10).</param>
    /// <returns>Media suggestions with total count.</returns>
    [HttpGet("search-suggestions")]
    [ResponseCache(Duration = 60, VaryByQueryKeys = ["query", "limit"])]
    [SwaggerOperation(Summary = "Get media suggestions for autocomplete")]
    [ProducesResponseType(typeof(MediaSuggestionsResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<MediaSuggestionsResponse>> GetSearchSuggestions(
        [FromQuery] string? query,
        [FromQuery] int limit = 5)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length < 2)
            return Ok(new MediaSuggestionsResponse());

        limit = Math.Clamp(limit, 1, 10);

        var results = await titleSearch.SearchPrimaryDecks(query, limit);

        if (results.Count == 0)
            return Ok(new MediaSuggestionsResponse());

        var totalCount = results[0].TotalCount;
        var orderedDeckIds = results.Select(r => r.DeckId).ToList();

        var decks = await context.Decks
                                 .AsNoTracking()
                                 .Where(d => orderedDeckIds.Contains(d.DeckId))
                                 .Select(d => new MediaSuggestionDto
                                              {
                                                  DeckId = d.DeckId, OriginalTitle = d.OriginalTitle, RomajiTitle = d.RomajiTitle,
                                                  EnglishTitle = d.EnglishTitle, MediaType = d.MediaType, CoverName = d.CoverName
                                              })
                                 .ToListAsync();

        // Preserve PGroonga ordering
        var deckMap = decks.ToDictionary(d => d.DeckId);
        var suggestions = orderedDeckIds
                          .Where(id => deckMap.ContainsKey(id))
                          .Select(id => deckMap[id])
                          .ToList();

        return Ok(new MediaSuggestionsResponse { Suggestions = suggestions, TotalCount = totalCount });
    }

    /// <summary>
    /// Applies the SQL-expressible browse filters (media type, numeric ranges, genre/tag include/exclude,
    /// exclude-sequels) to a primary-deck query. Shared by the deck list and the filter-facet counts so both
    /// stay in sync. Does not apply title search, coverage, status or ignored-deck filters.
    /// </summary>
    private static IQueryable<Deck> ApplyBrowseFilters(IQueryable<Deck> query, MediaType? mediaType,
                                                       int? charCountMin, int? charCountMax,
                                                       float? difficultyMin, float? difficultyMax,
                                                       int? releaseYearMin, int? releaseYearMax,
                                                       int? uniqueKanjiMin, int? uniqueKanjiMax,
                                                       int? subdeckCountMin, int? subdeckCountMax,
                                                       int? extRatingMin, int? extRatingMax,
                                                       float? speechSpeedMin, float? speechSpeedMax,
                                                       int? speechDurationMin, int? speechDurationMax,
                                                       string? genres, string? excludeGenres,
                                                       string? tags, string? excludeTags,
                                                       bool? excludeSequels,
                                                       int? runtimeMin = null, int? runtimeMax = null,
                                                       string? excludeMediaTypes = null)
    {
        if (mediaType != null)
            query = query.Where(d => d.MediaType == mediaType);

        if (mediaType == null && !string.IsNullOrEmpty(excludeMediaTypes))
        {
            var excluded = excludeMediaTypes.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                            .Select(t => int.TryParse(t, out var id) ? (MediaType?)id : null)
                                            .Where(t => t.HasValue)
                                            .Select(t => t!.Value)
                                            .ToList();
            if (excluded.Count > 0)
                query = query.Where(d => !excluded.Contains(d.MediaType));
        }

        if (runtimeMin != null)
            query = query.Where(d => (d.MedianChildRuntimeSeconds ?? d.RuntimeSeconds) >= runtimeMin);

        if (runtimeMax != null)
            query = query.Where(d => (d.MedianChildRuntimeSeconds ?? d.RuntimeSeconds) <= runtimeMax);

        if (charCountMin != null)
            query = query.Where(d => d.CharacterCount >= charCountMin);

        if (charCountMax != null)
            query = query.Where(d => d.CharacterCount <= charCountMax);

        if (difficultyMin != null)
            query = query.Where(d => (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0) >= difficultyMin);

        if (difficultyMax != null)
            query = query.Where(d => (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0) <= difficultyMax);

        if (releaseYearMin != null)
            query = query.ReleasedFromYear(releaseYearMin.Value);

        if (releaseYearMax != null)
            query = query.ReleasedUpToYear(releaseYearMax.Value);

        if (uniqueKanjiMin != null)
            query = query.Where(d => d.UniqueKanjiCount >= uniqueKanjiMin);

        if (uniqueKanjiMax != null)
            query = query.Where(d => d.UniqueKanjiCount <= uniqueKanjiMax);

        if (subdeckCountMin != null)
            query = query.Where(d => d.Children.Count >= subdeckCountMin);

        if (subdeckCountMax != null)
            query = query.Where(d => d.Children.Count <= subdeckCountMax);

        if (extRatingMin != null)
            query = query.Where(d => d.ExternalRating >= extRatingMin);

        if (extRatingMax != null)
            query = query.Where(d => d.ExternalRating <= extRatingMax);

        if (speechSpeedMin != null || speechSpeedMax != null)
        {
            query = query.Where(d => d.SpeechDuration > 0);

            if (speechSpeedMin != null)
                query = query.Where(d => d.SpeechMoraCount / (d.SpeechDuration / 60000.0) >= speechSpeedMin);

            if (speechSpeedMax != null)
                query = query.Where(d => d.SpeechMoraCount / (d.SpeechDuration / 60000.0) <= speechSpeedMax);
        }

        if (speechDurationMin != null)
            query = query.Where(d => d.SpeechDuration >= (long)speechDurationMin * 3_600_000L);

        if (speechDurationMax != null)
            query = query.Where(d => d.SpeechDuration <= (long)speechDurationMax * 3_600_000L);

        if (!string.IsNullOrEmpty(genres))
        {
            var genreIds = genres.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                 .Select(g => int.TryParse(g, out var genreId) ? (Genre?)genreId : null)
                                 .Where(g => g.HasValue)
                                 .Select(g => g!.Value)
                                 .ToList();

            if (genreIds.Any())
            {
                foreach (var genreId in genreIds)
                {
                    query = query.Where(d => d.DeckGenres.Any(dg => dg.Genre == genreId));
                }
            }
        }

        if (!string.IsNullOrEmpty(excludeGenres))
        {
            var excludeGenreIds = excludeGenres.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                               .Select(g => int.TryParse(g, out var genreId) ? (Genre?)genreId : null)
                                               .Where(g => g.HasValue)
                                               .Select(g => g!.Value)
                                               .ToList();

            if (excludeGenreIds.Any())
            {
                query = query.Where(d => !d.DeckGenres.Any(dg => excludeGenreIds.Contains(dg.Genre)));
            }
        }

        if (!string.IsNullOrEmpty(tags))
        {
            var tagIds = tags.Split(',', StringSplitOptions.RemoveEmptyEntries)
                             .Select(t => int.TryParse(t, out var tagId) ? (int?)tagId : null)
                             .Where(t => t.HasValue)
                             .Select(t => t!.Value)
                             .ToList();

            if (tagIds.Any())
            {
                foreach (var tagId in tagIds)
                {
                    query = query.Where(d => d.DeckTags.Any(dt => dt.TagId == tagId));
                }
            }
        }

        if (!string.IsNullOrEmpty(excludeTags))
        {
            var excludeTagIds = excludeTags.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                           .Select(t => int.TryParse(t, out var tagId) ? (int?)tagId : null)
                                           .Where(t => t.HasValue)
                                           .Select(t => t!.Value)
                                           .ToList();

            if (excludeTagIds.Any())
            {
                query = query.Where(d => !d.DeckTags.Any(dt => excludeTagIds.Contains(dt.TagId)));
            }
        }

        if (excludeSequels == true)
        {
            query = query.Where(d =>
                                    !d.RelationshipsAsSource.Any(r =>
                                                                     r.RelationshipType == DeckRelationshipType.Sequel ||
                                                                     r.RelationshipType == DeckRelationshipType.Fandisc));
        }

        return query;
    }

    /// <summary>
    /// Per-genre and per-tag deck counts for the current browse filter selection, so the filter UI can annotate
    /// each chip with how many matching decks carry it. Mirrors the deck list's SQL-expressible filters (it does
    /// not apply title search, coverage, status or ignored-deck filters, which are request- or user-specific).
    /// </summary>
    [HttpGet("filter-facets")]
    [ResponseCache(Duration = 300, VaryByQueryKeys =
                   [
                       "mediaType", "charCountMin", "charCountMax", "difficultyMin", "difficultyMax", "releaseYearMin",
                       "releaseYearMax", "uniqueKanjiMin", "uniqueKanjiMax", "subdeckCountMin", "subdeckCountMax",
                       "extRatingMin", "extRatingMax", "genres", "excludeGenres", "tags", "excludeTags", "speechSpeedMin",
                       "speechSpeedMax", "speechDurationMin", "speechDurationMax", "excludeSequels", "runtimeMin",
                       "runtimeMax", "excludeMediaTypes"
                   ])]
    [SwaggerOperation(Summary = "Browse filter facet counts",
                      Description = "Returns per-genre and per-tag deck counts for the current filter selection.")]
    public async Task<IResult> GetFilterFacets(MediaType? mediaType = null,
                                               int? charCountMin = null, int? charCountMax = null,
                                               float? difficultyMin = null, float? difficultyMax = null,
                                               int? releaseYearMin = null, int? releaseYearMax = null,
                                               int? uniqueKanjiMin = null, int? uniqueKanjiMax = null,
                                               int? subdeckCountMin = null, int? subdeckCountMax = null,
                                               int? extRatingMin = null, int? extRatingMax = null,
                                               string? genres = null, string? excludeGenres = null,
                                               string? tags = null, string? excludeTags = null,
                                               float? speechSpeedMin = null, float? speechSpeedMax = null,
                                               int? speechDurationMin = null, int? speechDurationMax = null,
                                               bool? excludeSequels = null,
                                               int? runtimeMin = null, int? runtimeMax = null,
                                               string? excludeMediaTypes = null)
    {
        var query = ApplyBrowseFilters(context.Decks.AsNoTracking().Where(d => d.ParentDeckId == null), mediaType,
                                       charCountMin, charCountMax, difficultyMin, difficultyMax, releaseYearMin,
                                       releaseYearMax, uniqueKanjiMin, uniqueKanjiMax, subdeckCountMin, subdeckCountMax,
                                       extRatingMin, extRatingMax, speechSpeedMin, speechSpeedMax, speechDurationMin,
                                       speechDurationMax, genres, excludeGenres, tags, excludeTags, excludeSequels,
                                       runtimeMin, runtimeMax, excludeMediaTypes);

        var genreCounts = await query.SelectMany(d => d.DeckGenres)
                                     .GroupBy(dg => dg.Genre)
                                     .Select(g => new { g.Key, Count = g.Count() })
                                     .ToDictionaryAsync(g => (int)g.Key, g => g.Count);

        var tagCounts = await query.SelectMany(d => d.DeckTags)
                                   .GroupBy(dt => dt.TagId)
                                   .Select(g => new { g.Key, Count = g.Count() })
                                   .ToDictionaryAsync(g => g.Key, g => g.Count);

        return Results.Ok(new { genreCounts, tagCounts });
    }

    /// <summary>
    /// Returns media decks with optional filtering, sorting and pagination.
    /// </summary>
    /// <param name="offset">Page offset (multiple of 50).</param>
    /// <param name="mediaType">Restrict to a specific media type.</param>
    /// <param name="wordId">If set, only decks containing this word are returned.</param>
    /// <param name="readingIndex">Reading index associated with wordId.</param>
    /// <param name="titleFilter">Full‑text filter on title (supports romaji/english/japanese).</param>
    /// <param name="sortBy">Sort field (title, difficulty, charCount, wordCount, sentenceLength, dialoguePercentage, subtitleRate, uKanji, uWordCount, uKanjiOnce, filter, releaseDate, coverage, uCoverage, totalCoverage, uTotalCoverage, communityVotes, popularity, etc.).</param>
    /// <param name="sortOrder">Ascending or Descending.</param>
    /// <param name="status">Comma-separated statuses, OR-ed together (nostatus, ignore, planning, ongoing, completed, dropped; empty or "none" shows all). Ignored decks are hidden unless "ignore" is listed. "fav" is a legacy alias for favourite=true.</param>
    /// <param name="favourite">If true, only decks the user has favourited are returned.</param>
    /// <param name="deckIds">Optional comma-separated top-level deck IDs to restrict results to (max 50). Includes ignored decks unless a status filter is also specified.</param>
    /// <returns>Paginated list of decks.</returns>
    [HttpGet("get-media-decks")]
    [ResponseCache(Duration = 300, VaryByHeader = "Authorization, X-Api-Key",
                   VaryByQueryKeys =
                   [
                       "offset", "mediaType", "wordId", "readingIndex", "titleFilter", "sortBy", "sortOrder", "status", "favourite",
                       "charCountMin", "charCountMax", "difficultyMin", "difficultyMax", "releaseYearMin", "releaseYearMax",
                       "uniqueKanjiMin",
                       "uniqueKanjiMax", "subdeckCountMin", "subdeckCountMax", "extRatingMin", "extRatingMax", "genres",
                       "excludeGenres", "tags", "excludeTags", "coverageMin", "coverageMax", "uniqueCoverageMin",
                       "uniqueCoverageMax", "totalCoverageMin", "totalCoverageMax", "uTotalCoverageMin", "uTotalCoverageMax",
                       "speechSpeedMin", "speechSpeedMax", "speechDurationMin", "speechDurationMax", "excludeSequels",
                       "runtimeMin", "runtimeMax", "excludeMediaTypes", "limit", "deckIds"
                   ])]
    [SwaggerOperation(Summary = "List media decks",
                      Description =
                          "Returns a paginated list of decks with optional filters, sorting and user coverage when authenticated.")]
    [ProducesResponseType(typeof(PaginatedResponse<List<DeckDto>>), StatusCodes.Status200OK)]
    public async Task<PaginatedResponse<List<DeckDto>>> GetMediaDecks(int? offset = 0, MediaType? mediaType = null,
                                                                      int wordId = 0, int readingIndex = 0, string? titleFilter = "",
                                                                      string? sortBy = "",
                                                                      SortOrder? sortOrder = null,
                                                                      string status = "",
                                                                      int? charCountMin = null, int? charCountMax = null,
                                                                      float? difficultyMin = null, float? difficultyMax = null,
                                                                      int? releaseYearMin = null, int? releaseYearMax = null,
                                                                      int? uniqueKanjiMin = null, int? uniqueKanjiMax = null,
                                                                      int? subdeckCountMin = null, int? subdeckCountMax = null,
                                                                      int? extRatingMin = null, int? extRatingMax = null,
                                                                      string? genres = null, string? excludeGenres = null,
                                                                      string? tags = null, string? excludeTags = null,
                                                                      float? coverageMin = null, float? coverageMax = null,
                                                                      float? uniqueCoverageMin = null, float? uniqueCoverageMax = null,
                                                                      float? totalCoverageMin = null, float? totalCoverageMax = null,
                                                                      float? uTotalCoverageMin = null, float? uTotalCoverageMax = null,
                                                                      float? speechSpeedMin = null, float? speechSpeedMax = null,
                                                                      int? speechDurationMin = null, int? speechDurationMax = null,
                                                                      bool? excludeSequels = null, bool? favourite = null,
                                                                      int? runtimeMin = null, int? runtimeMax = null,
                                                                      string? excludeMediaTypes = null, int? limit = null,
                                                                      string? deckIds = null)
    {
        // Responses carry the viewer's coverage and preferences; they must not be shared from a cache.
        if (currentUserService.IsAuthenticated)
        {
            Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        }

        var pageSize = Math.Clamp(limit ?? 50, 1, 50);

        List<int>? requestedDeckIds = null;
        if (deckIds != null || Request?.Query.ContainsKey("deckIds") == true)
        {
            requestedDeckIds = (deckIds ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                      .Select(t => int.TryParse(t, out var id) && id > 0 ? (int?)id : null)
                                      .Where(id => id.HasValue)
                                      .Select(id => id!.Value)
                                      .Distinct()
                                      .Take(50)
                                      .ToList();
            if (requestedDeckIds.Count == 0)
                return new PaginatedResponse<List<DeckDto>>([], 0, pageSize, offset ?? 0);
        }

        var query = context.Decks.AsNoTracking();

        // Use "Search then Load" pattern to preserve PGroonga ordering
        List<int>? orderedDeckIds = null;

        if (!string.IsNullOrEmpty(titleFilter))
        {
            var originalFilter = titleFilter.Trim();
            var romajiFilter = TextNormalizationHelper.ContainsRomaji(originalFilter)
                ? TextNormalizationHelper.NormaliseRomaji(originalFilter)
                : originalFilter;
            var hasRomajiVariant = romajiFilter != originalFilter.ToLowerInvariant();
            var filterNoSpaces = originalFilter.Replace(" ", "");
            var romajiFilterNoSpaces = romajiFilter.Replace(" ", "");
            var queryLength = originalFilter.Length;

            FormattableString sql = $$"""
                                      WITH exact_matches AS (
                                          SELECT DISTINCT dt."DeckId",
                                                 0 AS match_priority,
                                                 100.0 AS score,
                                                 dt."TitleType",
                                                 LENGTH(dt."Title") AS title_length
                                          FROM jiten."DeckTitles" dt
                                          WHERE LOWER(dt."Title") = LOWER({{originalFilter}})
                                             OR LOWER(dt."TitleNoSpaces") = LOWER({{filterNoSpaces}})
                                             OR ({{hasRomajiVariant}} AND (LOWER(dt."Title") = {{romajiFilter}} OR LOWER(dt."TitleNoSpaces") = {{romajiFilterNoSpaces}}))
                                      ),
                                      fuzzy_title_matches AS (
                                          SELECT dt."DeckId",
                                                 1 AS match_priority,
                                                 pgroonga_score(dt.tableoid, dt.ctid) AS score,
                                                 dt."TitleType",
                                                 LENGTH(dt."Title") AS title_length
                                          FROM jiten."DeckTitles" dt
                                          WHERE (dt."Title" &@~ pgroonga_query_escape({{originalFilter}}) OR ({{hasRomajiVariant}} AND dt."Title" &@~ pgroonga_query_escape({{romajiFilter}})))
                                            AND dt."DeckId" NOT IN (SELECT "DeckId" FROM exact_matches)
                                      ),
                                      fuzzy_nospace_matches AS (
                                          SELECT dt."DeckId",
                                                 2 AS match_priority,
                                                 pgroonga_score(dt.tableoid, dt.ctid) AS score,
                                                 dt."TitleType",
                                                 LENGTH(dt."TitleNoSpaces") AS title_length
                                          FROM jiten."DeckTitles" dt
                                          WHERE dt."TitleType" IN (1, 3)
                                            AND (dt."TitleNoSpaces" &@~ pgroonga_query_escape({{filterNoSpaces}}) OR ({{hasRomajiVariant}} AND dt."TitleNoSpaces" &@~ pgroonga_query_escape({{romajiFilterNoSpaces}})))
                                            AND dt."DeckId" NOT IN (SELECT "DeckId" FROM exact_matches)
                                            AND dt."DeckId" NOT IN (SELECT "DeckId" FROM fuzzy_title_matches)
                                      ),
                                      all_matches AS (
                                          SELECT * FROM exact_matches
                                          UNION ALL
                                          SELECT * FROM fuzzy_title_matches
                                          UNION ALL
                                          SELECT * FROM fuzzy_nospace_matches
                                      ),
                                      ranked AS (
                                          SELECT "DeckId",
                                                 MIN(match_priority) AS best_match,
                                                 MIN(CASE "TitleType"
                                                     WHEN 0 THEN 1
                                                     WHEN 1 THEN 2
                                                     WHEN 2 THEN 3
                                                     ELSE 4
                                                 END) AS best_type,
                                                 MAX(score) AS best_score,
                                                 {{queryLength}}::float / NULLIF(MIN(title_length), 0)::float AS length_ratio
                                          FROM all_matches
                                          GROUP BY "DeckId"
                                      )
                                      SELECT r."DeckId"
                                      FROM ranked r
                                      JOIN jiten."Decks" d ON r."DeckId" = d."DeckId"
                                      WHERE d."ParentDeckId" IS NULL
                                      ORDER BY r.best_match ASC, r.length_ratio DESC, r.best_type ASC, r.best_score DESC
                                      """;

            orderedDeckIds = await context.Database.SqlQuery<int>(sql).ToListAsync();

            if (orderedDeckIds.Count == 0)
                orderedDeckIds = await LevenshteinDeckIdsFallback(originalFilter, filterNoSpaces);

            query = query.Where(d => orderedDeckIds.Contains(d.DeckId));
        }
        else
        {
            query = query.Where(d => d.ParentDeckId == null);
        }

        if (requestedDeckIds != null)
        {
            query = query.Where(d => requestedDeckIds.Contains(d.DeckId));
        }

        query = ApplyBrowseFilters(query, mediaType, charCountMin, charCountMax, difficultyMin, difficultyMax,
                                   releaseYearMin, releaseYearMax, uniqueKanjiMin, uniqueKanjiMax, subdeckCountMin,
                                   subdeckCountMax, extRatingMin, extRatingMax, speechSpeedMin, speechSpeedMax,
                                   speechDurationMin, speechDurationMax, genres, excludeGenres, tags, excludeTags,
                                   excludeSequels, runtimeMin, runtimeMax, excludeMediaTypes);

        if (wordId != 0)
        {
            var holdingWord = await wordMedia.TitlesHoldingAsync(wordId, (byte)readingIndex);
            query = query.Where(d => holdingWord.Contains(d.DeckId));
        }

        Dictionary<int, UserDeckPreference> allUserPrefs = new();
        HashSet<int> favDeckIds = new();
        HashSet<int> ignoredDeckIds = new();

        if (currentUserService.IsAuthenticated)
        {
            var userId = currentUserService.UserId!;
            var prefsList = await userContext.UserDeckPreferences
                                             .AsNoTracking()
                                             .Where(p => p.UserId == userId)
                                             .ToListAsync();

            allUserPrefs = prefsList.ToDictionary(p => p.DeckId);
            favDeckIds = prefsList.Where(p => p.IsFavourite).Select(p => p.DeckId).ToHashSet();
            ignoredDeckIds = prefsList.Where(p => p.IsIgnored).Select(p => p.DeckId).ToHashSet();
        }

        var statusFilter = MediaStatusFilter.Parse(status);
        if (statusFilter.Favourite)
            favourite = true;

        if (currentUserService.IsAuthenticated && favourite == true)
        {
            query = query.Where(d => favDeckIds.Contains(d.DeckId));
        }

        if (currentUserService.IsAuthenticated
            && (requestedDeckIds == null || statusFilter.HasStatusCriteria || statusFilter.Ignored))
        {
            var (statusDeckIds, exclude) = statusFilter.ResolveDeckIds(allUserPrefs.Values, ignoredDeckIds);
            query = exclude
                ? query.Where(d => !statusDeckIds.Contains(d.DeckId))
                : query.Where(d => statusDeckIds.Contains(d.DeckId));
        }

        query = query.Include(d => d.Links)
                     .Include(d => d.Titles)
                     .Include(d => d.DeckGenres)
                     .Include(d => d.DeckTags)
                     .ThenInclude(dt => dt.Tag)
                     .Include(d => d.DeckDifficulty)
                     .Include(d => d.RelationshipsAsSource)
                     .ThenInclude(r => r.TargetDeck)
                     .Include(d => d.RelationshipsAsTarget)
                     .ThenInclude(r => r.SourceDeck);


        IQueryable<DeckWithOccurrences>? projectedQuery = null;
        if (wordId != 0)
        {
            projectedQuery = query.Select(d => new DeckWithOccurrences
                                               {
                                                   Deck = d, Occurrences = d.DeckWords
                                                                            .Where(dw => dw.WordId == wordId &&
                                                                                         dw.ReadingIndex == readingIndex)
                                                                            .Select(dw => (int?)dw.Occurrences)
                                                                            .FirstOrDefault() ?? 0
                                               });
        }

        if (string.IsNullOrEmpty(sortBy))
            sortBy = string.IsNullOrEmpty(titleFilter) ? "popularity" : "filter";
        var order = sortOrder ?? (sortBy is "popularity" or "filter" ? SortOrder.Descending : SortOrder.Ascending);

        var coverages = new UserCoverageChunkHelper.CoverageDictionaries();
        var coverageDict = coverages.MatureCoverage;
        var uniqueCoverageDict = coverages.MatureUniqueCoverage;
        var youngCoverageDict = coverages.YoungCoverage;
        var youngUniqueCoverageDict = coverages.YoungUniqueCoverage;

        var sentenceMetricsGranted = currentUserService.IsAuthenticated
                                     && await jitenPlusService.GetTierAsync(currentUserService.UserId!) >= JitenPlusTier.Trial;
        if (sortBy is "readable" or "iPlusOne" && !sentenceMetricsGranted)
            sortBy = string.IsNullOrEmpty(titleFilter) ? "popularity" : "filter";

        if (currentUserService.IsAuthenticated)
        {
            var allDeckIds = await query.OrderBy(d => d.DeckId).Select(d => d.DeckId).ToListAsync();
            var userId = currentUserService.UserId!;

            coverages = await UserCoverageChunkHelper.GetCoverage(userContext, userId, allDeckIds, includeSentences: sentenceMetricsGranted);
            coverageDict = coverages.MatureCoverage;
            uniqueCoverageDict = coverages.MatureUniqueCoverage;
            youngCoverageDict = coverages.YoungCoverage;
            youngUniqueCoverageDict = coverages.YoungUniqueCoverage;
            if (coverages.SentenceMetricsMissing)
                await RequestSentenceMetrics(userId);

            var totalCoverageDict = CombineCoverage(coverageDict, youngCoverageDict);
            var uniqueTotalCoverageDict = CombineCoverage(uniqueCoverageDict, youngUniqueCoverageDict);

            if (coverageMin != null || coverageMax != null)
            {
                var matchingIds = coverageDict
                                  .Where(kvp => (coverageMin == null || kvp.Value >= coverageMin) &&
                                                (coverageMax == null || kvp.Value <= coverageMax))
                                  .Select(kvp => kvp.Key)
                                  .ToHashSet();
                query = query.Where(d => matchingIds.Contains(d.DeckId));
            }

            if (uniqueCoverageMin != null || uniqueCoverageMax != null)
            {
                var matchingIds = uniqueCoverageDict
                                  .Where(kvp => (uniqueCoverageMin == null || kvp.Value >= uniqueCoverageMin) &&
                                                (uniqueCoverageMax == null || kvp.Value <= uniqueCoverageMax))
                                  .Select(kvp => kvp.Key)
                                  .ToHashSet();
                query = query.Where(d => matchingIds.Contains(d.DeckId));
            }

            if (totalCoverageMin != null || totalCoverageMax != null)
            {
                var matchingIds = totalCoverageDict
                                  .Where(kvp => (totalCoverageMin == null || kvp.Value >= totalCoverageMin) &&
                                                (totalCoverageMax == null || kvp.Value <= totalCoverageMax))
                                  .Select(kvp => kvp.Key)
                                  .ToHashSet();
                query = query.Where(d => matchingIds.Contains(d.DeckId));
            }

            if (uTotalCoverageMin != null || uTotalCoverageMax != null)
            {
                var matchingIds = uniqueTotalCoverageDict
                                  .Where(kvp => (uTotalCoverageMin == null || kvp.Value >= uTotalCoverageMin) &&
                                                (uTotalCoverageMax == null || kvp.Value <= uTotalCoverageMax))
                                  .Select(kvp => kvp.Key)
                                  .ToHashSet();
                query = query.Where(d => matchingIds.Contains(d.DeckId));
            }


            if (sortBy is "coverage" or "uCoverage" or "totalCoverage" or "uTotalCoverage" or "readable" or "iPlusOne")
            {
                var sortDict = sortBy switch
                {
                    "uCoverage" => uniqueCoverageDict,
                    "totalCoverage" => totalCoverageDict,
                    "uTotalCoverage" => uniqueTotalCoverageDict,
                    "readable" => coverages.ReadableSentences,
                    "iPlusOne" => CombineCoverage(coverages.ReadableSentences, coverages.IPlusOneSentences),
                    _ => coverageDict
                };

                return await HandleCoverageSorting(query, projectedQuery, order, offset ?? 0, pageSize, coverages, sortDict, allUserPrefs);
            }
        }

        if (wordId != 0)
        {
            return await HandleWordBasedQuery(projectedQuery!, wordId, readingIndex, sortBy, order, offset ?? 0, pageSize, coverages,
                                              allUserPrefs, orderedDeckIds);
        }

        query = ApplySorting(query, sortBy, order);
        var totalCount = await query.CountAsync();

        List<Deck> paginatedDecks;
        if (orderedDeckIds is { Count: > 0 } && sortBy == "filter")
        {
            var filteredIdsSet = (await query.Select(d => d.DeckId).ToListAsync()).ToHashSet();

            var filteredOrderedIds = orderedDeckIds.Where(id => filteredIdsSet.Contains(id)).ToList();

            var paginatedIds = filteredOrderedIds.Skip(offset ?? 0).Take(pageSize).ToList();

            var filteredQuery = query.Where(d => paginatedIds.Contains(d.DeckId));
            var unorderedDecks = await filteredQuery.AsSplitQuery().ToListAsync();

            var deckLookup = unorderedDecks.ToDictionary(d => d.DeckId);
            paginatedDecks = paginatedIds
                             .Where(id => deckLookup.ContainsKey(id))
                             .Select(id => deckLookup[id])
                             .ToList();
        }
        else
        {
            paginatedDecks = await query
                                   .Skip(offset ?? 0)
                                   .Take(pageSize)
                                   .AsSplitQuery()
                                   .ToListAsync();
        }

        var dtos = paginatedDecks.Select(deck => new DeckDto(deck)).ToList();

        foreach (var (dto, deck) in dtos.Zip(paginatedDecks))
            dto.Relationships = DeckRelationshipDto.FromDeck(deck.RelationshipsAsSource, deck.RelationshipsAsTarget);

        if (currentUserService.IsAuthenticated)
        {
            coverages.ApplyTo(dtos);
            foreach (var dto in dtos)
            {
                if (allUserPrefs.TryGetValue(dto.DeckId, out var pref))
                {
                    dto.Status = pref.Status;
                    dto.IsFavourite = pref.IsFavourite;
                    dto.IsIgnored = pref.IsIgnored;
                }
            }
        }

        await ApplyDeckCountsAsync(dtos);
        await seriesService.ApplyRefsAsync(dtos);
        await ApplyViewerListEntriesAsync(dtos);
        return new PaginatedResponse<List<DeckDto>>(dtos, totalCount, pageSize, offset ?? 0);
    }

    /// <summary>Queues one coverage recompute to fill in a Jiten+ viewer's sentence metrics; skipped while one is already pending.</summary>
    private async Task RequestSentenceMetrics(string userId)
    {
        var alreadyDirty = await userContext.UserMetadatas.AsNoTracking().AnyAsync(m => m.UserId == userId && m.CoverageDirty);
        if (alreadyDirty) return;

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        backgroundJobClient.Enqueue<ComputationJob>(job => job.ComputeUserCoverage(userId));
    }

    /// <summary>
    /// Mature + young coverage, capped at 100% to match the total shown on the deck cards.
    /// </summary>
    private static Dictionary<int, float> CombineCoverage(Dictionary<int, float> mature, Dictionary<int, float> young)
    {
        var combined = new Dictionary<int, float>(mature);

        foreach (var (deckId, youngValue) in young)
            combined[deckId] = Math.Min(combined.GetValueOrDefault(deckId) + youngValue, 100f);

        return combined;
    }

    private async Task<PaginatedResponse<List<DeckDto>>> HandleCoverageSorting(
        IQueryable<Deck> query,
        IQueryable<DeckWithOccurrences>? projectedQuery,
        SortOrder sortOrder,
        int offset,
        int pageSize,
        UserCoverageChunkHelper.CoverageDictionaries coverages,
        Dictionary<int, float> selectedDict,
        Dictionary<int, UserDeckPreference> preferencesDict)
    {
        var totalCount = await query.CountAsync();
        var allDeckIds = await query.Select(d => d.DeckId).ToListAsync();

        var idsWithCoverage = allDeckIds.Where(id => selectedDict.ContainsKey(id)).ToList();
        var idsWithoutCoverage = allDeckIds.Where(id => !selectedDict.ContainsKey(id)).ToList();

        IEnumerable<int> orderedWithCoverage = sortOrder == SortOrder.Ascending
            ? idsWithCoverage.OrderBy(id => selectedDict[id])
            : idsWithCoverage.OrderByDescending(id => selectedDict[id]);

        var orderedIds = orderedWithCoverage.Concat(idsWithoutCoverage).ToList();
        var pagedIds = orderedIds.Skip(offset).Take(pageSize).ToList();

        if (projectedQuery != null)
        {
            var paginatedProjections = await projectedQuery
                                             .Where(p => pagedIds.Contains(p.Deck.DeckId))
                                             .ToListAsync();

            var deckIdsToHydrate = paginatedProjections.Select(p => p.Deck.DeckId).ToList();

            var fullDecks = await context.Decks.AsNoTracking()
                                         .Where(d => deckIdsToHydrate.Contains(d.DeckId))
                                         .Include(d => d.Links)
                                         .Include(d => d.Titles)
                                         .Include(d => d.DeckGenres)
                                         .Include(d => d.DeckTags)
                                         .ThenInclude(dt => dt.Tag)
                                         .Include(d => d.DeckDifficulty)
                                         .Include(d => d.RelationshipsAsSource)
                                         .ThenInclude(r => r.TargetDeck)
                                         .Include(d => d.RelationshipsAsTarget)
                                         .ThenInclude(r => r.SourceDeck)
                                         .AsSplitQuery()
                                         .ToListAsync();

            var fullDeckMap = fullDecks.ToDictionary(d => d.DeckId);

            var orderIndex = pagedIds.Select((id, idx) => new { id, idx }).ToDictionary(k => k.id, v => v.idx);
            var paginatedResults = paginatedProjections
                                   .Where(p => fullDeckMap.ContainsKey(p.Deck.DeckId))
                                   .Select(p => new DeckWithOccurrences { Deck = fullDeckMap[p.Deck.DeckId], Occurrences = p.Occurrences })
                                   .OrderBy(r => orderIndex[r.Deck.DeckId])
                                   .ToList();

            var dtos = paginatedResults.Select(r => new DeckDto(r.Deck, r.Occurrences)).ToList();

            foreach (var (dto, result) in dtos.Zip(paginatedResults))
                dto.Relationships = DeckRelationshipDto.FromDeck(result.Deck.RelationshipsAsSource, result.Deck.RelationshipsAsTarget);

            foreach (var dto in dtos)
            {
                if (currentUserService.IsAuthenticated)
                {
                    if (preferencesDict.TryGetValue(dto.DeckId, out var pref))
                    {
                        dto.Status = pref.Status;
                        dto.IsFavourite = pref.IsFavourite;
                        dto.IsIgnored = pref.IsIgnored;
                    }
                }

            }

            coverages.ApplyTo(dtos);

            await ApplyDeckCountsAsync(dtos);
            await seriesService.ApplyRefsAsync(dtos);
            await ApplyViewerListEntriesAsync(dtos);
            return new PaginatedResponse<List<DeckDto>>(dtos, totalCount, pageSize, offset);
        }
        else
        {
            var pagedDecks = await query
                                   .Where(d => pagedIds.Contains(d.DeckId))
                                   .ToListAsync();

            var orderIndex = pagedIds.Select((id, idx) => new { id, idx }).ToDictionary(k => k.id, v => v.idx);
            pagedDecks = pagedDecks.OrderBy(d => orderIndex[d.DeckId]).ToList();

            var dtos = pagedDecks.Select(deck => new DeckDto(deck)).ToList();

            foreach (var (dto, deck) in dtos.Zip(pagedDecks))
                dto.Relationships = DeckRelationshipDto.FromDeck(deck.RelationshipsAsSource, deck.RelationshipsAsTarget);

            foreach (var dto in dtos)
            {
                if (currentUserService.IsAuthenticated)
                {
                    if (preferencesDict.TryGetValue(dto.DeckId, out var pref))
                    {
                        dto.Status = pref.Status;
                        dto.IsFavourite = pref.IsFavourite;
                        dto.IsIgnored = pref.IsIgnored;
                    }
                }

            }

            coverages.ApplyTo(dtos);

            await ApplyDeckCountsAsync(dtos);
            await seriesService.ApplyRefsAsync(dtos);
            await ApplyViewerListEntriesAsync(dtos);
            return new PaginatedResponse<List<DeckDto>>(dtos, totalCount, pageSize, offset);
        }
    }

    private IQueryable<Deck> ApplySorting(IQueryable<Deck> query, string sortBy, SortOrder sortOrder)
    {
        return sortBy switch
        {
            "difficulty" => sortOrder == SortOrder.Ascending
                ? query.Where(d => d.Difficulty > -1)
                       .OrderBy(d => (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                           + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0))
                       .ThenBy(d => d.DeckId)
                : query.Where(d => d.Difficulty > -1)
                       .OrderByDescending(d => (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                           + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0))
                       .ThenBy(d => d.DeckId),
            "charCount" => sortOrder == SortOrder.Ascending
                ? query.Where(d => d.MediaType != MediaType.Anime && d.MediaType != MediaType.Drama && d.MediaType != MediaType.Movie && d.MediaType != MediaType.Audio && d.MediaType != MediaType.YouTube)
                       .OrderBy(d => d.CharacterCount)
                       .ThenBy(d => d.DeckId)
                : query.Where(d => d.MediaType != MediaType.Anime && d.MediaType != MediaType.Drama && d.MediaType != MediaType.Movie && d.MediaType != MediaType.Audio && d.MediaType != MediaType.YouTube)
                       .OrderByDescending(d => d.CharacterCount)
                       .ThenBy(d => d.DeckId),
            "sentenceLength" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => (double)d.CharacterCount / d.SentenceCount).ThenBy(d => d.DeckId).Where(d => d.SentenceCount > 1 && !d.HideAverageSentenceLength)
                : query.OrderByDescending(d => (double)d.CharacterCount / d.SentenceCount).ThenBy(d => d.DeckId).Where(d => d.SentenceCount > 1 && !d.HideAverageSentenceLength),
            "dialoguePercentage" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.DialoguePercentage)
                       .ThenBy(d => d.DeckId)
                       .Where(d => !d.HideDialoguePercentage && d.DialoguePercentage != 0 && d.DialoguePercentage != 100)
                : query.OrderByDescending(d => d.DialoguePercentage)
                       .ThenBy(d => d.DeckId)
                       .Where(d => !d.HideDialoguePercentage && d.DialoguePercentage != 0 && d.DialoguePercentage != 100),
            "speechSpeed" => sortOrder == SortOrder.Ascending
                ? query.Where(d => d.SpeechDuration > 0)
                       .OrderBy(d => d.SpeechMoraCount / (d.SpeechDuration / 60000.0))
                       .ThenBy(d => d.DeckId)
                : query.Where(d => d.SpeechDuration > 0)
                       .OrderByDescending(d => d.SpeechMoraCount / (d.SpeechDuration / 60000.0))
                       .ThenBy(d => d.DeckId),
            "speechDuration" => sortOrder == SortOrder.Ascending
                ? query.Where(d => d.SpeechDuration > 0)
                       .OrderBy(d => d.SpeechDuration)
                       .ThenBy(d => d.DeckId)
                : query.Where(d => d.SpeechDuration > 0)
                       .OrderByDescending(d => d.SpeechDuration)
                       .ThenBy(d => d.DeckId),
            "wordCount" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.WordCount).ThenBy(d => d.DeckId)
                : query.OrderByDescending(d => d.WordCount).ThenBy(d => d.DeckId),
            "uKanji" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.UniqueKanjiCount).ThenBy(d => d.DeckId)
                : query.OrderByDescending(d => d.UniqueKanjiCount).ThenBy(d => d.DeckId),
            "uWordCount" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.UniqueWordCount).ThenBy(d => d.DeckId)
                : query.OrderByDescending(d => d.UniqueWordCount).ThenBy(d => d.DeckId),
            "uKanjiOnce" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.UniqueKanjiUsedOnceCount).ThenBy(d => d.DeckId)
                : query.OrderByDescending(d => d.UniqueKanjiUsedOnceCount).ThenBy(d => d.DeckId),
            "filter" => query.OrderBy(_ => 1), // Dummy ordering for pgroonga_score
            "releaseDate" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.ReleaseDate).ThenBy(d => d.DeckId)
                : query.OrderByDescending(d => d.ReleaseDate).ThenBy(d => d.DeckId),
            "addedDate" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.CreationDate).ThenBy(d => d.DeckId)
                : query.OrderByDescending(d => d.CreationDate).ThenBy(d => d.DeckId),
            "subdeckCount" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.Children.Count).ThenBy(d => d.DeckId)
                : query.OrderByDescending(d => d.Children.Count).ThenBy(d => d.DeckId),
            "extRating" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.ExternalRating)
                       .ThenBy(d => d.DeckId)
                       .Where(d => d.ExternalRating != 0)
                : query.OrderByDescending(d => d.ExternalRating)
                       .ThenBy(d => d.DeckId)
                       .Where(d => d.ExternalRating != 0),
            "communityVotes" => sortOrder == SortOrder.Ascending
                ? query.Where(d => d.DeckDifficulty != null && d.DeckDifficulty.DistinctVoterCount > 0)
                       .OrderBy(d => d.DeckDifficulty!.DistinctVoterCount)
                       .ThenBy(d => d.DeckId)
                : query.Where(d => d.DeckDifficulty != null && d.DeckDifficulty.DistinctVoterCount > 0)
                       .OrderByDescending(d => d.DeckDifficulty!.DistinctVoterCount)
                       .ThenBy(d => d.DeckId),
            "popularity" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.PopularityScore == 0).ThenBy(d => d.PopularityScore).ThenBy(d => d.ExternalRating).ThenBy(d => d.ReleaseDate).ThenBy(d => d.DeckId)
                : query.OrderByDescending(d => d.PopularityScore).ThenByDescending(d => d.ExternalRating).ThenByDescending(d => d.ReleaseDate).ThenBy(d => d.DeckId),
            _ => sortOrder == SortOrder.Ascending
                ? query.OrderBy(d => d.RomajiTitle).ThenBy(d => d.DeckId)
                : query.OrderByDescending(d => d.RomajiTitle).ThenBy(d => d.DeckId),
        };
    }

    private IQueryable<DeckWithOccurrences> ApplySorting(IQueryable<DeckWithOccurrences> query, string sortBy, SortOrder sortOrder)
    {
        return sortBy switch
        {
            "occurrences" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => p.Occurrences).ThenBy(p => p.Deck.DeckId)
                : query.OrderByDescending(p => p.Occurrences).ThenBy(p => p.Deck.DeckId),
            "difficulty" => sortOrder == SortOrder.Ascending
                ? query.Where(p => p.Deck.Difficulty > -1)
                       .OrderBy(p => (p.Deck.DifficultyOverride > -1 ? p.Deck.DifficultyOverride : p.Deck.Difficulty)
                           + (float)(p.Deck.DeckDifficulty != null ? p.Deck.DeckDifficulty.UserAdjustment : 0))
                       .ThenBy(p => p.Deck.DeckId)
                : query.Where(p => p.Deck.Difficulty > -1)
                       .OrderByDescending(p => (p.Deck.DifficultyOverride > -1 ? p.Deck.DifficultyOverride : p.Deck.Difficulty)
                           + (float)(p.Deck.DeckDifficulty != null ? p.Deck.DeckDifficulty.UserAdjustment : 0))
                       .ThenBy(p => p.Deck.DeckId),
            "charCount" => sortOrder == SortOrder.Ascending
                ? query.Where(p => p.Deck.MediaType != MediaType.Anime && p.Deck.MediaType != MediaType.Drama && p.Deck.MediaType != MediaType.Movie && p.Deck.MediaType != MediaType.Audio && p.Deck.MediaType != MediaType.YouTube)
                       .OrderBy(p => p.Deck.CharacterCount)
                       .ThenBy(p => p.Deck.DeckId)
                : query.Where(p => p.Deck.MediaType != MediaType.Anime && p.Deck.MediaType != MediaType.Drama && p.Deck.MediaType != MediaType.Movie && p.Deck.MediaType != MediaType.Audio && p.Deck.MediaType != MediaType.YouTube)
                       .OrderByDescending(p => p.Deck.CharacterCount)
                       .ThenBy(p => p.Deck.DeckId),
            "sentenceLength" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => (double)p.Deck.CharacterCount / p.Deck.SentenceCount).ThenBy(p => p.Deck.DeckId).Where(p => p.Deck.SentenceCount > 1 && !p.Deck.HideAverageSentenceLength)
                : query.OrderByDescending(p => (double)p.Deck.CharacterCount / p.Deck.SentenceCount).ThenBy(p => p.Deck.DeckId).Where(p => p.Deck.SentenceCount > 1 && !p.Deck.HideAverageSentenceLength),
            "dialoguePercentage" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => p.Deck.DialoguePercentage)
                       .ThenBy(p => p.Deck.DeckId)
                       .Where(p => p.Deck.DialoguePercentage != 0 && p.Deck.DialoguePercentage != 100)
                : query.OrderByDescending(p => p.Deck.DialoguePercentage)
                       .ThenBy(p => p.Deck.DeckId)
                       .Where(p => p.Deck.DialoguePercentage != 0 && p.Deck.DialoguePercentage != 100),
            "speechSpeed" => sortOrder == SortOrder.Ascending
                ? query.Where(p => p.Deck.SpeechDuration > 0)
                       .OrderBy(p => p.Deck.SpeechMoraCount / (p.Deck.SpeechDuration / 60000.0))
                       .ThenBy(p => p.Deck.DeckId)
                : query.Where(p => p.Deck.SpeechDuration > 0)
                       .OrderByDescending(p => p.Deck.SpeechMoraCount / (p.Deck.SpeechDuration / 60000.0))
                       .ThenBy(p => p.Deck.DeckId),
            "speechDuration" => sortOrder == SortOrder.Ascending
                ? query.Where(p => p.Deck.SpeechDuration > 0)
                       .OrderBy(p => p.Deck.SpeechDuration)
                       .ThenBy(p => p.Deck.DeckId)
                : query.Where(p => p.Deck.SpeechDuration > 0)
                       .OrderByDescending(p => p.Deck.SpeechDuration)
                       .ThenBy(p => p.Deck.DeckId),
            "wordCount" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => p.Deck.WordCount).ThenBy(p => p.Deck.DeckId)
                : query.OrderByDescending(p => p.Deck.WordCount).ThenBy(p => p.Deck.DeckId),
            "uKanji" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => p.Deck.UniqueKanjiCount).ThenBy(p => p.Deck.DeckId)
                : query.OrderByDescending(p => p.Deck.UniqueKanjiCount).ThenBy(p => p.Deck.DeckId),
            "uWordCount" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => p.Deck.UniqueWordCount).ThenBy(p => p.Deck.DeckId)
                : query.OrderByDescending(p => p.Deck.UniqueWordCount).ThenBy(p => p.Deck.DeckId),
            "uKanjiOnce" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => p.Deck.UniqueKanjiUsedOnceCount).ThenBy(p => p.Deck.DeckId)
                : query.OrderByDescending(p => p.Deck.UniqueKanjiUsedOnceCount).ThenBy(p => p.Deck.DeckId),
            "filter" => query.OrderBy(_ => 1), // Dummy ordering for pgroonga_score
            "releaseDate" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => p.Deck.ReleaseDate).ThenBy(p => p.Deck.DeckId)
                : query.OrderByDescending(p => p.Deck.ReleaseDate).ThenBy(p => p.Deck.DeckId),
            "communityVotes" => sortOrder == SortOrder.Ascending
                ? query.Where(p => p.Deck.DeckDifficulty != null && p.Deck.DeckDifficulty.DistinctVoterCount > 0)
                       .OrderBy(p => p.Deck.DeckDifficulty!.DistinctVoterCount)
                       .ThenBy(p => p.Deck.DeckId)
                : query.Where(p => p.Deck.DeckDifficulty != null && p.Deck.DeckDifficulty.DistinctVoterCount > 0)
                       .OrderByDescending(p => p.Deck.DeckDifficulty!.DistinctVoterCount)
                       .ThenBy(p => p.Deck.DeckId),
            "popularity" => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => p.Deck.PopularityScore == 0).ThenBy(p => p.Deck.PopularityScore).ThenBy(p => p.Deck.ExternalRating).ThenBy(p => p.Deck.ReleaseDate).ThenBy(p => p.Deck.DeckId)
                : query.OrderByDescending(p => p.Deck.PopularityScore).ThenByDescending(p => p.Deck.ExternalRating).ThenByDescending(p => p.Deck.ReleaseDate).ThenBy(p => p.Deck.DeckId),
            _ => sortOrder == SortOrder.Ascending
                ? query.OrderBy(p => p.Deck.RomajiTitle).ThenBy(p => p.Deck.DeckId)
                : query.OrderByDescending(p => p.Deck.RomajiTitle).ThenBy(p => p.Deck.DeckId),
        };
    }

    private async Task<Dictionary<int, ExampleSentenceDto>> FirstSentencePerTitle(List<int> titleDeckIds, int wordId, byte readingIndex)
    {
        var key = ExampleSentenceTokens.WordKey(wordId, readingIndex);
        var titleByDeck = await context.Decks
                                       .AsNoTracking()
                                       .Where(d => titleDeckIds.Contains(d.DeckId)
                                                   || (d.ParentDeckId != null && titleDeckIds.Contains(d.ParentDeckId.Value)))
                                       .Select(d => new { d.DeckId, TitleId = d.ParentDeckId ?? d.DeckId })
                                       .ToDictionaryAsync(d => d.DeckId, d => d.TitleId);
        var deckIds = titleByDeck.Keys.ToList();

        var firstPerDeck = await context.ExampleSentences
                                        .AsNoTracking()
                                        .Where(es => deckIds.Contains(es.DeckId) && es.WordKeys.Contains(key))
                                        .GroupBy(es => es.DeckId)
                                        .Select(g => new { DeckId = g.Key, SentenceId = g.Min(es => es.SentenceId) })
                                        .ToListAsync();

        var sentenceByTitle = firstPerDeck
                              .GroupBy(r => titleByDeck[r.DeckId])
                              .ToDictionary(g => g.Key, g => g.Min(r => r.SentenceId));
        var sentenceIds = sentenceByTitle.Values.ToList();
        var texts = await context.ExampleSentences
                                 .AsNoTracking()
                                 .Where(es => sentenceIds.Contains(es.SentenceId))
                                 .Select(es => new { es.SentenceId, es.Text, es.Tokens })
                                 .ToDictionaryAsync(es => es.SentenceId);
        var rows = sentenceByTitle
                   .Where(kv => texts.ContainsKey(kv.Value))
                   .Select(kv => (TitleId: kv.Key, texts[kv.Value].SentenceId, texts[kv.Value].Text, texts[kv.Value].Tokens))
                   .ToList();

        var furigana = await sentenceTokens.BuildFuriganaDtosAsync(rows.Select(r => (r.SentenceId, r.Text, (byte[]?)r.Tokens)));

        var result = new Dictionary<int, ExampleSentenceDto>();
        foreach (var row in rows)
        {
            if (ExampleSentenceTokens.FindForm(ExampleSentenceTokens.Decode(row.Tokens), wordId, readingIndex) is not { } token) continue;
            result[row.TitleId] = new ExampleSentenceDto
            {
                SentenceId = row.SentenceId, Text = row.Text, WordPosition = token.Position, WordLength = token.Length,
                Furigana = furigana.GetValueOrDefault(row.SentenceId)?.Furigana,
                Words = furigana.GetValueOrDefault(row.SentenceId)?.Words
            };
        }

        return result;
    }

    private async Task<PaginatedResponse<List<DeckDto>>> HandleWordBasedQuery(
        IQueryable<DeckWithOccurrences> projectedQuery, int wordId, int readingIndex, string sortBy, SortOrder sortOrder, int offset,
        int pageSize, UserCoverageChunkHelper.CoverageDictionaries coverages,
        Dictionary<int, UserDeckPreference> preferencesDict, List<int>? orderedDeckIds)
    {
        projectedQuery = ApplySorting(projectedQuery, sortBy, sortOrder);

        var totalCount = await projectedQuery.CountAsync();

        List<DeckWithOccurrences> paginatedProjections;
        List<int>? paginatedIds = null;
        if (orderedDeckIds is { Count: > 0 } && sortBy == "filter")
        {
            var filteredIdsSet = (await projectedQuery.Select(p => p.Deck.DeckId).ToListAsync()).ToHashSet();

            var filteredOrderedIds = orderedDeckIds.Where(id => filteredIdsSet.Contains(id)).ToList();

            paginatedIds = filteredOrderedIds.Skip(offset).Take(pageSize).ToList();

            var filteredQuery = projectedQuery.Where(p => paginatedIds.Contains(p.Deck.DeckId));
            paginatedProjections = await filteredQuery.AsSplitQuery().ToListAsync();
        }
        else
        {
            paginatedProjections = await projectedQuery
                                         .Skip(offset)
                                         .Take(pageSize)
                                         .AsSplitQuery()
                                         .ToListAsync();
        }

        var deckIdsToHydrate = paginatedProjections.Select(p => p.Deck.DeckId).ToList();
        var fullDecks = await context.Decks.AsNoTracking()
                                     .Where(d => deckIdsToHydrate.Contains(d.DeckId))
                                     .Include(d => d.Links)
                                     .Include(d => d.Titles)
                                     .Include(d => d.DeckGenres)
                                     .Include(d => d.DeckTags)
                                     .ThenInclude(dt => dt.Tag)
                                     .Include(d => d.DeckDifficulty)
                                     .Include(d => d.RelationshipsAsSource)
                                     .ThenInclude(r => r.TargetDeck)
                                     .Include(d => d.RelationshipsAsTarget)
                                     .ThenInclude(r => r.SourceDeck)
                                     .AsSplitQuery()
                                     .ToListAsync();

        var fullDeckMap = fullDecks.ToDictionary(d => d.DeckId);

        List<DeckWithOccurrences> paginatedResults;
        if (paginatedIds is { Count: > 0 })
        {
            var projectionLookup = paginatedProjections.ToDictionary(p => p.Deck.DeckId);
            paginatedResults = paginatedIds
                               .Where(id => projectionLookup.ContainsKey(id) && fullDeckMap.ContainsKey(id))
                               .Select(id => new DeckWithOccurrences
                                             {
                                                 Deck = fullDeckMap[id], Occurrences = projectionLookup[id].Occurrences
                                             })
                               .ToList();
        }
        else
        {
            paginatedResults = paginatedProjections
                               .Where(p => fullDeckMap.ContainsKey(p.Deck.DeckId))
                               .Select(p => new DeckWithOccurrences { Deck = fullDeckMap[p.Deck.DeckId], Occurrences = p.Occurrences })
                               .ToList();
        }

        var targetDeckIds = paginatedResults.Select(r => r.Deck.DeckId).ToList();

        var exampleSentencesByDeck = await FirstSentencePerTitle(targetDeckIds, wordId, (byte)readingIndex);

        var dtos = paginatedResults
                   .Select(r => new DeckDto(
                                            r.Deck,
                                            r.Occurrences,
                                            exampleSentencesByDeck.GetValueOrDefault(r.Deck.DeckId)))
                   .ToList();

        foreach (var (dto, result) in dtos.Zip(paginatedResults))
            dto.Relationships = DeckRelationshipDto.FromDeck(result.Deck.RelationshipsAsSource, result.Deck.RelationshipsAsTarget);

        if (currentUserService.IsAuthenticated)
        {
            coverages.ApplyTo(dtos);
            foreach (var dto in dtos)
            {
                if (preferencesDict.TryGetValue(dto.DeckId, out var pref))
                {
                    dto.Status = pref.Status;
                    dto.IsFavourite = pref.IsFavourite;
                    dto.IsIgnored = pref.IsIgnored;
                }
            }
        }

        await ApplyDeckCountsAsync(dtos);
        await seriesService.ApplyRefsAsync(dtos);
        await ApplyViewerListEntriesAsync(dtos);
        return new PaginatedResponse<List<DeckDto>>(dtos, totalCount, pageSize, offset);
    }

    /// <summary>
    /// Returns vocabulary entries for a given deck with sorting and pagination.
    /// </summary>
    /// <param name="id">Deck identifier.</param>
    /// <param name="sortBy">Sort by globalFreq | deckFreq | chrono.</param>
    /// <param name="sortOrder">Ascending or Descending.</param>
    /// <param name="offset">Pagination offset.</param>
    /// <param name="displayFilter">When authenticated: all, or a comma-separated set of unknown | learning | young | mature | mastered | blacklisted.</param>
    /// <param name="suspended">Suspended cards: show | hide | only.</param>
    /// <param name="redundant">Redundant forms: show | hide | only.</param>
    /// <param name="search">Optional text search filter (Japanese, romaji, or English).</param>
    /// <param name="limit">Page size, clamped to 1-200.</param>
    /// <returns>Paginated deck vocabulary list.</returns>
    [HttpGet("{id}/vocabulary")]
    [ServiceFilter(typeof(DeckQuotaFilter))]
    [SwaggerOperation(Summary = "Get deck vocabulary")]
    [ProducesResponseType(typeof(PaginatedResponse<DeckVocabularyListDto?>), StatusCodes.Status200OK)]
    public async Task<PaginatedResponse<DeckVocabularyListDto?>> GetVocabulary(int id, string? sortBy = "",
                                                                               SortOrder sortOrder = SortOrder.Ascending,
                                                                               int? offset = 0, string displayFilter = "all",
                                                                               string? suspended = null, string? redundant = null,
                                                                               string? search = null,
                                                                               string? pos = null, string? excludePos = null,
                                                                               bool hideKanaOnly = false,
                                                                               int limit = 100,
                                                                               MediaType? frequencySource = null)
    {
        int pageSize = Math.Clamp(limit, 1, 200);

        frequencySource ??= (await frequencySourceResolver.Resolve()).MediaType;

        var deck = await context.Decks.AsNoTracking().FirstOrDefaultAsync(d => d.DeckId == id);

        if (deck == null)
            return new PaginatedResponse<DeckVocabularyListDto?>(null, 0, pageSize, offset ?? 0);

        var parentDeck = await context.Decks.AsNoTracking().FirstOrDefaultAsync(d => d.DeckId == deck.ParentDeckId);
        var parentDeckDto = parentDeck != null ? new DeckDto(parentDeck) : null;

        var query = await VocabularyFilterHelper.ApplyWordFilters(context, context.DeckWords.AsNoTracking().Where(dw => dw.DeckId == id),
                                                                  search, pos, excludePos, hideKanaOnly);
        var (deckWordsList, totalCount) = await VocabularyFilterHelper.PageAsync(context, currentUserService, query,
                                                                                VocabularyDisplayFilter.Parse(displayFilter, suspended, redundant),
                                                                                sortBy, sortOrder, frequencySource, offset ?? 0, pageSize);

        DeckVocabularyListDto dto = new() { ParentDeck = parentDeckDto, Deck = deck, AppliedFrequencySource = frequencySource };
        dto.Words = await VocabularyWordListBuilder.BuildAsync(context, frequencySourceResolver, currentUserService,
                                                               deckWordsList.Select(dw => new VocabularyRow(dw.WordId, dw.ReadingIndex, dw.Occurrences)).ToList(),
                                                               frequencySource);

        return new PaginatedResponse<DeckVocabularyListDto?>(dto, totalCount, pageSize, offset ?? 0);
    }

    [HttpGet("{id:int}/kanji")]
    [ServiceFilter(typeof(DeckQuotaFilter))]
    [SwaggerOperation(Summary = "List the kanji of a media deck",
                      Description = "A page of the kanji in the deck's vocabulary, most used first, each with its occurrences (a kanji counts once per occurrence of a word that holds it), meanings, school grade, JLPT level (5 = N5) and frequency rank. Kanji outside the deck's matched words are not listed, so the count can be lower than the deck's unique kanji. When authenticated, each kanji has the user's status and card state, and status filters the list. search takes kanji, a meaning, or a reading in kana; sortBy is frequency, jlpt, grade or kanken, anything else is occurrences; jlpt is comma-separated levels and jouyou is only or exclude.")]
    [ProducesResponseType(typeof(DeckKanjiListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IResult> GetKanji(int id, [FromQuery] int offset = 0, [FromQuery] int limit = 200, [FromQuery] string? search = null,
                                        [FromQuery] string sortBy = "", [FromQuery] SortOrder sortOrder = SortOrder.Ascending,
                                        [FromQuery] string? status = null, [FromQuery] string? jlpt = null,
                                        [FromQuery] KanjiJouyouFilter? jouyou = null)
    {
        var deck = await context.Decks.AsNoTracking().FirstOrDefaultAsync(d => d.DeckId == id);
        if (deck == null) return Results.NotFound();

        var parentDeck = deck.ParentDeckId == null
            ? null
            : await context.Decks.AsNoTracking().FirstOrDefaultAsync(d => d.DeckId == deck.ParentDeckId);
        var page = await kanjiDeckList.GetPage(KanjiDeckSpec.OfMediaDeck(id), currentUserService.UserId,
                                               new KanjiDeckListQuery(offset, limit, search, sortBy, sortOrder, status, jlpt, jouyou));
        return Results.Ok(new DeckKanjiListDto(new DeckDto(deck), parentDeck == null ? null : new DeckDto(parentDeck), page));
    }

    private static readonly string[] FunctionWordPosTags = ["prt", "aux", "aux-v", "aux-adj", "cop", "conj", "int"];
    private const int PreviewRareRankFloor = 30_000;
    private static readonly HashSet<string> NamePosTags =
    [
        "company", "given", "place", "person", "product", "ship", "surname", "unclass", "name-fem", "name-masc", "station",
        "group", "char", "creat", "dei", "doc", "ev", "fem", "fict", "leg", "masc", "myth", "obj",
        "organization", "oth", "relig", "serv", "work", "unc"
    ];

    /// <summary>
    /// Returns notable content words of a deck (most frequent plus rare long-tail), for the SSR preview on the detail page.
    /// </summary>
    [HttpGet("{id}/vocabulary-preview")]
    [ResponseCache(Duration = 60 * 60, VaryByQueryKeys = ["limit"])]
    [SwaggerOperation(Summary = "Get notable content words of a deck (slim rows)")]
    [ProducesResponseType(typeof(List<DeckVocabularyPreviewWordDto>), StatusCodes.Status200OK)]
    public async Task<List<DeckVocabularyPreviewWordDto>> GetVocabularyPreview(int id, int limit = 20)
    {
        limit = Math.Clamp(limit, 1, 50);
        int rareTarget = limit * 2 / 5;

        // Kanji-form requirement keeps kana filler (これ, こと, いい) out of the preview.
        var baseQuery = context.DeckWords.AsNoTracking()
                               .Where(dw => dw.DeckId == id)
                               .Where(dw => !context.JMDictWords.Any(w => w.WordId == dw.WordId &&
                                                                          w.PartsOfSpeech.Any(p => FunctionWordPosTags.Contains(p))))
                               .Where(dw => context.WordForms.Any(wf => wf.WordId == dw.WordId &&
                                                                        wf.ReadingIndex == (short)dw.ReadingIndex &&
                                                                        wf.FormType != JmDictFormType.KanaForm));

        var candidates = await baseQuery
                               .OrderByDescending(dw => dw.Occurrences).ThenBy(dw => dw.DeckWordId)
                               .Take(limit)
                               .Select(dw => new { dw.DeckWordId, dw.WordId, dw.ReadingIndex, dw.Occurrences })
                               .ToListAsync();

        var frequent = candidates.Take(limit - rareTarget).ToList();
        var takenIds = frequent.Select(f => f.DeckWordId).ToList();

        // Occurrences >= 3 keeps one-off noise out of the long-tail slots.
        var rareCandidates = await baseQuery
                                   .Where(dw => !takenIds.Contains(dw.DeckWordId) && dw.Occurrences >= 3)
                                   .Where(dw => !context.WordFormFrequencies.Any(f => f.WordId == dw.WordId &&
                                                                                      f.ReadingIndex == (short)dw.ReadingIndex &&
                                                                                      f.FrequencyRank > 0 &&
                                                                                      f.FrequencyRank <= PreviewRareRankFloor))
                                   .OrderByDescending(dw => dw.Occurrences).ThenBy(dw => dw.DeckWordId)
                                   .Take(rareTarget * 3)
                                   .Select(dw => new { dw.DeckWordId, dw.WordId, dw.ReadingIndex, dw.Occurrences })
                                   .ToListAsync();

        // Character names recur heavily and would fill every long-tail slot; cap them at half.
        var candidateWordIds = rareCandidates.Select(c => c.WordId).Distinct().ToList();
        var nameWordIds = (await context.JMDictWords.AsNoTracking()
                                        .Where(w => candidateWordIds.Contains(w.WordId))
                                        .Select(w => new { w.WordId, w.PartsOfSpeech })
                                        .ToListAsync())
                          .Where(w => w.PartsOfSpeech.Count > 0 && w.PartsOfSpeech.All(p => NamePosTags.Contains(p)))
                          .Select(w => w.WordId)
                          .ToHashSet();

        int nameCap = rareTarget / 2;
        var selectedRareIds = new HashSet<long>();
        int namesTaken = 0;
        foreach (var c in rareCandidates)
        {
            if (selectedRareIds.Count >= rareTarget) break;
            bool isName = nameWordIds.Contains(c.WordId);
            if (isName && namesTaken >= nameCap) continue;
            if (isName) namesTaken++;
            selectedRareIds.Add(c.DeckWordId);
        }

        var rare = rareCandidates.Where(c => selectedRareIds.Contains(c.DeckWordId)).ToList();

        var rareIds = rare.Select(r => r.DeckWordId).ToHashSet();
        var top = frequent.Concat(rare)
                          .Concat(candidates.Skip(limit - rareTarget).Where(c => !rareIds.Contains(c.DeckWordId)))
                          .Take(limit)
                          .ToList();

        var wordIds = top.Select(t => t.WordId).Distinct().ToList();
        if (wordIds.Count == 0)
            return [];

        var words = await context.JMDictWords.AsNoTracking()
                                 .Include(w => w.Definitions.OrderBy(d => d.SenseIndex))
                                 .Where(w => wordIds.Contains(w.WordId))
                                 .ToDictionaryAsync(w => w.WordId);
        var forms = await WordFormHelper.LoadWordForms(context, wordIds);
        var freqs = await WordFormHelper.LoadWordFormFrequencies(context, wordIds);

        return top.Select(t => new
                  {
                      t,
                      Form = forms.GetValueOrDefault((t.WordId, (short)t.ReadingIndex)),
                      Freq = freqs.GetValueOrDefault((t.WordId, (short)t.ReadingIndex)),
                  })
                  .Where(x => x.Form != null)
                  .Select(x => new DeckVocabularyPreviewWordDto
                  {
                      WordId = x.t.WordId,
                      ReadingIndex = (byte)x.t.ReadingIndex,
                      Reading = x.Form!.Text,
                      ReadingFurigana = x.Form.RubyText,
                      MainDefinition = words.GetValueOrDefault(x.t.WordId)?.Definitions.FirstOrDefault()?.EnglishMeanings.FirstOrDefault(),
                      FrequencyRank = x.Freq?.FrequencyRank,
                      Occurrences = x.t.Occurrences,
                  })
                  .ToList();
    }

    /// <summary>
    /// Returns details for a media deck including parent and subdecks.
    /// </summary>
    /// <param name="id">Deck identifier.</param>
    /// <param name="offset">Pagination offset for subdecks.</param>
    /// <param name="subdeckFilter">Title search over the subdecks (full-text with romaji and kana variants; a bare number also matches the subdeck position).</param>
    /// <param name="subdeckSort">Subdeck ordering; unset means best match while filtering, deck order otherwise.</param>
    /// <param name="subdeckSortOrder">Direction for <paramref name="subdeckSort"/>.</param>
    /// <param name="pageSize">Subdecks per page: 25, 50 or 100.</param>
    /// <param name="runtimeMin">Minimum subdeck runtime in seconds.</param>
    /// <param name="runtimeMax">Maximum subdeck runtime in seconds.</param>
    /// <param name="status">Comma-separated statuses of the current user, OR-ed together (nostatus, ignore, planning, ongoing, paused, completed, dropped; empty shows all). Once a status is set, ignored subdecks are hidden unless "ignore" is listed.</param>
    /// <returns>Deck detail with subdecks.</returns>
    [HttpGet("{id}/detail")]
    [SwaggerOperation(Summary = "Get deck details")]
    [ProducesResponseType(typeof(PaginatedResponse<DeckDetailDto?>), StatusCodes.Status200OK)]
    public async Task<PaginatedResponse<DeckDetailDto?>> GetMediaDeckDetail(int id, int? offset = 0,
                                                                           string? subdeckFilter = null,
                                                                           SubdeckSort? subdeckSort = null,
                                                                           SortOrder subdeckSortOrder = SortOrder.Ascending,
                                                                           int pageSize = 25,
                                                                           int? runtimeMin = null, int? runtimeMax = null,
                                                                           string? status = null,
                                                                           [FromServices] ISentenceStatsService? sentenceStats = null)
    {
        pageSize = pageSize switch { 50 => 50, 100 => 100, _ => 25 };

        var deck = await context.Decks.AsNoTracking()
                                .Include(d => d.Children)
                                .Include(d => d.Links)
                                .Include(d => d.DeckGenres)
                                .Include(d => d.DeckTags)
                                .ThenInclude(dt => dt.Tag)
                                .Include(d => d.DeckDifficulty)
                                .Include(d => d.RelationshipsAsSource)
                                .ThenInclude(r => r.TargetDeck)
                                .Include(d => d.RelationshipsAsTarget)
                                .ThenInclude(r => r.SourceDeck)
                                .FirstOrDefaultAsync(d => d.DeckId == id);

        if (deck == null)
            return new PaginatedResponse<DeckDetailDto?>(null, 0, pageSize, offset ?? 0);

        var parentDeck = deck.ParentDeckId == null
            ? null
            : await context.Decks.AsNoTracking().Include(d => d.DeckGenres).Include(d => d.DeckTags).ThenInclude(dt => dt.Tag).Include(d => d.DeckDifficulty)
                           .FirstOrDefaultAsync(d => d.DeckId == deck.ParentDeckId);
        var subDecks = context.Decks.AsNoTracking().Include(d => d.DeckGenres).Include(d => d.DeckTags).ThenInclude(dt => dt.Tag).Include(d => d.DeckDifficulty)
                              .Include(d => d.Links)
                              .Where(d => d.ParentDeckId == id);

        if (runtimeMin != null)
            subDecks = subDecks.Where(d => d.RuntimeSeconds >= runtimeMin);
        if (runtimeMax != null)
            subDecks = subDecks.Where(d => d.RuntimeSeconds <= runtimeMax);

        var statusFilter = MediaStatusFilter.Parse(status);
        if (currentUserService.IsAuthenticated && (statusFilter.HasStatusCriteria || statusFilter.Ignored))
        {
            var userId = currentUserService.UserId!;
            var childDeckIds = deck.Children.Select(c => c.DeckId).ToList();
            var childPreferences = await userContext.UserDeckPreferences.AsNoTracking()
                                                    .Where(p => p.UserId == userId && childDeckIds.Contains(p.DeckId))
                                                    .ToListAsync();
            var ignoredChildIds = childPreferences.Where(p => p.IsIgnored).Select(p => p.DeckId).ToHashSet();
            var (statusDeckIds, exclude) = statusFilter.ResolveDeckIds(childPreferences, ignoredChildIds);
            subDecks = exclude
                ? subDecks.Where(d => !statusDeckIds.Contains(d.DeckId))
                : subDecks.Where(d => statusDeckIds.Contains(d.DeckId));
        }

        List<int>? rankedIds = null;
        if (!string.IsNullOrWhiteSpace(subdeckFilter))
        {
            rankedIds = await SearchSubdeckIds(id, subdeckFilter.Trim());
            subDecks = subDecks.Where(d => rankedIds.Contains(d.DeckId));
        }

        var sort = subdeckSort ?? (rankedIds != null ? SubdeckSort.Relevance : SubdeckSort.Order);
        if (sort == SubdeckSort.Relevance && rankedIds == null) sort = SubdeckSort.Order;
        if (sort == SubdeckSort.Coverage && !currentUserService.IsAuthenticated) sort = SubdeckSort.Order;

        int totalCount = await subDecks.CountAsync();
        List<Deck> subDeckList;

        if (sort is SubdeckSort.Relevance or SubdeckSort.Coverage)
        {
            var candidateIds = await subDecks.OrderBy(d => d.DeckOrder).Select(d => d.DeckId).ToListAsync();
            List<int> orderedIds;
            if (sort == SubdeckSort.Relevance)
            {
                var candidates = candidateIds.ToHashSet();
                orderedIds = rankedIds!.Where(candidates.Contains).ToList();
                if (subdeckSortOrder == SortOrder.Descending) orderedIds.Reverse();
            }
            else
            {
                var coverage = (await UserCoverageChunkHelper.GetCoverage(userContext, currentUserService.UserId!, candidateIds)).MatureCoverage;
                // Zero means "not computed yet" as often as "nothing known", so those trail in both directions.
                var known = candidateIds.Where(cid => coverage.GetValueOrDefault(cid) > 0f);
                var ordered = subdeckSortOrder == SortOrder.Descending ? known.OrderByDescending(cid => coverage[cid]) : known.OrderBy(cid => coverage[cid]);
                orderedIds = ordered.Concat(candidateIds.Where(cid => coverage.GetValueOrDefault(cid) <= 0f)).ToList();
            }

            var pageIds = orderedIds.Skip(offset ?? 0).Take(pageSize).ToList();
            var pageIndex = pageIds.Select((did, idx) => (did, idx)).ToDictionary(x => x.did, x => x.idx);
            subDeckList = (await subDecks.Where(d => pageIds.Contains(d.DeckId)).ToListAsync())
                          .OrderBy(d => pageIndex[d.DeckId])
                          .ToList();
        }
        else
        {
            var descending = subdeckSortOrder == SortOrder.Descending;
            IOrderedQueryable<Deck> ordered = sort switch
            {
                SubdeckSort.Difficulty => descending ? subDecks.OrderByDescending(SubdeckDifficultyKey) : subDecks.OrderBy(SubdeckDifficultyKey),
                SubdeckSort.Length => descending ? subDecks.OrderByDescending(SubdeckLengthKey) : subDecks.OrderBy(SubdeckLengthKey),
                SubdeckSort.Date => descending ? subDecks.OrderByDescending(d => d.ReleaseDate) : subDecks.OrderBy(d => d.ReleaseDate),
                SubdeckSort.SpeechSpeed => descending ? subDecks.OrderByDescending(SubdeckSpeechSpeedKey) : subDecks.OrderBy(SubdeckSpeechSpeedKey),
                SubdeckSort.UniqueWords => descending ? subDecks.OrderByDescending(d => d.UniqueWordCount) : subDecks.OrderBy(d => d.UniqueWordCount),
                _ => descending ? subDecks.OrderByDescending(d => d.DeckOrder) : subDecks.OrderBy(d => d.DeckOrder),
            };
            subDeckList = await ordered.ThenBy(d => d.DeckOrder).ThenBy(d => d.DeckId)
                                       .Skip(offset ?? 0)
                                       .Take(pageSize)
                                       .ToListAsync();
        }

        var mainDeckDto = new DeckDto(deck);
        mainDeckDto.Relationships = DeckRelationshipDto.FromDeck(deck.RelationshipsAsSource, deck.RelationshipsAsTarget);
        List<DeckDto> subdeckDtos = [];

        foreach (var subDeck in subDeckList)
            subdeckDtos.Add(new DeckDto(subDeck));

        await seriesService.ApplyRefsAsync([mainDeckDto, ..subdeckDtos]);
        if (deck.ParentDeckId == null)
            mainDeckDto.DiscussionReplyCount = await ForumTopicStore.ReplyCountAsync(context, ForumSubject.Deck, deck.DeckId);

        DeckDetailsDto? viewerDetails = null;
        if (currentUserService.IsAuthenticated)
        {
            var userId = currentUserService.UserId!;
            var ids = new List<int> { mainDeckDto.DeckId };
            ids.AddRange(subdeckDtos.Select(d => d.DeckId));

            // On-demand child coverage: child slots are 0 after a parent-only daily recompute.
            // Compute the visible page inline immediately; enqueue a background job for all siblings.
            var childIds = deck.ParentDeckId.HasValue
                ? [deck.DeckId]                                      // visiting a child deck directly
                : subdeckDtos.Select(d => d.DeckId).ToArray();      // visiting a parent deck

            if (childIds.Length > 0 && await userContext.UserCoverageChunks.AnyAsync(c => c.UserId == userId))
            {
                var existingCoverage = await UserCoverageChunkHelper.GetCoverage(userContext, userId, childIds);
                if (childIds.Any(cid => existingCoverage.MatureCoverage.GetValueOrDefault(cid) == 0f))
                {
                    var parentId = deck.ParentDeckId ?? deck.DeckId;
                    await CoverageComputeService.ComputeSpecificDecksAsync(userContext, userId, childIds);
                    backgroundJobClient.Enqueue<ComputationJob>(job => job.ComputeUserChildrenCoverage(userId, parentId));
                }
            }

            var coverages = await UserCoverageChunkHelper.GetCoverage(userContext, userId, ids);
            var coverageDict = coverages.MatureCoverage;
            var uCoverageDict = coverages.MatureUniqueCoverage;
            var yCoverageDict = coverages.YoungCoverage;
            var yUCoverageDict = coverages.YoungUniqueCoverage;

            var preferences = await userContext.UserDeckPreferences.AsNoTracking()
                                               .Where(p => p.UserId == userId && ids.Contains(p.DeckId))
                                               .ToListAsync();
            var preferencesDict = preferences.ToDictionary(p => p.DeckId);

            if (coverageDict.TryGetValue(mainDeckDto.DeckId, out var mc)) mainDeckDto.Coverage = mc;
            if (uCoverageDict.TryGetValue(mainDeckDto.DeckId, out var muc)) mainDeckDto.UniqueCoverage = muc;
            if (yCoverageDict.TryGetValue(mainDeckDto.DeckId, out var myc)) mainDeckDto.YoungCoverage = myc;
            if (yUCoverageDict.TryGetValue(mainDeckDto.DeckId, out var myuc)) mainDeckDto.YoungUniqueCoverage = myuc;
            if (preferencesDict.TryGetValue(mainDeckDto.DeckId, out var mpref))
            {
                mainDeckDto.Status = mpref.Status;
                mainDeckDto.IsFavourite = mpref.IsFavourite;
                mainDeckDto.IsIgnored = mpref.IsIgnored;
            }

            var detailsDeckId = deck.ParentDeckId ?? deck.DeckId;
            var detailsPreference = detailsDeckId == deck.DeckId
                ? mpref
                : await userContext.UserDeckPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId && p.DeckId == detailsDeckId);
            if (detailsPreference != null)
                viewerDetails = DeckDetailsDto.From(detailsDeckId, detailsPreference,
                                                    await userContext.UserPinnedDecks.AnyAsync(p => p.UserId == userId && p.DeckId == detailsDeckId));

            // Stored sentence metrics exist per title only, so the visible subdecks are read exactly from their own text.
            var subdeckSentences = sentenceStats != null && subdeckDtos.Count > 0
                                   && await jitenPlusService.GetTierAsync(userId) >= JitenPlusTier.Trial
                ? await sentenceStats.GetOwnTextReadabilityAsync(subdeckDtos.Select(d => d.DeckId).ToList())
                : [];

            foreach (var subdeckDto in subdeckDtos)
            {
                if (subdeckSentences.TryGetValue(subdeckDto.DeckId, out var sentences))
                    (subdeckDto.ReadableSentences, subdeckDto.IPlusOneSentences) = (sentences.Readable, sentences.IPlusOne);
                if (coverageDict.TryGetValue(subdeckDto.DeckId, out var c)) subdeckDto.Coverage = c;
                if (uCoverageDict.TryGetValue(subdeckDto.DeckId, out var uc)) subdeckDto.UniqueCoverage = uc;
                if (yCoverageDict.TryGetValue(subdeckDto.DeckId, out var yc)) subdeckDto.YoungCoverage = yc;
                if (yUCoverageDict.TryGetValue(subdeckDto.DeckId, out var yuc)) subdeckDto.YoungUniqueCoverage = yuc;
                if (preferencesDict.TryGetValue(subdeckDto.DeckId, out var pref))
                {
                    subdeckDto.Status = pref.Status;
                    subdeckDto.IsFavourite = pref.IsFavourite;
                    subdeckDto.IsIgnored = pref.IsIgnored;
                }
            }

            await MediaListEntryHelper.ApplyListEntriesAsync(userContext, context, userId, [mainDeckDto, ..subdeckDtos]);
        }

        var parentDeckDto = parentDeck != null ? new DeckDto(parentDeck) : null;
        var dto = new DeckDetailDto { ParentDeck = parentDeckDto, MainDeck = mainDeckDto, SubDecks = subdeckDtos, ViewerDetails = viewerDetails };

        if (parentDeck == null)
        {
            var deckStats = await context.DeckStats.AsNoTracking().FirstOrDefaultAsync(ds => ds.DeckId == id);
            dto.CoverageMilestones = deckStats?.GetMilestones();
        }

        return new PaginatedResponse<DeckDetailDto?>(dto, totalCount, pageSize, offset ?? 0);
    }

    /// <summary>Widens a deck id to its whole media: the root plus every child, whichever member was passed.</summary>
    internal static async Task<List<int>?> ResolveMediaDeckIdsAsync(JitenDbContext context, int deckId)
    {
        var deck = await context.Decks.AsNoTracking()
                                .Where(d => d.DeckId == deckId)
                                .Select(d => new { d.DeckId, d.ParentDeckId })
                                .FirstOrDefaultAsync();
        if (deck == null)
            return null;

        var rootId = deck.ParentDeckId ?? deck.DeckId;
        var ids = new List<int> { rootId };
        ids.AddRange(await context.Decks.AsNoTracking()
                                  .Where(d => d.ParentDeckId == rootId)
                                  .Select(d => d.DeckId)
                                  .ToListAsync());
        return ids;
    }

    /// <summary>
    /// Synchronously recomputes the viewer's coverage for a whole media (root deck plus all subdecks).
    /// </summary>
    /// <param name="id">Any deck of the media: the root or one of its subdecks.</param>
    [HttpPost("{id}/coverage/refresh")]
    [Authorize]
    [EnableRateLimiting("coverage-refresh")]
    [SwaggerOperation(Summary = "Refresh the viewer's coverage for a media and its subdecks")]
    [ProducesResponseType(typeof(DeckCoverageRefreshResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IResult> RefreshDeckCoverage(int id)
    {
        var userId = currentUserService.UserId!;

        var deckIds = await ResolveMediaDeckIdsAsync(context, id);
        if (deckIds == null)
            return Results.NotFound();

        // Same eligibility gate as ComputationJob: a recompute for a user with almost no tracked words only writes zeroes.
        var hasSufficientFsrsCards = await userContext.WordCards.CountAsync(fc => fc.UserId == userId) >= 10;
        var hasWordSetSubscriptions = await userContext.UserWordSetStates.AnyAsync(uwss => uwss.UserId == userId);
        if (!hasSufficientFsrsCards && !hasWordSetSubscriptions)
            return Results.Ok(new DeckCoverageRefreshResponse { Status = "not_eligible" });

        // Without a full baseline, filling individual slots would make every other deck read 0; the client offers the account-wide refresh instead.
        if (!await userContext.UserCoverageChunks.AnyAsync(c => c.UserId == userId))
            return Results.Ok(new DeckCoverageRefreshResponse { Status = "no_baseline" });

        var hasJitenPlus = await jitenPlusService.GetTierAsync(userId) >= JitenPlusTier.Trial;
        var previousTimeout = userContext.Database.GetCommandTimeout();
        userContext.Database.SetCommandTimeout(TimeSpan.FromSeconds(120));
        try
        {
            await CoverageComputeService.ComputeSpecificDecksAsync(userContext, userId, deckIds, hasJitenPlus ? contextFactory : null);
        }
        finally
        {
            userContext.Database.SetCommandTimeout(previousTimeout);
        }

        var coverage = await UserCoverageChunkHelper.GetCoverage(userContext, userId, [id], includeSentences: hasJitenPlus);
        return Results.Ok(new DeckCoverageRefreshResponse
        {
            Status = "refreshed",
            Coverage = coverage.MatureCoverage.GetValueOrDefault(id),
            UniqueCoverage = coverage.MatureUniqueCoverage.GetValueOrDefault(id),
            YoungCoverage = coverage.YoungCoverage.GetValueOrDefault(id),
            YoungUniqueCoverage = coverage.YoungUniqueCoverage.GetValueOrDefault(id),
            ReadableSentences = coverage.ReadableSentences.TryGetValue(id, out var readable) ? readable : null,
            IPlusOneSentences = coverage.IPlusOneSentences.TryGetValue(id, out var iPlusOne) ? iPlusOne : null,
        });
    }

    /// <summary>
    /// Downloads a deck in the requested format and order. Supports filtering and excluding known words.
    /// </summary>
    /// <param name="id">Deck identifier.</param>
    /// <param name="request">Download options.</param>
    /// <returns>File content result with the generated deck.</returns>
    [HttpPost("{id}/download")]
    [EnableRateLimiting("download")]
    [ServiceFilter(typeof(DeckQuotaFilter))]
    [SwaggerOperation(Summary = "Download a deck",
                      Description = "Generate a deck file (Anki, CSV, TXT, Yomitan) with optional filters and ordering.")]
    [Produces("application/x-binary", "text/csv", "text/plain", "application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IResult> DownloadDeck(int id, [FromBody] DeckDownloadRequest request,
                                            [FromServices] ISentenceUnlockOrder sentenceUnlockOrder,
                                            [FromServices] StackExchange.Redis.IConnectionMultiplexer redis)
    {
        var deck = await context.Decks
                                .AsNoTracking()
                                .Include(d => d.Children)
                                .FirstOrDefaultAsync(d => d.DeckId == id);

        if (deck == null)
        {
            return Results.NotFound();
        }

        if (request.Format == DeckFormat.Yomitan)
        {
            var yomitanBytes = await YomitanHelper.GenerateYomitanFrequencyDeckFromDeck(contextFactory, deck);
            return Results.File(yomitanBytes, "application/zip", $"freq_{deck.OriginalTitle}.zip");
        }

        var (deckWordsRaw, error) = await ResolveDeckWords(
                                                           id, deck, request.DownloadType, request.Order,
                                                           request.MinFrequency, request.MaxFrequency,
                                                           request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                                                           request.TargetPercentage,
                                                           request.MinOccurrences, request.MaxOccurrences,
                                                           request.StartFromKnown, request.FrequencySource);

        if (error != null)
            return error;

        if (request.Order == DeckOrder.SentenceUnlock)
            deckWordsRaw = await sentenceUnlockOrder.OrderAsync(id, deckWordsRaw!, dw => (dw.WordId, dw.ReadingIndex));

        var wordIds = deckWordsRaw!.Select(dw => (long)dw.WordId).ToList();

        List<(int WordId, byte ReadingIndex, int Occurrences)> deckWords = deckWordsRaw!
                                                                           .Select(dw => new ValueTuple<int, byte, int>(dw.WordId,
                                                                                       dw.ReadingIndex, dw.Occurrences))
                                                                           .ToList();

        var sentenceDeckIds = deck.Children.Count != 0
            ? deck.Children.Select(c => c.DeckId).ToList()
            : new List<int> { id };
        var bytes = await downloadService.GenerateDownload(request, wordIds, deck.OriginalTitle, deckWords, sentenceDeckIds);

        if (bytes == null)
            return Results.BadRequest();

        var downloadLog = loggerFactory.CreateLogger("Jiten.Events.DeckDownload");
        var bulk = await BulkDownloadDetector.IsBulkAsync(redis, BulkDownloadDetector.SubjectFor(currentUserService.UserId, HttpContext),
                                                          id, DateTime.UtcNow, downloadLog);

        await RecordDownloadAsync(id, bulk);

        downloadLog.LogInformation(
            "User downloaded deck: DeckId={DeckId}, DeckTitle={DeckTitle}, Format={Format}, DownloadType={DownloadType}, WordCount={WordCount}, ExcludeMature={ExcludeMature}, ExcludeAllTracked={ExcludeAllTracked}, UserId={UserId}, ClientIp={ClientIp}, Bulk={Bulk}",
            id, deck.OriginalTitle, request.Format, request.DownloadType, deckWordsRaw!.Count,
            request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
            currentUserService.UserId ?? "anonymous", ClientIp.Resolve(HttpContext), bulk);

        return request.Format switch
        {
            DeckFormat.Anki => Results.File(bytes, "application/x-binary", $"{deck.OriginalTitle}.apkg"),
            DeckFormat.Csv => Results.File(bytes, "text/csv", $"{deck.OriginalTitle}.csv"),
            DeckFormat.Txt or DeckFormat.TxtRepeated => Results.File(bytes, "text/plain", $"{deck.OriginalTitle}.txt"),
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    [HttpPost("{id:int}/view")]
    [AllowAnonymous]
    [EnableRateLimiting("fixed")]
    [SwaggerOperation(Summary = "Record an engaged view of a deck",
                      Description = "Fired by the deck page after a delay.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public IResult RecordView(int id)
    {
        if (id > 0)
            activityBuffer.RecordView(id, VisitorKeyHelper.For(HttpContext));
        return Results.NoContent();
    }

    /// <summary>A bulk guest download skips the guest counter, which feeds popularity; a signed-in one still records the deck as downloaded for that user.</summary>
    private async Task RecordDownloadAsync(int deckId, bool bulk)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
        {
            if (!bulk)
                activityBuffer.RecordGuestDownload(deckId);
            return;
        }

        var exists = await userContext.DeckDownloads.AnyAsync(d => d.UserId == userId && d.DeckId == deckId);
        if (exists) return;

        userContext.DeckDownloads.Add(new DeckDownload { UserId = userId, DeckId = deckId, FirstDownloadAt = DateTime.UtcNow });
        try
        {
            await userContext.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            userContext.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Marks the resolved vocabulary of a deck as mastered or blacklisted in the user's vocabulary tracker.
    /// </summary>
    /// <param name="id">Deck identifier.</param>
    /// <param name="request">Learn options including vocabulary state.</param>
    /// <returns>Count of applied words and the state.</returns>
    [HttpPost("{id}/learn")]
    [Authorize]
    [EnableRateLimiting("download")]
    [SwaggerOperation(Summary = "Bulk-apply vocabulary from a deck",
                      Description = "Mark resolved vocabulary as mastered or blacklisted. No file is generated.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IResult> LearnDeck(int id, [FromBody] DeckLearnRequest request)
    {
        var state = request.VocabularyState?.ToLowerInvariant();
        if (state is not ("mastered" or "blacklisted"))
            return Results.BadRequest("VocabularyState must be 'mastered' or 'blacklisted'.");

        var deck = await context.Decks
                                .AsNoTracking()
                                .Include(d => d.Children)
                                .FirstOrDefaultAsync(d => d.DeckId == id);

        if (deck == null)
            return Results.NotFound();

        var (deckWordsRaw, error) = await ResolveDeckWords(
                                                           id, deck, request.DownloadType, request.Order,
                                                           request.MinFrequency, request.MaxFrequency,
                                                           request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                                                           request.TargetPercentage,
                                                           request.MinOccurrences, request.MaxOccurrences,
                                                           request.StartFromKnown, request.FrequencySource);

        if (error != null)
            return error;

        if (request.ExcludeKana)
        {
            var wordIds = deckWordsRaw!.Select(dw => dw.WordId).Distinct().ToList();
            var excludeKanaForms = await WordFormHelper.LoadWordForms(context, wordIds);

            deckWordsRaw = deckWordsRaw!.Where(dw =>
            {
                var form = excludeKanaForms.GetValueOrDefault((dw.WordId, (short)dw.ReadingIndex));
                if (form == null) return true;
                return !WanaKana.IsKana(form.Text);
            }).ToList();
        }

        var applied = await cardBatches.LearnDeckWordsAsync(deckWordsRaw!, state == "mastered", new CardBatchDetails { Kind = CardBatchKind.MediaDeck, DeckId = deck.DeckId }, request.CountAsNewlyLearned);

        logger.LogInformation(
                              "User applied learn to deck: DeckId={DeckId}, DeckTitle={DeckTitle}, State={State}, WordCount={WordCount}",
                              id, deck.OriginalTitle, state, applied);

        return Results.Ok(new { applied, state });
    }

    /// <summary>
    /// Parses a custom text into a temporary deck and returns the generated Anki package as base64.
    /// </summary>
    /// <param name="request">Text to parse.</param>
    /// <returns>JSON containing deck metadata and a base64-encoded file.</returns>
    [HttpPost("parse-custom-deck")]
    [EnableRateLimiting("custom-deck-parse")]
    [RequestSizeLimit(5_000_000)]
    [SwaggerOperation(Summary = "Parse custom deck text")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> ParseCustomDeck([FromBody] ParseCustomDeckRequest request)
    {
        if (request.Text.Length > 200000)
            return Results.BadRequest();

        var deck = await Parser.Parser.ParseTextToDeck(contextFactory, storeRawText: true, text: request.Text);
        deck.OriginalTitle = "Custom deck";
        var deckDownloadRequest = new DeckDownloadRequest() { DownloadType = DeckDownloadType.Full, Format = DeckFormat.Anki };
        var deckWords = deck.DeckWords.Select(dw => new ValueTuple<int, byte, int>(dw.WordId, dw.ReadingIndex, dw.Occurrences)).ToList();
        var wordIds = deck.DeckWords.Select(dw => (long)dw.WordId).ToList();

        var fileResult = await downloadService.GenerateDownload(deckDownloadRequest, wordIds, deck.OriginalTitle, deckWords, null);
        var deckDto = new DeckDto(deck);
        var fileBase64 = Convert.ToBase64String(fileResult!);

        logger.LogInformation(
                              "User parsed custom deck: CharacterCount={CharacterCount}, WordCount={WordCount}, UniqueWordCount={UniqueWordCount}",
                              deck.CharacterCount, deck.WordCount, deck.UniqueWordCount);

        var result = new
                     {
                         Deck = deckDto, File = new
                                                {
                                                    ContentBase64 = fileBase64, ContentType = "application/x-binary", // Mime type for .apkg
                                                    FileName = $"{deck.OriginalTitle}.apkg"
                                                }
                     };
        return Results.Json(result);
    }

    /// <summary>
    /// Returns the count of top-level decks per media type.
    /// </summary>
    [HttpGet("decks-count")]
    [ResponseCache(Duration = 600)]
    [SwaggerOperation(Summary = "Get deck counts by media type")]
    [ProducesResponseType(typeof(Dictionary<int, int>), StatusCodes.Status200OK)]
    public IResult GetDecksCountByMediaType()
    {
        Dictionary<int, int> decksCount = context.Decks.AsNoTracking()
                                                 .Where(d => d.ParentDeckId == null)
                                                 .GroupBy(d => d.MediaType)
                                                 .ToDictionary(g => (int)g.Key, g => g.Count());

        return Results.Ok(decksCount);
    }

    /// <summary>
    /// Returns the number of vocabulary items in a deck between global frequency ranks.
    /// </summary>
    /// <param name="id">Deck identifier.</param>
    /// <param name="minFrequency">Minimum global frequency rank (inclusive).</param>
    /// <param name="maxFrequency">Maximum global frequency rank (inclusive).</param>
    /// <param name="frequencySource">Media type whose ranking to use; omitted means the site-wide ranking.</param>
    [HttpGet("{id}/vocabulary-count-frequency")]
    [SwaggerOperation(Summary = "Count vocabulary in frequency range")]
    [ProducesResponseType(typeof(int), StatusCodes.Status200OK)]
    public IResult GetVocabularyCountByMediaFrequencyRange(int id, int minFrequency, int maxFrequency,
                                                           MediaType? frequencySource = null)
    {
        var deckWords = context.DeckWords.AsNoTracking().Where(dw => dw.DeckId == id);

        if (frequencySource.HasValue)
        {
            var source = frequencySource.Value;
            return Results.Ok(deckWords.Count(dw => context.WordFormFrequenciesByType
                                                           .Any(wff => wff.MediaType == source &&
                                                                       wff.WordId == dw.WordId &&
                                                                       wff.ReadingIndex == (short)dw.ReadingIndex &&
                                                                       wff.FrequencyRank >= minFrequency &&
                                                                       wff.FrequencyRank <= maxFrequency)));
        }

        var count = deckWords.Count(dw => context.WordFormFrequencies
                                                 .Any(wff => wff.WordId == dw.WordId &&
                                                             wff.ReadingIndex == (short)dw.ReadingIndex &&
                                                             wff.FrequencyRank >= minFrequency &&
                                                             wff.FrequencyRank <= maxFrequency));

        return Results.Ok(count);
    }

    /// <summary>
    /// Returns the number of vocabulary items in a deck filtered by occurrence count thresholds.
    /// </summary>
    /// <param name="id">Deck identifier.</param>
    /// <param name="minOccurrences">Minimum occurrence count (inclusive, optional).</param>
    /// <param name="maxOccurrences">Maximum occurrence count (inclusive, optional).</param>
    [HttpGet("{id}/vocabulary-count-occurrences")]
    [SwaggerOperation(Summary = "Count vocabulary by occurrence count")]
    [ProducesResponseType(typeof(int), StatusCodes.Status200OK)]
    public IResult GetVocabularyCountByOccurrences(int id, int? minOccurrences = null, int? maxOccurrences = null)
    {
        var query = context.DeckWords.AsNoTracking().Where(dw => dw.DeckId == id);

        if (minOccurrences.HasValue)
            query = query.Where(dw => dw.Occurrences >= minOccurrences.Value);
        if (maxOccurrences.HasValue)
            query = query.Where(dw => dw.Occurrences <= maxOccurrences.Value);

        return Results.Ok(query.Count());
    }

    /// <summary>
    /// Returns the number of vocabulary items in a deck after applying the same filters used for downloads/learn.
    /// </summary>
    /// <param name="id">Deck identifier.</param>
    /// <param name="request">Download options.</param>
    [HttpPost("{id}/vocabulary-count")]
    [SwaggerOperation(Summary = "Count vocabulary for download options")]
    [ProducesResponseType(typeof(int), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IResult> GetVocabularyCount(int id, [FromBody] DeckDownloadRequest request)
    {
        var deck = await context.Decks.AsNoTracking().FirstOrDefaultAsync(d => d.DeckId == id);
        if (deck == null)
            return Results.NotFound();

        var (deckWordsRaw, error) = await ResolveDeckWords(
                                                           id, deck,
                                                           request.DownloadType, DeckOrder.DeckFrequency,
                                                           request.MinFrequency, request.MaxFrequency,
                                                           request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                                                           request.TargetPercentage,
                                                           request.MinOccurrences, request.MaxOccurrences,
                                                           request.StartFromKnown, request.FrequencySource);

        if (error != null)
            return error;

        if (deckWordsRaw == null || deckWordsRaw.Count == 0)
            return Results.Ok(0);

        if (request.ExcludeKana)
        {
            var wordIds = deckWordsRaw.Select(dw => dw.WordId).Distinct().ToList();
            var excludeKanaForms = await WordFormHelper.LoadWordForms(context, wordIds);

            deckWordsRaw = deckWordsRaw.Where(dw =>
            {
                var form = excludeKanaForms.GetValueOrDefault((dw.WordId, (short)dw.ReadingIndex));
                if (form == null) return true;
                return !WanaKana.IsKana(form.Text);
            }).ToList();
        }

        return Results.Ok(deckWordsRaw.Count);
    }

    /// <summary>
    /// Gets decks from sliding 30-day windows based on offset for display in the update log
    /// </summary>
    /// <param name="offset">Window offset: 0 = last 30 days, 1 = days 30-60 ago, 2 = days 60-90 ago, etc.</param>
    /// <returns>Deck information for the specified 30-day window</returns>
    [HttpGet("media-update-log")]
    [ResponseCache(Duration = 60 * 10, VaryByQueryKeys = ["offset"])]
    [SwaggerOperation(Summary = "Get decks for update log")]
    [ProducesResponseType(typeof(PaginatedResponse<List<DeckDto>>), StatusCodes.Status200OK)]
    public async Task<PaginatedResponse<List<DeckDto>>> GetDecksForUpdateLog(int? offset = 0)
    {
        int offsetValue = offset ?? 0;
        var endDate = DateTimeOffset.UtcNow.AddDays(-30 * offsetValue);
        var startDate = endDate.AddDays(-30);

        var query = context.Decks.AsNoTracking()
                           .Where(d => d.ParentDeckId == null &&
                                       d.CreationDate >= startDate &&
                                       d.CreationDate < endDate)
                           .OrderByDescending(d => d.CreationDate);

        int totalCount = await query.CountAsync();

        var decks = await query.ToListAsync();

        var dtos = decks.Select(d => new DeckDto
                                     {
                                         DeckId = d.DeckId, CreationDate = d.CreationDate, OriginalTitle = d.OriginalTitle,
                                         RomajiTitle = d.RomajiTitle!, EnglishTitle = d.EnglishTitle!, MediaType = d.MediaType
                                     }).ToList();

        return new PaginatedResponse<List<DeckDto>>(dtos, totalCount, decks.Count, offsetValue);
    }

    /// <summary>
    /// Returns deck IDs that have a link of the specified type whose trailing URL segment matches the provided id.
    /// </summary>
    /// <param name="linkType">External link type.</param>
    /// <param name="id">Trailing identifier from the link URL.</param>
    [HttpGet("by-link-id/{linkType}/{id}")]
    [ResponseCache(Duration = 600, VaryByQueryKeys = ["id"])]
    [SwaggerOperation(Summary = "Find decks by external link id")]
    [ProducesResponseType(typeof(List<int>), StatusCodes.Status200OK)]
    public async Task<List<int>> GetMediaDeckIdsByLinkId(LinkType linkType, string id)
    {
        var suffix = "/" + id.ToLowerInvariant();

        return await context.Set<Link>()
                            .Where(l => l.LinkType == linkType)
                            .Where(l => l.Url.ToLower().EndsWith(suffix) ||
                                        l.Url.ToLower().EndsWith(suffix + "/"))
                            .Select(l => l.DeckId)
                            .Distinct()
                            .ToListAsync();
    }

    /// <summary>
    /// Returns all available tags for filtering (only tags with at least one associated media).
    /// </summary>
    [HttpGet("tags")]
    [ResponseCache(Duration = 3600)]
    [SwaggerOperation(Summary = "Get all tags")]
    [ProducesResponseType(typeof(List<TagDto>), StatusCodes.Status200OK)]
    public async Task<List<TagDto>> GetAllTags()
    {
        return await context.Tags
                            .AsNoTracking()
                            .Where(t => t.DeckTags.Any())
                            .OrderBy(t => t.Name)
                            .Select(t => new TagDto { TagId = t.TagId, Name = t.Name })
                            .ToListAsync();
    }

    /// <summary>
    /// Report an issue with a deck
    /// </summary>
    /// <param name="request">Issue type and comment.</param>
    /// <returns>Did the report get sent successfully.</returns>
    [HttpPost("report")]
    [EnableRateLimiting("report")]
    [SwaggerOperation(Summary = "Report an issue with a deck")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReportIssue([FromBody] ReportIssueRequest request)
    {
        if (!currentUserService.IsAuthenticated)
            return BadRequest("You are not logged in");

        if (string.IsNullOrEmpty(request.IssueType) || string.IsNullOrEmpty(request.Comment) || request.IssueType.Length > 30 ||
            request.Comment.Length > 1000)
            return BadRequest();

        var deck = await context.Decks.FirstOrDefaultAsync(d => d.DeckId == request.DeckId);

        if (deck == null)
            return BadRequest("Deck not found");

        var sent = await discordReports.SendAsync(currentUserService.UserId!, DiscordMarkdown.Sanitize(request.IssueType),
                                                  $"[{deck.OriginalTitle}](https://jiten.moe/decks/media/{deck.DeckId}/detail)\n\nComment:\n{DiscordMarkdown.Sanitize(request.Comment)}");

        if (sent)
        {
            logger.LogInformation("User reported deck issue: DeckId={DeckId}, IssueType={IssueType}",
                                  request.DeckId, request.IssueType);
            return Ok();
        }

        logger.LogWarning("Failed to send deck issue report: DeckId={DeckId}, IssueType={IssueType}",
                          request.DeckId, request.IssueType);
        return BadRequest("Failed to send report");
    }

    /// <summary>
    /// Get advanced stats for a deck such as coverage
    /// </summary>
    /// <param name="id">Deck ID</param>
    /// <returns>Advanced stats</returns>
    [HttpGet("{id}/stats")]
    [ResponseCache(Duration = 3600)]
    [SwaggerOperation(Summary = "Get advanced stats for a deck",
                      Description =
                          "Returns advanced deck statistics such as parametric coverage showing how many of the most frequent words are needed for various coverage percentages")]
    [ProducesResponseType(typeof(DeckStatsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeckStatsDto>> GetCoverageStats(int id)
    {
        var deckStats = await context.DeckStats
                                     .AsNoTracking()
                                     .FirstOrDefaultAsync(ds => ds.DeckId == id);

        if (deckStats == null)
        {
            return NotFound(new { message = "Missing deck stats" });
        }

        var milestones = deckStats.GetMilestones();

        return Ok(new DeckStatsDto()
                  {
                      DeckId = id, TotalUniqueWords = deckStats.TotalUniqueWords ?? 0, ComputedAt = deckStats.ComputedAt,
                      RSquared = deckStats.RSquared ?? 0,
                      Milestones = new Dictionary<string, int>
                                   {
                                       { "80%", milestones.TryGetValue(80, out var v80) ? v80 : 0 },
                                       { "85%", milestones.TryGetValue(85, out var v85) ? v85 : 0 },
                                       { "90%", milestones.TryGetValue(90, out var v90) ? v90 : 0 },
                                       { "95%", milestones.TryGetValue(95, out var v95) ? v95 : 0 },
                                       { "98%", milestones.TryGetValue(98, out var v98) ? v98 : 0 },
                                       { "99%", milestones.TryGetValue(99, out var v99) ? v99 : 0 }
                                   }
                  });
    }

    /// <summary>
    /// Get full coverage curve data for charting
    /// </summary>
    /// <param name="id">Deck ID</param>
    /// <param name="points">Number of data points (ignored if sampled data exists)</param>
    /// <returns>List of (rank, coverage) pairs - sampled at 1% intervals (0-99%), 0.1% intervals (99-100%)</returns>
    [HttpGet("{id}/coverage-curve")]
    [ResponseCache(Duration = 3600)]
    [SwaggerOperation(Summary = "Get full coverage curve for charting",
                      Description = "Returns sampled coverage data points for interactive visualisation (~108 points)")]
    [ProducesResponseType(typeof(List<CurveDatumDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<CurveDatumDto>>> GetCoverageCurve(int id, [FromQuery] int points = 50)
    {
        var deckStats = await context.DeckStats
                                     .AsNoTracking()
                                     .FirstOrDefaultAsync(ds => ds.DeckId == id);

        if (deckStats == null)
        {
            return NotFound(new { message = "Coverage statistics not yet computed for this deck" });
        }

        // If sampled data exists, 'points' parameter is ignored
        var curvePoints = deckStats.GenerateCurvePoints(points);

        return Ok(curvePoints.Select(p => new CurveDatumDto
                                          {
                                              Rank = p.rank,
                                              // Round to whole number before 99%, keep 2 decimals at 99%+
                                              Coverage = p.coverage < 99.0 ? Math.Round(p.coverage, 0) : Math.Round(p.coverage, 2)
                                          }).ToList());
    }

    [HttpGet("{id:int}/sentence-summary")]
    [Authorize]
    [JitenPlus(Feature = "sentence-stats")]
    [EnableRateLimiting("sentence-stats")]
    [SwaggerOperation(Summary = "Share of the deck's sentences the user can read",
                      Description = "Sentences by how many content words the user doesn't know: none, one, two, three or more.")]
    [ProducesResponseType(typeof(DeckSentenceStatsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeckSentenceStatsDto>> GetSentenceSummary(int id, [FromServices] ISentenceStatsService sentenceStats,
                                                                             [FromQuery] string? v = null)
    {
        var stats = await sentenceStats.GetStatsAsync(id, summaryOnly: true, KnownVersion(v));
        return stats == null ? NotFound() : Ok(stats);
    }

    [HttpGet("{id:int}/sentence-stats")]
    [Authorize]
    [JitenPlus(Feature = "sentence-stats")]
    [EnableRateLimiting("sentence-stats")]
    [SwaggerOperation(Summary = "Sentence comprehension statistics for the deck",
                      Description = "Distribution, progression across the work, the words that unlock the most sentences and a projection.")]
    [ProducesResponseType(typeof(DeckSentenceStatsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeckSentenceStatsDto>> GetSentenceStats(int id, [FromServices] ISentenceStatsService sentenceStats,
                                                                           [FromQuery] string? v = null)
    {
        var stats = await sentenceStats.GetStatsAsync(id, summaryOnly: false, KnownVersion(v));
        return stats == null ? NotFound() : Ok(stats);
    }

    [HttpGet("{id:int}/iplusone-sentences")]
    [Authorize]
    [JitenPlus(Feature = "sentence-stats")]
    [EnableRateLimiting("sentence-stats")]
    [SwaggerOperation(Summary = "The deck's example sentences with one unknown word",
                      Description = "Grouped by that word, the words standing alone in the most sentences first. Pages of 20.")]
    [ProducesResponseType(typeof(DeckIPlusOneSentencesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeckIPlusOneSentencesResponse>> GetIPlusOneSentences(int id, [FromServices] ISentenceStatsService sentenceStats,
                                                                                         [FromQuery] int offset = 0, [FromQuery] string? v = null)
    {
        var page = await sentenceStats.GetIPlusOneSentencesAsync(id, offset, KnownVersion(v));
        return page == null ? NotFound() : Ok(page);
    }

    /// <summary>Caps the client-supplied cache version so it can't grow cache keys without bound.</summary>
    private static string? KnownVersion(string? v) => v is { Length: > 0 and <= 32 } ? v : null;

    [HttpGet("{id}/coverage-journey")]
    [Authorize]
    [JitenPlus(Feature = "coverage-journey")]
    [EnableRateLimiting("journey")]
    [SwaggerOperation(Summary = "Get the user's coverage journey for a deck",
                      Description = "Coverage of this deck over time, derived from the dates the user first studied each word they know.")]
    [ProducesResponseType(typeof(JourneyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<JourneyDto>> GetCoverageJourney(int id, CancellationToken ct)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Unauthorized();

        var journey = await coverageJourneyService.GetDeckJourneyAsync(userId, id, ct);
        if (journey == null)
            return NotFound();

        return Ok(journey);
    }

    /// <summary>
    /// Returns detailed difficulty metrics for a deck (deciles, progression).
    /// </summary>
    [HttpGet("{id}/difficulty")]
    [ResponseCache(Duration = 3600)]
    [SwaggerOperation(Summary = "Get detailed difficulty metrics")]
    [ProducesResponseType(typeof(DeckDifficultyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeckDifficultyDto>> GetDeckDifficulty(int id)
    {
        var difficulty = await context.DeckDifficulties
                                      .AsNoTracking()
                                      .FirstOrDefaultAsync(dd => dd.DeckId == id);

        if (difficulty == null)
            return NotFound();

        // Stored values are on the raw model scale; clients get them on the same scale as the deck difficulty.
        decimal Shifted(decimal value) => AlgorithmAdjustmentCalculator.Apply(value, difficulty.AlgorithmAdjustment);

        return new DeckDifficultyDto
               {
                   Difficulty = Shifted(difficulty.Difficulty), Peak = Shifted(difficulty.Peak),
                   Deciles = difficulty.Deciles.ToDictionary(kvp => kvp.Key, kvp => Shifted(kvp.Value)),
                   Progression = difficulty.Progression.Select(p => new ProgressionSegmentDto
                                                                    {
                                                                        Segment = p.Segment, Difficulty = Shifted(p.Difficulty), Peak = Shifted(p.Peak),
                                                                        ChildStartOrder = p.ChildStartOrder, ChildEndOrder = p.ChildEndOrder
                                                                    }).ToList(),
                   LastUpdated = difficulty.LastUpdated,
                   DistinctVoterCount = difficulty.DistinctVoterCount,
                   UserAdjustment = difficulty.UserAdjustment,
                   AdjustmentConfidence = difficulty.AdjustmentConfidence
               };
    }

    private async Task<(List<DeckWord>? Words, IResult? Error)> ResolveDeckWords(
        int deckId, Deck deck,
        DeckDownloadType downloadType, DeckOrder order,
        int minFrequency, int maxFrequency,
        bool excludeMatureMasteredBlacklisted, bool excludeAllTrackedWords,
        float? targetPercentage,
        int? minOccurrences = null, int? maxOccurrences = null,
        bool startFromKnown = false, MediaType? frequencySource = null)
    {
        return await deckWordResolver.ResolveDeckWords(new DeckWordResolveRequest(
            DeckWordSource.ForDeck(deckId, deck.WordCount), downloadType, order,
            minFrequency, maxFrequency,
            excludeMatureMasteredBlacklisted, excludeAllTrackedWords,
            targetPercentage, minOccurrences, maxOccurrences,
            StartFromKnown: startFromKnown, BandSource: frequencySource,
            OrderSource: DeckWordResolveRequest.OrderFor(frequencySource)));
    }

    private const string LikeEscapeCharacter = "\\";

    /// <summary>
    /// Same difficulty expression the browse endpoint sorts by (override wins, community adjustment applied).
    /// Stays float: SQLite refuses decimal in ORDER BY, so a decimal key would break the integration suite.
    /// </summary>
    private static readonly Expression<Func<Deck, float>> SubdeckDifficultyKey =
        d => (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
             + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0);

    /// <summary>Video runtime when known, else speech time, else text length; siblings share a media type so the units agree within one list.</summary>
    private static readonly Expression<Func<Deck, long>> SubdeckLengthKey =
        d => d.RuntimeSeconds != null ? d.RuntimeSeconds.Value : (d.SpeechDuration > 0 ? d.SpeechDuration / 1000 : d.CharacterCount);

    private static readonly Expression<Func<Deck, double>> SubdeckSpeechSpeedKey =
        d => d.SpeechDuration > 0 ? d.SpeechMoraCount / (d.SpeechDuration / 60000.0) : 0;

    /// <summary>A query that is just a number, optionally wrapped in an episode/volume marker ("5", "ep5", "第5話").</summary>
    private static readonly Regex SubdeckNumberQuery =
        new(@"^\s*(?:ep\.?|episode|#|第|vol\.?|volume|no\.?|ch\.?|chapter|part)?\s*(\d{1,5})\s*(?:話|巻|章|話目|回)?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Subdeck ids matching a title query, best match first
    /// </summary>
    private async Task<List<int>> SearchSubdeckIds(int parentId, string filter)
    {
        var ordered = new List<int>();

        var numberMatch = SubdeckNumberQuery.Match(filter);
        if (numberMatch.Success && int.TryParse(numberMatch.Groups[1].Value, out var number))
        {
            var children = await context.Decks.AsNoTracking()
                                         .Where(d => d.ParentDeckId == parentId)
                                         .OrderBy(d => d.DeckOrder).ThenBy(d => d.DeckId)
                                         .Select(d => new { d.DeckId, d.DeckOrder, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle })
                                         .ToListAsync();
            var exactNumber = new Regex($@"(?<![0-9０-９]){number}(?![0-9０-９])|(?<![0-9０-９]){number.ToString().ToFullWidthDigits()}(?![0-9０-９])");
            ordered.AddRange(children.Where(c => exactNumber.IsMatch(c.OriginalTitle)
                                                 || (c.RomajiTitle != null && exactNumber.IsMatch(c.RomajiTitle))
                                                 || (c.EnglishTitle != null && exactNumber.IsMatch(c.EnglishTitle)))
                                     .Select(c => c.DeckId));
            ordered.AddRange(children.Where(c => c.DeckOrder == number).Select(c => c.DeckId));
        }

        var kanaVariants = new List<string>();
        if (WanaKana.IsRomaji(filter))
        {
            var hiragana = JapaneseTextHelper.ToHiragana(filter);
            if (hiragana != filter) kanaVariants.Add(hiragana);
            var katakana = JapaneseTextHelper.ToKatakana(filter);
            if (katakana != filter && katakana != hiragana) kanaVariants.Add(katakana);
        }

        if (context.Database.IsNpgsql())
        {
            var romajiFilter = TextNormalizationHelper.ContainsRomaji(filter) ? TextNormalizationHelper.NormaliseRomaji(filter) : filter;
            var hasRomajiVariant = romajiFilter != filter.ToLowerInvariant();
            var filterNoSpaces = filter.Replace(" ", "");
            var romajiFilterNoSpaces = romajiFilter.Replace(" ", "");
            var queryLength = filter.Length;
            var kana1 = kanaVariants.ElementAtOrDefault(0) ?? "";
            var kana2 = kanaVariants.ElementAtOrDefault(1) ?? "";
            var hasKana = kanaVariants.Count > 0;

            FormattableString sql = $$"""
                                      WITH exact_matches AS (
                                          SELECT DISTINCT dt."DeckId", 0 AS match_priority, 100.0 AS score, LENGTH(dt."Title") AS title_length
                                          FROM jiten."DeckTitles" dt
                                          JOIN jiten."Decks" d ON d."DeckId" = dt."DeckId"
                                          WHERE d."ParentDeckId" = {{parentId}}
                                            AND (LOWER(dt."Title") = LOWER({{filter}})
                                                 OR LOWER(dt."TitleNoSpaces") = LOWER({{filterNoSpaces}})
                                                 OR ({{hasRomajiVariant}} AND (LOWER(dt."Title") = {{romajiFilter}} OR LOWER(dt."TitleNoSpaces") = {{romajiFilterNoSpaces}}))
                                                 OR ({{hasKana}} AND dt."Title" IN ({{kana1}}, {{kana2}})))
                                      ),
                                      fuzzy_matches AS (
                                          SELECT dt."DeckId", 1 AS match_priority, pgroonga_score(dt.tableoid, dt.ctid) AS score, LENGTH(dt."Title") AS title_length
                                          FROM jiten."DeckTitles" dt
                                          JOIN jiten."Decks" d ON d."DeckId" = dt."DeckId"
                                          WHERE d."ParentDeckId" = {{parentId}}
                                            AND (dt."Title" &@~ pgroonga_query_escape({{filter}})
                                                 OR dt."TitleNoSpaces" &@~ pgroonga_query_escape({{filterNoSpaces}})
                                                 OR ({{hasRomajiVariant}} AND (dt."Title" &@~ pgroonga_query_escape({{romajiFilter}}) OR dt."TitleNoSpaces" &@~ pgroonga_query_escape({{romajiFilterNoSpaces}})))
                                                 OR ({{hasKana}} AND (dt."Title" &@~ pgroonga_query_escape({{kana1}}) OR dt."Title" &@~ pgroonga_query_escape({{kana2}}))))
                                            AND dt."DeckId" NOT IN (SELECT "DeckId" FROM exact_matches)
                                      ),
                                      ranked AS (
                                          SELECT "DeckId",
                                                 MIN(match_priority) AS best_match,
                                                 MAX(score) AS best_score,
                                                 {{queryLength}}::float / NULLIF(MIN(title_length), 0)::float AS length_ratio
                                          FROM (SELECT * FROM exact_matches UNION ALL SELECT * FROM fuzzy_matches) m
                                          GROUP BY "DeckId"
                                      )
                                      SELECT r."DeckId"
                                      FROM ranked r
                                      JOIN jiten."Decks" d ON d."DeckId" = r."DeckId"
                                      ORDER BY r.best_match ASC, r.best_score DESC, r.length_ratio DESC, d."DeckOrder" ASC
                                      """;
            ordered.AddRange(await context.Database.SqlQuery<int>(sql).ToListAsync());
        }

        // lower() + LIKE rather than ILIKE: the integration suite runs on SQLite, which has no ILIKE.
        var patterns = kanaVariants.Prepend(filter).Select(v => $"%{EscapeLikeWildcards(v.ToLower())}%").ToList();
        var p0 = patterns[0];
        var p1 = patterns.ElementAtOrDefault(1) ?? p0;
        var p2 = patterns.ElementAtOrDefault(2) ?? p0;
        ordered.AddRange(await context.Decks.AsNoTracking()
                                      .Where(d => d.ParentDeckId == parentId)
                                      .Where(d => EF.Functions.Like(d.OriginalTitle.ToLower(), p0, LikeEscapeCharacter)
                                                  || EF.Functions.Like(d.OriginalTitle.ToLower(), p1, LikeEscapeCharacter)
                                                  || EF.Functions.Like(d.OriginalTitle.ToLower(), p2, LikeEscapeCharacter)
                                                  || (d.RomajiTitle != null && EF.Functions.Like(d.RomajiTitle.ToLower(), p0, LikeEscapeCharacter))
                                                  || (d.EnglishTitle != null && EF.Functions.Like(d.EnglishTitle.ToLower(), p0, LikeEscapeCharacter)))
                                      .OrderBy(d => d.DeckOrder)
                                      .Select(d => d.DeckId)
                                      .ToListAsync());

        return ordered.Distinct().ToList();
    }

    /// <summary>Neutralises user-supplied LIKE wildcards so a term of "%" matches literally instead of everything.</summary>
    private static string EscapeLikeWildcards(string term)
    {
        return term.Replace(LikeEscapeCharacter, LikeEscapeCharacter + LikeEscapeCharacter)
                   .Replace("%", LikeEscapeCharacter + "%")
                   .Replace("_", LikeEscapeCharacter + "_");
    }

    private async Task<List<int>> LevenshteinDeckIdsFallback(string filter, string filterNoSpaces)
    {
        var maxDist = MediaTitleSearchService.GetLevenshteinMaxDistance(filter);

        FormattableString sql = $$"""
                                  SELECT DISTINCT ON (dt."DeckId") dt."DeckId"
                                  FROM jiten."DeckTitles" dt
                                  JOIN jiten."Decks" d ON dt."DeckId" = d."DeckId"
                                  WHERE d."ParentDeckId" IS NULL
                                    AND (levenshtein(LEFT(LOWER(dt."Title"), 255), LEFT(LOWER({{filter}}), 255)) <= {{maxDist}}
                                      OR levenshtein(LEFT(LOWER(dt."TitleNoSpaces"), 255), LEFT(LOWER({{filterNoSpaces}}), 255)) <= {{maxDist}})
                                  ORDER BY dt."DeckId",
                                           LEAST(
                                               levenshtein(LEFT(LOWER(dt."Title"), 255), LEFT(LOWER({{filter}}), 255)),
                                               levenshtein(LEFT(LOWER(dt."TitleNoSpaces"), 255), LEFT(LOWER({{filterNoSpaces}}), 255))
                                           ) ASC,
                                           LENGTH(dt."Title") ASC
                                  """;

        return await context.Database.SqlQuery<int>(sql).ToListAsync();
    }
}

/// <summary>Minimal projection of a top-level deck for sitemap generation.</summary>
public record MediaDeckSitemapEntry(int Id, DateTimeOffset LastUpdate, string CoverName);

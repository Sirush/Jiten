using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Enums;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

public partial class SrsController
{
    private static readonly FsrsState[] HeldKanjiStates = [FsrsState.Mastered, FsrsState.Blacklisted, FsrsState.Suspended];

    [HttpGet("kanji/cards")]
    [SwaggerOperation(Summary = "List the user's kanji cards",
                      Description = "Paged list of kanji cards. Filter by stateFilter, dateType with dateFrom and dateTo, minLapses and maxLapses. Sort by due, lastReview, stability, difficulty, lapses, created, state or character.")]
    [ProducesResponseType(typeof(PaginatedResponse<List<KanjiCardListItemDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> GetKanjiCards([FromQuery] KanjiCardListRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var validationError = CardQueryFilter.Of(request).Validate();
        if (validationError != null) return Results.BadRequest(validationError);

        var query = await BuildKanjiCardQuery(userId, request);
        if (!string.IsNullOrWhiteSpace(request.Search))
            query = await ApplyKanjiCardSearch(userId, query, request.Search.Trim());
        var ordered = OrderKanjiCards(query, request.SortBy, request.SortOrder == SortOrder.Descending);
        if (ordered == null) return Results.BadRequest($"Invalid sort field: {request.SortBy}");

        var totalCount = await query.CountAsync();
        var limit = Math.Clamp(request.Limit, 1, 100);
        var offset = Math.Max(0, request.Offset);

        var rows = await LoadKanjiCardRows(userId, ordered.Skip(offset).Take(limit));
        return Results.Ok(new PaginatedResponse<List<KanjiCardListItemDto>>(rows, totalCount, limit, offset));
    }

    [HttpPost("kanji/mass-action/preview")]
    [SwaggerOperation(Summary = "Preview kanji mass action",
                      Description = "Returns count and paginated list of kanji cards matching the filters.")]
    [ProducesResponseType(typeof(PaginatedResponse<List<KanjiCardListItemDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> KanjiMassActionPreview(KanjiMassActionRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var validationError = ValidateMassAction(request, allowDelete: false, previewOnly: true);
        if (validationError != null) return Results.BadRequest(validationError);

        var query = await BuildMassActionQuery(userId, request, CardType.Kanji);
        var totalCount = await query.CountAsync();

        var limit = Math.Clamp(request.Limit, 1, 100);
        var offset = Math.Max(0, request.Offset);

        var rows = await LoadKanjiCardRows(userId, query.OrderBy(c => c.Due).ThenBy(c => c.CardId).Skip(offset).Take(limit));
        return Results.Ok(new PaginatedResponse<List<KanjiCardListItemDto>>(rows, totalCount, limit, offset));
    }

    [HttpPost("kanji/mass-action/execute")]
    [SwaggerOperation(Summary = "Execute kanji mass action",
                      Description = "Applies change-state, push-due, reset-schedule, restore-state or clear-lapses to all matching kanji cards.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> KanjiMassActionExecute(KanjiMassActionRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var validationError = ValidateMassAction(request, allowDelete: false, previewOnly: false);
        if (validationError != null) return Results.BadRequest(validationError);

        var query = await BuildMassActionQuery(userId, request, CardType.Kanji);
        var affected = await ApplyMassAction(userId, query, request.Action, request.TargetState, request.PushDays, request.StaggerBatchSize);
        if (affected == null) return Results.BadRequest($"Invalid action: {request.Action}");

        await cardChanges.Committed(userId, CardType.Kanji);

        logger.LogInformation("User executed kanji mass action: Action={Action}, AffectedCount={Count}", request.Action, affected);
        return Results.Json(new { success = true, affectedCount = affected });
    }

    [HttpPost("kanji/set-state-bulk")]
    [SwaggerOperation(Summary = "Set kanji state for multiple characters",
                      Description = "Applies one state action (neverForget, blacklist or suspend, -add or -remove, reset-schedule or clear-lapses) to a list of kanji. Characters missing from the kanji dictionary are skipped.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IResult> SetKanjiStateBulk(BulkSetKanjiStateRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (request.Characters.Count == 0)
            return Results.BadRequest("No kanji specified.");
        if (request.Characters.Count > 10000)
            return Results.BadRequest("Too many kanji in one request (max 10000).");
        if (request.Characters.Any(c => !KanjiCharacters.IsSingle(c)))
            return InvalidKanji();

        var characters = request.Characters.Distinct(StringComparer.Ordinal).ToList();
        var cards = await userContext.KanjiCards
                                     .Where(c => c.UserId == userId && characters.Contains(c.KanjiCharacter!))
                                     .ToListAsync();

        var skippedUnknown = 0;
        var addable = characters;
        if (IsHoldAdd(request.State))
        {
            var known = await kanjiDeckResolver.Describe(characters);
            var owned = cards.Select(c => c.KanjiCharacter!).ToHashSet(StringComparer.Ordinal);
            skippedUnknown = characters.Count(c => !owned.Contains(c) && !known.ContainsKey(c));
            addable = characters.Where(known.ContainsKey).ToList();
        }

        var affected = await ApplyKanjiHold(userId, cards, addable, request.State, CardSource.MassAction)
                       ?? ApplyBulkScheduleEdit(cards, request.State);
        if (affected == null)
            return Results.BadRequest($"Invalid state: {request.State}");

        if (await SaveKanjiStateChange(userId, "Some of these kanji were just changed by another request. Duplicate ignored.") is { } conflict)
            return conflict;

        logger.LogInformation("User bulk set kanji state: State={State}, Requested={Requested}, Affected={Affected}, SkippedUnknown={Skipped}",
                              request.State, characters.Count, affected, skippedUnknown);
        return Results.Json(new { success = true, affectedCount = affected, skippedUnknown });
    }

    private static bool IsHoldAdd(string state) => state is "neverForget-add" or "blacklist-add" or "suspend-add";

    /// <summary>Applies a neverForget, blacklist or suspend action (-add or -remove) to these cards, creating cards for the <paramref name="addable"/> kanji without one; null for any other state.</summary>
    private async Task<int?> ApplyKanjiHold(string userId, IReadOnlyCollection<FsrsCard> cards, IEnumerable<string> addable, string state,
                                            CardSource source)
    {
        switch (state)
        {
            case "neverForget-add" or "blacklist-add" or "suspend-add":
            {
                var (changed, created) = HoldCards(userId, cards, addable.Select(CardKey.ForKanji), HeldStateOf(state), source);
                userContext.FsrsCards.AddRange(created);
                return changed + created.Count;
            }

            case "neverForget-remove" or "blacklist-remove" or "suspend-remove":
                return await ReleaseHeldCards(cards, HeldStateOf(state));

            default:
                return null;
        }
    }

    /// <summary>Saves a kanji state change; a conflict response when a concurrent request created the same card first.</summary>
    private async Task<IResult?> SaveKanjiStateChange(string userId, string conflictMessage)
    {
        try
        {
            await userContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return Results.Conflict(new { error_message = conflictMessage });
        }

        await cardChanges.Committed(userId, CardType.Kanji);
        return null;
    }

    private Task<IQueryable<FsrsCard>> BuildKanjiCardQuery(string userId, CardFilter filter)
        => FilterCards(userContext.KanjiCards.Where(c => c.UserId == userId), userId, CardQueryFilter.Of(filter));

    private async Task<IQueryable<FsrsCard>> ApplyKanjiCardSearch(string userId, IQueryable<FsrsCard> query, string search)
    {
        var typed = KanjiCharacters.In(search).ToList();
        if (typed.Count > 0)
            return query.Where(c => typed.Contains(c.KanjiCharacter!));

        var carded = await query.Select(c => c.KanjiCharacter!).ToListAsync();
        var matched = await kanjiDeckResolver.MatchText(carded, search, userId);
        return query.Where(c => matched.Contains(c.KanjiCharacter!));
    }

    private static IOrderedQueryable<FsrsCard>? OrderKanjiCards(IQueryable<FsrsCard> query, string sortBy, bool descending)
    {
        var ordered = sortBy switch
        {
            "due" => descending ? query.OrderByDescending(c => c.Due) : query.OrderBy(c => c.Due),
            "lastReview" => descending ? query.OrderByDescending(c => c.LastReview) : query.OrderBy(c => c.LastReview),
            "stability" => descending ? query.OrderByDescending(c => c.Stability) : query.OrderBy(c => c.Stability),
            "difficulty" => descending ? query.OrderByDescending(c => c.Difficulty) : query.OrderBy(c => c.Difficulty),
            "lapses" => descending ? query.OrderByDescending(c => c.Lapses) : query.OrderBy(c => c.Lapses),
            "created" => descending ? query.OrderByDescending(c => c.CreatedAt) : query.OrderBy(c => c.CreatedAt),
            "state" => descending ? query.OrderByDescending(c => c.State) : query.OrderBy(c => c.State),
            "character" => descending ? query.OrderByDescending(c => c.KanjiCharacter) : query.OrderBy(c => c.KanjiCharacter),
            _ => null
        };

        return ordered?.ThenBy(c => c.CardId);
    }

    private async Task<List<KanjiCardListItemDto>> LoadKanjiCardRows(string userId, IQueryable<FsrsCard> pageQuery)
    {
        var cards = await pageQuery.Select(c => new
                                    {
                                        c.CardId, Character = c.KanjiCharacter!, c.State, c.Stability, c.Difficulty, c.StabilityFast, c.Due,
                                        c.LastReview, c.Lapses, c.CreatedAt
                                    })
                                   .ToListAsync();
        if (cards.Count == 0)
            return [];

        var scheduler = await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, CardType.Kanji, enableFuzzing: false);
        var kanjiByCharacter = await kanjiDeckResolver.Describe(cards.Select(c => c.Character));

        return cards.Select(c =>
        {
            var memory = new FsrsCard
                         {
                             State = c.State, Stability = c.Stability, Difficulty = c.Difficulty, StabilityFast = c.StabilityFast,
                             LastReview = c.LastReview, Due = c.Due
                         };
            kanjiByCharacter.TryGetValue(c.Character, out var kanji);

            return new KanjiCardListItemDto
                   {
                       CardId = c.CardId, Character = c.Character, State = c.State, Due = c.Due, LastReview = c.LastReview,
                       Stability = DoubleExtensions.FiniteOrNull(c.Stability != null ? scheduler.GetStabilityDays(memory) : null),
                       Difficulty = c.Difficulty.FiniteOrNull(), Lapses = c.Lapses, CreatedAt = c.CreatedAt,
                       Meanings = kanji?.RowMeanings ?? [], Grade = kanji?.Grade, JlptLevel = kanji?.JlptLevel
                   };
        }).ToList();
    }
}

using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

public partial class SrsController
{
    [HttpPost("kanji/review")]
    [EnableRateLimiting("srs")]
    [SwaggerOperation(Summary = "Review a kanji card",
                      Description = "Rates a kanji with the kanji FSRS parameters. The first review of a kanji without a card creates the card, as a word review does.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IResult> ReviewKanji(KanjiReviewRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!KanjiCharacters.IsSingle(request.Character)) return InvalidKanji();

        return await ClaimAndReview(userId, CardKey.ForKanji(request.Character), request.Rating, request.ReviewDuration,
                                    request.SessionId, request.ClientRequestId);
    }

    [HttpPost("kanji/undo-review")]
    [EnableRateLimiting("srs")]
    [SwaggerOperation(Summary = "Undo the last review of a kanji card",
                      Description = "Removes the most recent review and replays the rest. A card left without reviews is deleted.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IResult> UndoKanjiReview(KanjiCardRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!KanjiCharacters.IsSingle(request.Character)) return InvalidKanji();

        var key = CardKey.ForKanji(request.Character);
        if (!debounceService.TryAcquire("undo", userId, key))
            return DebouncedResponse("srs-debounce-undo");

        var (response, _) = await UndoLastReview(userId, key);
        logger.LogInformation("User undid kanji review: Kanji={Kanji}", request.Character);
        return response;
    }

    [HttpPost("kanji/set-state")]
    [EnableRateLimiting("srs")]
    [SwaggerOperation(Summary = "Set the state of a kanji card",
                      Description = "Applies a quick action to a kanji card: neverForget, blacklist or suspend (-add or -remove), forget-add, bury-add, bury-remove, reset-schedule or clear-lapses. Forgetting archives the card with its review history and removes it; the history comes back only through the kanji archive restore. Releasing a card that has no reviews deletes it.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IResult> SetKanjiState(SetKanjiStateRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!KanjiCharacters.IsSingle(request.Character)) return InvalidKanji();

        if (!debounceService.TryAcquire("state", userId, CardKey.ForKanji(request.Character)))
            return DebouncedResponse("srs-debounce-state");

        var card = await userContext.KanjiCards.FirstOrDefaultAsync(c => c.UserId == userId && c.KanjiCharacter == request.Character);
        if (card == null && IsHoldAdd(request.State) && !(await kanjiDeckResolver.Describe([request.Character])).ContainsKey(request.Character))
            return Results.NotFound("Kanji not found");

        if (await ApplyKanjiHold(userId, card is null ? [] : [card], [request.Character], request.State, CardSource.ManualSingle) == null
            && !await ApplyCommonCardAction(userId, card, request.State, request.RestoreDue))
            return Results.BadRequest($"Invalid state: {request.State}");

        if (await SaveKanjiStateChange(userId, "This kanji's state was just changed by another request. Duplicate ignored.") is { } conflict)
            return conflict;

        logger.LogInformation("User set kanji card state: Kanji={Kanji}, State={State}", request.Character, request.State);
        return Results.Json(new { success = true });
    }

    [HttpGet("kanji/review-history/{character}")]
    [SwaggerOperation(Summary = "Get review history for a kanji card")]
    [ProducesResponseType(typeof(ReviewHistoryDto), StatusCodes.Status200OK)]
    public async Task<IResult> GetKanjiReviewHistory(string character)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!KanjiCharacters.IsSingle(character)) return InvalidKanji();

        return Results.Ok(await ReviewHistoryOf(userId, CardKey.ForKanji(character)));
    }

    [HttpGet("kanji/state/{character}")]
    [SwaggerOperation(Summary = "Get the state of a kanji card",
                      Description = "Returns the user's card for the kanji without its review history; card is null when the kanji has no card.")]
    [ProducesResponseType(typeof(KanjiCardStateDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> GetKanjiCardState(string character)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!KanjiCharacters.IsSingle(character)) return InvalidKanji();

        return Results.Ok(new KanjiCardStateDto { Card = await LoadKanjiCardState(userId, character) });
    }

    private async Task<CardStateDto?> LoadKanjiCardState(string userId, string character)
    {
        var card = await CardQuery(userId, CardKey.ForKanji(character)).AsNoTracking().FirstOrDefaultAsync();
        if (card == null)
            return null;

        return ToCardState(card, await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, CardType.Kanji, enableFuzzing: false));
    }

    private async Task<IResult> GetRecentKanjiReviews(string userId, int offset, int limit)
    {
        var query = userContext.ReviewLogsOf(CardType.Kanji)
                               .AsNoTracking()
                               .Where(l => l.Card.UserId == userId);

        var totalCount = await query.CountAsync();
        var reviews = await query.OrderByDescending(l => l.ReviewDateTime)
                                 .ThenByDescending(l => l.ReviewLogId)
                                 .Skip(offset)
                                 .Take(limit)
                                 .Select(l => new RecentKanjiReviewDto
                                 {
                                     Character = l.Card.KanjiCharacter!,
                                     Rating = (int)l.Rating,
                                     ReviewDateTime = l.ReviewDateTime,
                                     ReviewDuration = l.ReviewDuration,
                                     CardState = (int)l.Card.State
                                 })
                                 .ToListAsync();

        return Results.Ok(new PaginatedResponse<List<RecentKanjiReviewDto>>(reviews, totalCount, limit, offset));
    }

    private static IResult InvalidKanji() => Results.BadRequest(KanjiCharacters.SingleRequiredError);
}

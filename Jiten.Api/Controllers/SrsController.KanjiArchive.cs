using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core.Data.FSRS;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

public partial class SrsController
{
    private const int MaxBulkKanjiRestore = 2000;

    [HttpGet("kanji/archive")]
    [SwaggerOperation(Summary = "List removed kanji cards",
                      Description = "Kanji cards removed from the collection, newest first, with the review history kept for each.")]
    [ProducesResponseType(typeof(PaginatedResponse<List<ArchivedKanjiCardDto>>), StatusCodes.Status200OK)]
    public async Task<IResult> GetArchivedKanjiCards(
        [FromQuery] CardArchiveReason? reason = null,
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 50)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 200);

        var (totalItems, rows) = await userContext.KanjiCardArchives.AsNoTracking()
                                                  .Where(a => a.UserId == userId)
                                                  .WithReason(reason)
                                                  .PageAsync(offset, limit, a => new
                                                                                 {
                                                                                     Character = a.KanjiCharacter!, a.ArchivedAt, a.Reason, a.State,
                                                                                     a.ReviewCount, a.FirstReview, a.LastReview, a.Lapses,
                                                                                     a.HistoryTruncated
                                                                                 });

        var kanji = await kanjiDeckResolver.Describe(rows.Select(r => r.Character));
        var items = rows.Select(r => new ArchivedKanjiCardDto
                                     {
                                         Character = r.Character,
                                         Meanings = kanji.TryGetValue(r.Character, out var summary) ? summary.Meanings.ToList() : [],
                                         ArchivedAt = r.ArchivedAt,
                                         Reason = r.Reason,
                                         State = r.State,
                                         ReviewCount = r.ReviewCount,
                                         FirstReview = r.FirstReview,
                                         LastReview = r.LastReview,
                                         Lapses = r.Lapses,
                                         HistoryTruncated = r.HistoryTruncated
                                     }).ToList();

        return Results.Ok(new PaginatedResponse<List<ArchivedKanjiCardDto>>(items, totalItems, limit, offset));
    }

    [HttpPost("kanji/archive/restore")]
    [SwaggerOperation(Summary = "Restore removed kanji cards",
                      Description = "Puts archived kanji cards and their review history back.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IResult> RestoreArchivedKanjiCards([FromBody] RestoreArchivedKanjiRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        List<string> characters;
        var remaining = 0;

        if (request.All)
        {
            (characters, remaining) = await userContext.KanjiCardArchives.AsNoTracking()
                                                       .Where(a => a.UserId == userId)
                                                       .WithReason(request.Reason)
                                                       .TakeForRestoreAsync(MaxBulkKanjiRestore, a => a.KanjiCharacter!);
        }
        else
        {
            if (request.Characters.Count == 0)
                return Results.BadRequest("No kanji provided");
            if (request.Characters.Count > MaxBulkKanjiRestore)
                return Results.BadRequest($"Too many kanji in one request (max {MaxBulkKanjiRestore}).");
            if (!request.Characters.All(KanjiCharacters.IsSingle))
                return InvalidKanji();

            characters = request.Characters;
        }

        if (characters.Count == 0)
            return Results.Ok(new { restored = 0, skipped = 0, remaining = 0, results = Array.Empty<KanjiRestoreOutcome>() });

        var outcomes = await CardRestoreService.RestoreKanjiAsync(userContext, kanjiDeckResolver, userId, characters);

        var restored = outcomes.Count(o => o.Restored);
        if (restored > 0)
        {
            try
            {
                await userContext.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation())
            {
                return Results.Conflict(new { error_message = "These kanji were just changed by another request. Duplicate ignored." });
            }

            await MarkReviewRollupDirty(userId);
            await cardChanges.Committed(userId, CardType.Kanji);
        }

        logger.LogInformation("User restored archived kanji cards: Restored={Restored}, Requested={Requested}", restored, characters.Count);

        return Results.Ok(new
                          {
                              restored,
                              skipped = outcomes.Count - restored,
                              remaining,
                              results = outcomes
                          });
    }

    [HttpDelete("kanji/archive")]
    [SwaggerOperation(Summary = "Permanently forget removed kanji cards",
                      Description = "Drops archived kanji entries for good. With no kanji listed, drops every one, optionally narrowed by reason.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> ForgetArchivedKanjiCards([FromBody] ForgetArchivedKanjiRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var query = userContext.KanjiCardArchives.Where(a => a.UserId == userId).WithReason(request.Reason);

        if (request.Characters.Count > 0)
        {
            if (!request.Characters.All(KanjiCharacters.IsSingle))
                return InvalidKanji();

            var characters = request.Characters.Distinct().ToList();
            query = query.Where(a => characters.Contains(a.KanjiCharacter!));
        }

        var removed = await query.ExecuteDeleteAsync();

        if (removed > 0)
        {
            await MarkReviewRollupDirty(userId);
            await cardChanges.Committed(userId, CardType.Kanji);
        }

        logger.LogInformation("User forgot archived kanji cards: Removed={Removed}, Reason={Reason}", removed, request.Reason);

        return Results.Ok(new { removed });
    }
}

using System.Globalization;
using System.Text.Json;
using Hangfire;
using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Api.Jobs;
using Jiten.Api.Services;
using Jiten.Api.Telemetry;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

[ApiController]
[Route("api/srs")]
[Authorize]
public partial class SrsController(
    JitenDbContext context,
    UserDbContext userContext,
    ICurrentUserService currentUserService,
    ISrsDebounceService debounceService,
    IStudySessionService sessionService,
    IWordFormSiblingCache wordFormCache,
    SrsRecomputeJob recomputeJob,
    IStudyDeckReviewScope studyDeckReviewScope,
    IFrequencySourceResolver frequencySource,
    IBackgroundJobClient backgroundJobs,
    ICardBatchService cardBatches,
    ICardChangeNotifier cardChanges,
    IKanjiDeckResolver kanjiDeckResolver,
    ILogger<SrsController> logger) : ControllerBase
{
    [HttpPost("undo-review")]
    [EnableRateLimiting("srs")]
    [SwaggerOperation(Summary = "Undo the last review for a card",
                      Description = "Removes the most recent review log and reconstructs the card state by replaying remaining reviews.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IResult> UndoReview(UndoReviewRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var key = CardKey.ForWord(request.WordId, request.ReadingIndex);
        if (!debounceService.TryAcquire("undo", userId, key))
            return DebouncedResponse("srs-debounce-undo");

        var (response, cardDeleted) = await UndoLastReview(userId, key);
        if (cardDeleted != null)
            logger.LogInformation("User undid SRS review: WordId={WordId}, ReadingIndex={ReadingIndex}, CardDeleted={CardDeleted}",
                                  request.WordId, request.ReadingIndex, cardDeleted);
        return response;
    }

    /// <summary>A card left without reviews is deleted, since its first review created it.</summary>
    private async Task<(IResult Response, bool? CardDeleted)> UndoLastReview(string userId, CardKey key)
    {
        var cardType = key.Type;
        await using var transaction = await userContext.Database.BeginTransactionAsync();

        var card = await CardQuery(userId, key)
            .Include(c => c.ReviewLogs)
            .FirstOrDefaultAsync();

        if (card == null)
            return (Results.NotFound("Card not found"), null);

        var lastLog = card.ReviewLogs
            .OrderByDescending(l => l.ReviewDateTime)
            .FirstOrDefault();

        if (lastLog == null)
            return (Results.BadRequest("No review to undo"), null);

        userContext.FsrsReviewLogs.Remove(lastLog);

        var remainingLogs = card.ReviewLogs
            .Where(l => l.ReviewLogId != lastLog.ReviewLogId)
            .OrderBy(l => l.ReviewDateTime)
            .ToList();

        var cardDeleted = false;

        var undoSettings = await LoadUserSettings(userId);
        var parameterBlock = await FsrsSettingsHelper.ParameterBlockFor(userContext, userId, cardType, undoSettings);

        var keepTerminalState = IsSetAfterLastReview(card.State);

        if (remainingLogs.Count == 0 && !keepTerminalState)
        {
            // Not archived: undoing the only review leaves no history to keep, and the card itself was
            // created by that review.
            userContext.FsrsCards.Remove(card);
            cardDeleted = true;
        }
        else if (remainingLogs.Count > 0)
        {
            var scheduler = FsrsSettingsHelper.CreateScheduler(undoSettings, parameterBlock, enableFuzzing: false);

            FsrsReplay.Recompute(card, remainingLogs, scheduler, scheduler, preserveTerminalState: keepTerminalState);
        }

        // Undo is the one erasure at the granularity where erasing an activity record is meaningful: it takes
        // back a mis-click seconds old. Card deletion, by contrast, never decrements the rollup.
        await ReviewRollupHelper.ApplyDeltaAsync(
            userContext, userId,
            ReviewRollupHelper.LocalDateOf(DateTime.SpecifyKind(lastLog.ReviewDateTime, DateTimeKind.Utc),
                                           ResolveTimeZone(GetStudySettings(undoSettings).Timezone)),
            cardType,
            reviewDelta: -1,
            correctDelta: lastLog.Rating != FsrsRating.Again ? -1 : 0,
            newCardDelta: remainingLogs.Count == 0 ? -1 : 0,
            durationDeltaMs: -(lastLog.ReviewDuration ?? 0));

        await cardChanges.MarkPending(userId, cardType);
        await userContext.SaveChangesAsync();
        await transaction.CommitAsync();
        await cardChanges.Committed(userId, cardType);

        return (Results.Json(new { success = true, cardDeleted }), cardDeleted);
    }

    /// <summary>
    /// Rate (review) a word using the FSRS scheduler.
    /// </summary>
    /// <param name="request">A request containing the word to review and a rating</param>
    /// <returns>Status.</returns>
    [HttpPost("review")]
    [EnableRateLimiting("srs")]
    [SwaggerOperation(Summary = "Review a FSRS card",
                      Description = "Rate (review) a word using the FSRS scheduler.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IResult> Review(SrsReviewRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        return await ClaimAndReview(userId, CardKey.ForWord(request.WordId, request.ReadingIndex), request.Rating, request.ReviewDuration,
                                    request.SessionId, request.ClientRequestId);
    }

    /// <summary>Idempotency and duplicate handling shared by every single-card review endpoint.</summary>
    private async Task<IResult> ClaimAndReview(string userId, CardKey key, FsrsRating rating, int? reviewDuration, string? sessionId,
                                               string? clientRequestId)
    {
        var subject = key.Type switch
        {
            CardType.Word => "word",
            CardType.Kanji => "kanji",
            _ => throw new ArgumentOutOfRangeException(nameof(key), key.Type, "Unknown card type.")
        };
        if (!Enum.IsDefined(rating))
            return Results.BadRequest($"Invalid rating: {(int)rating}. Must be 1 (Again), 2 (Hard), 3 (Good), or 4 (Easy).");

        if (!string.IsNullOrEmpty(sessionId) && !await sessionService.ValidateSession(sessionId, userId))
            return Results.Unauthorized();

        var hasIdempotency = !string.IsNullOrEmpty(clientRequestId);
        var idempotencyScope = !string.IsNullOrEmpty(sessionId) ? sessionId : $"user:{userId}";

        if (hasIdempotency)
        {
            var claim = await sessionService.TryClaimReview(idempotencyScope, clientRequestId!);
            if (claim.Status == ReviewClaimStatus.Completed)
                return Results.Content(claim.ResultJson!, "application/json");
            if (claim.Status == ReviewClaimStatus.InFlight)
                return DuplicateInFlight();
        }
        else if (!debounceService.TryAcquire("review", userId, key))
        {
            return DuplicateJustRecorded(subject);
        }

        try
        {
            return await ReviewInTransaction(userId, key, rating, reviewDuration, hasIdempotency, idempotencyScope, clientRequestId);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            if (hasIdempotency) await sessionService.ReleaseReviewClaim(idempotencyScope, clientRequestId!);
            return DuplicateJustRecorded(subject);
        }
        catch
        {
            if (hasIdempotency) await sessionService.ReleaseReviewClaim(idempotencyScope, clientRequestId!);
            throw;
        }
    }

    /// <summary>Each card's most recent rating, which <see cref="FsrsReplay.IsLapse"/> needs to tell a lapse from a repeat Again.</summary>
    private async Task<Dictionary<long, FsrsRating>> LastRatings(IReadOnlyCollection<long> cardIds)
    {
        if (cardIds.Count == 0)
            return [];

        return await userContext.FsrsReviewLogs
                                .Where(l => cardIds.Contains(l.CardId) && l.Rating >= FsrsRating.Again && l.Rating <= FsrsRating.Easy)
                                .GroupBy(l => l.CardId)
                                .Select(g => new
                                {
                                    CardId = g.Key,
                                    Rating = g.OrderByDescending(l => l.ReviewDateTime).ThenByDescending(l => l.ReviewLogId)
                                              .Select(l => l.Rating).First()
                                })
                                .ToDictionaryAsync(x => x.CardId, x => x.Rating);
    }

    // 409, not 429: a duplicate must not be retried as if it were a rate limit.
    private static IResult DuplicateJustRecorded(string subject = "word")
        => Results.Conflict(new { error_message = $"A review for this {subject} was just recorded. Duplicate ignored." });

    private static IResult DuplicateInFlight()
        => Results.Conflict(new { error_message = "This review is still being recorded. Duplicate ignored." });

    private IQueryable<FsrsCard> CardQuery(string userId, CardKey key)
    {
        var wordId = key.WordId;
        var readingIndex = key.ReadingIndex;
        var character = key.KanjiCharacter;
        return key.Type switch
        {
            CardType.Word => userContext.WordCards.Where(c => c.UserId == userId && c.WordId == wordId && c.ReadingIndex == readingIndex),
            CardType.Kanji => userContext.KanjiCards.Where(c => c.UserId == userId && c.KanjiCharacter == character),
            _ => throw new ArgumentOutOfRangeException(nameof(key), key.Type, "Unknown card type.")
        };
    }

    /// <summary>The card a first review creates, or null for a kanji missing from the dictionary, which answers 404.</summary>
    private async Task<FsrsCard?> CreateReviewedCard(string userId, CardKey key)
    {
        var exists = key.Type switch
        {
            CardType.Word => true,
            CardType.Kanji => (await kanjiDeckResolver.Describe([key.KanjiCharacter])).ContainsKey(key.KanjiCharacter),
            _ => throw new ArgumentOutOfRangeException(nameof(key), key.Type, "Unknown card type.")
        };
        if (!exists)
            return null;

        var card = FsrsCard.For(userId, key);
        card.Source = CardSource.Review;
        return card;
    }

    private void LogReviewed(CardKey key, FsrsRating rating, FsrsCard card, bool autoBuried, bool leechSuspended)
    {
        switch (key.Type)
        {
            case CardType.Word:
                logger.LogInformation("User reviewed SRS card: WordId={WordId}, ReadingIndex={ReadingIndex}, Rating={Rating}, NewState={NewState}, AutoBuried={AutoBuried}, LeechSuspended={LeechSuspended}",
                                      key.WordId, key.ReadingIndex, rating, card.State, autoBuried, leechSuspended);
                break;
            case CardType.Kanji:
                logger.LogInformation("User reviewed kanji card: Kanji={Kanji}, Rating={Rating}, NewState={NewState}, AutoBuried={AutoBuried}, LeechSuspended={LeechSuspended}",
                                      key.KanjiCharacter, rating, card.State, autoBuried, leechSuspended);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(key), key.Type, "Unknown card type.");
        }
    }

    /// <summary>The one review transaction for every card type, so terminal-state refusal, log state, leech and bury handling, the rollup and load balancing never diverge.</summary>
    private async Task<IResult> ReviewInTransaction(string userId, CardKey key, FsrsRating rating, int? reviewDuration, bool hasIdempotency,
                                                    string idempotencyScope, string? clientRequestId)
    {
        var cardType = key.Type;
        await using var transaction = await userContext.Database.BeginTransactionAsync();

        var card = await CardQuery(userId, key).FirstOrDefaultAsync();

        var userSettings = await LoadUserSettings(userId);
        var parameterBlock = await FsrsSettingsHelper.ParameterBlockFor(userContext, userId, cardType, userSettings);
        var (parameters, _) = FsrsSettingsHelper.ResolveParameters(parameterBlock);
        var desiredRetention = GetDesiredRetention(parameterBlock);
        var studySettings = GetStudySettings(userSettings);
        var loadBalancer = await BuildLoadBalancer(userId, studySettings, cardType);
        var easyDays = BuildEasyDaysPolicy(studySettings);
        var scheduler = FsrsSettingsHelper.CreateScheduler(studySettings, parameters, desiredRetention, enableFuzzing: true,
                                                           loadBalancer, easyDays);
        if (card == null)
        {
            card = await CreateReviewedCard(userId, key);
            if (card == null)
            {
                if (hasIdempotency) await sessionService.ReleaseReviewClaim(idempotencyScope, clientRequestId!);
                return Results.NotFound("Card not found");
            }
        }
        else if (IsTerminalState(card.State))
        {
            if (hasIdempotency) await sessionService.ReleaseReviewClaim(idempotencyScope, clientRequestId!);
            return Results.BadRequest($"Card is {card.State} and cannot be reviewed. Release it first.");
        }

        PromoteNewToLearning(card);

        var reviewedAt = DateTime.UtcNow;
        var isFirstReview = card.CardId == 0 || !await userContext.FsrsReviewLogs.AnyAsync(l => l.CardId == card.CardId);

        var previousState = card.State;
        var cardAndLog = scheduler.ReviewCard(card, rating, reviewedAt, reviewDuration);

        var leechSuspended = false;
        FsrsRating? previousRating = null;
        if (rating == FsrsRating.Again && previousState == FsrsState.Review && !isFirstReview
            && (await LastRatings([card.CardId])).TryGetValue(card.CardId, out var lastRating))
            previousRating = lastRating;
        var isLapse = FsrsReplay.IsLapse(previousState, previousRating, rating);
        var threshold = studySettings.LeechThreshold;
        var wasLeech = LeechHelper.IsLeech(card.Lapses, scheduler.GetStabilityDays(card), threshold);

        cardAndLog.UpdatedCard.Lapses = isLapse ? card.Lapses + 1 : card.Lapses;

        var isLeech = LeechHelper.IsLeech(cardAndLog.UpdatedCard.Lapses, scheduler.GetStabilityDays(cardAndLog.UpdatedCard), threshold);
        var leechDetected = (isLapse && LeechHelper.IsNotifyStep(cardAndLog.UpdatedCard.Lapses, threshold))
                            || (!wasLeech && isLeech);

        if (LeechHelper.ShouldSuspend(studySettings.LeechAction, isLapse, isLeech, cardAndLog.UpdatedCard.Lapses, threshold))
        {
            cardAndLog.UpdatedCard.State = FsrsState.Suspended;
            leechSuspended = true;
            leechDetected = true;
        }

        var autoBuried = false;
        if (rating == FsrsRating.Again && !leechSuspended && studySettings.AgainBuryThreshold > 0)
        {
            var dayStartUtc = ComputeLocalMidnightUtc(reviewedAt, studySettings.Timezone, daysAhead: 0);
            var againsToday = card.CardId == 0
                ? 0
                : await userContext.FsrsReviewLogs.CountAsync(l => l.CardId == card.CardId
                                                                    && l.Rating == FsrsRating.Again
                                                                    && l.ReviewDateTime >= dayStartUtc);
            if (againsToday + 1 >= studySettings.AgainBuryThreshold)
            {
                cardAndLog.UpdatedCard.Due = BuryDue(reviewedAt, studySettings.Timezone);
                autoBuried = true;
            }
        }

        if (card.CardId == 0)
        {
            await userContext.FsrsCards.AddAsync(cardAndLog.UpdatedCard);
            await userContext.SaveChangesAsync();

            cardAndLog.ReviewLog.CardId = cardAndLog.UpdatedCard.CardId;
        }
        else
        {
            userContext.Entry(card).CurrentValues.SetValues(cardAndLog.UpdatedCard);
            cardAndLog.ReviewLog.CardId = card.CardId;
        }

        await userContext.FsrsReviewLogs.AddAsync(cardAndLog.ReviewLog);

        await ReviewRollupHelper.ApplyDeltaAsync(
            userContext, userId,
            ReviewRollupHelper.LocalDateOf(reviewedAt, ResolveTimeZone(studySettings.Timezone)),
            cardType,
            reviewDelta: 1,
            correctDelta: rating != FsrsRating.Again ? 1 : 0,
            newCardDelta: isFirstReview ? 1 : 0,
            durationDeltaMs: reviewDuration ?? 0);

        await cardChanges.MarkPending(userId, cardType);
        if (isFirstReview)
            await AdvanceNewCardCursor(userId, key);
        await userContext.SaveChangesAsync();
        await transaction.CommitAsync();
        await cardChanges.Committed(userId, cardType);

        var previewScheduler = FsrsSettingsHelper.CreateScheduler(studySettings, parameters, desiredRetention, enableFuzzing: false);
        var outcomes = previewScheduler.PreviewOutcomes(cardAndLog.UpdatedCard, DateTime.UtcNow);

        var resultObj = new
        {
            success = true,
            nextDue = cardAndLog.UpdatedCard.Due,
            newState = (int)cardAndLog.UpdatedCard.State,
            stability = scheduler.GetStabilityDays(cardAndLog.UpdatedCard),
            difficulty = cardAndLog.UpdatedCard.Difficulty,
            leechDetected,
            leechSuspended,
            autoBuried,
            isLeech,
            lapses = cardAndLog.UpdatedCard.Lapses,
            intervalPreview = IntervalPreviewDto.From(outcomes)
        };

        if (hasIdempotency)
            await sessionService.StoreCachedReviewResult(idempotencyScope, clientRequestId!, System.Text.Json.JsonSerializer.Serialize(resultObj));

        LogReviewed(key, rating, cardAndLog.UpdatedCard, autoBuried, leechSuspended);
        return Results.Json(resultObj);
    }

    /// <summary>
    /// Review multiple words at once using the FSRS scheduler. Used by the reader extension's
    /// "review everything on screen" action.
    /// </summary>
    /// <param name="request">A request containing the words to review and their ratings.</param>
    /// <returns>Per-card new states and the list of words suspended as leeches.</returns>
    [HttpPost("batch-review")]
    [EnableRateLimiting("srs")]
    [SwaggerOperation(Summary = "Batch review FSRS cards",
                      Description = "Rate (review) multiple words at once using the FSRS scheduler, in a single transaction.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> BatchReview(SrsBatchReviewRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (request.Reviews.Count == 0)
            return Results.BadRequest("No reviews provided.");
        if (request.Reviews.Count > 500)
            return Results.BadRequest("Maximum of 500 reviews per batch.");

        if (!string.IsNullOrEmpty(request.SessionId) && !await sessionService.ValidateSession(request.SessionId, userId))
            return Results.Unauthorized();

        var hasIdempotency = !string.IsNullOrEmpty(request.ClientRequestId);
        var idempotencyScope = !string.IsNullOrEmpty(request.SessionId) ? request.SessionId : $"user:{userId}";

        if (hasIdempotency)
        {
            var claim = await sessionService.TryClaimReview(idempotencyScope, request.ClientRequestId!);
            if (claim.Status == ReviewClaimStatus.Completed)
                return Results.Content(claim.ResultJson!, "application/json");
            if (claim.Status == ReviewClaimStatus.InFlight)
                return DuplicateInFlight();
        }
        // The reader sends no per-card id, so an id-less resend inside the window is the duplicate.
        else if (!debounceService.TryAcquire("batch-review", userId, null))
        {
            return DuplicateJustRecorded();
        }

        try
        {
            return await BatchReviewClaimed(request, userId, hasIdempotency, idempotencyScope);
        }
        catch
        {
            if (hasIdempotency) await sessionService.ReleaseReviewClaim(idempotencyScope, request.ClientRequestId!);
            throw;
        }
    }

    private async Task<IResult> BatchReviewClaimed(SrsBatchReviewRequest request, string userId, bool hasIdempotency, string idempotencyScope)
    {

        // Dedupe by (WordId, ReadingIndex), keeping the last rating for each word.
        var deduped = new Dictionary<(int WordId, byte ReadingIndex), FsrsRating>();
        foreach (var item in request.Reviews)
        {
            if (!Enum.IsDefined(item.Rating))
            {
                if (hasIdempotency) await sessionService.ReleaseReviewClaim(idempotencyScope, request.ClientRequestId!);
                return Results.BadRequest($"Invalid rating: {(int)item.Rating}. Must be 1 (Again), 2 (Hard), 3 (Good), or 4 (Easy).");
            }

            deduped[(item.WordId, item.ReadingIndex)] = item.Rating;
        }

        var now = DateTime.UtcNow;

        var userSettings = await LoadUserSettings(userId);
        var (parameters, version) = FsrsSettingsHelper.ResolveParameters(userSettings);
        var desiredRetention = GetDesiredRetention(userSettings);
        var studySettings = GetStudySettings(userSettings);
        var loadBalancer = await BuildLoadBalancer(userId, studySettings);
        var easyDays = BuildEasyDaysPolicy(studySettings);
        var scheduler = FsrsSettingsHelper.CreateScheduler(studySettings, parameters, desiredRetention, enableFuzzing: true,
                                                           loadBalancer, easyDays);

        await using var transaction = await userContext.Database.BeginTransactionAsync();

        var wordIds = deduped.Keys.Select(k => k.WordId).Distinct().ToList();
        var existingCards = await userContext.WordCards
            .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value))
            .ToListAsync();
        var existingMap = existingCards.ToDictionary(c => c.WordKey());

        var existingCardIds = existingCards.Select(c => c.CardId).ToList();
        var reviewedBefore = (await userContext.FsrsReviewLogs
                                               .Where(l => existingCardIds.Contains(l.CardId))
                                               .Select(l => l.CardId)
                                               .Distinct()
                                               .ToListAsync())
            .ToHashSet();
        var firstReviews = 0;

        var againsToday = new Dictionary<long, int>();
        if (studySettings.AgainBuryThreshold > 0 && existingCardIds.Count > 0)
        {
            var dayStartUtc = ComputeLocalMidnightUtc(now, studySettings.Timezone, daysAhead: 0);
            againsToday = await userContext.FsrsReviewLogs
                .Where(l => existingCardIds.Contains(l.CardId) && l.Rating == FsrsRating.Again && l.ReviewDateTime >= dayStartUtc)
                .GroupBy(l => l.CardId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count);
        }

        var lastRatings = await LastRatings(existingCards
                                            .Where(c => c.State == FsrsState.Review
                                                        && deduped.GetValueOrDefault(c.WordKey()) == FsrsRating.Again)
                                            .Select(c => c.CardId)
                                            .ToList());

        var results = new List<object>(deduped.Count);
        var leechSuspended = new List<int>();
        var autoBuried = new List<int>();
        var skipped = new List<object>();
        // New cards must be inserted before their review logs can reference a CardId.
        var pendingNewLogs = new List<(FsrsCard Card, FsrsReviewLog Log)>();

        foreach (var (key, rating) in deduped)
        {
            existingMap.TryGetValue(key, out var card);
            if (card != null && IsTerminalState(card.State))
            {
                skipped.Add(new { wordId = key.WordId, readingIndex = key.ReadingIndex, state = (int)card.State });
                continue;
            }

            var isNew = card == null;
            if (isNew || !reviewedBefore.Contains(card!.CardId))
                firstReviews++;
            card ??= new FsrsCard(userId, key.WordId, key.ReadingIndex) { Source = CardSource.Review };
            PromoteNewToLearning(card);

            var previousState = card.State;
            var cardAndLog = scheduler.ReviewCard(card, rating, now);

            var isLapse = FsrsReplay.IsLapse(previousState,
                                             lastRatings.TryGetValue(card.CardId, out var lastRating) ? lastRating : null,
                                             rating);
            cardAndLog.UpdatedCard.Lapses = isLapse ? card.Lapses + 1 : card.Lapses;

            var isLeech = LeechHelper.IsLeech(cardAndLog.UpdatedCard.Lapses, scheduler.GetStabilityDays(cardAndLog.UpdatedCard),
                                              studySettings.LeechThreshold);
            var suspendedNow = false;
            if (LeechHelper.ShouldSuspend(studySettings.LeechAction, isLapse, isLeech, cardAndLog.UpdatedCard.Lapses,
                                          studySettings.LeechThreshold))
            {
                cardAndLog.UpdatedCard.State = FsrsState.Suspended;
                leechSuspended.Add(key.WordId);
                suspendedNow = true;
            }

            if (rating == FsrsRating.Again && !suspendedNow && studySettings.AgainBuryThreshold > 0
                && againsToday.GetValueOrDefault(card.CardId) + 1 >= studySettings.AgainBuryThreshold)
            {
                cardAndLog.UpdatedCard.Due = BuryDue(now, studySettings.Timezone);
                autoBuried.Add(key.WordId);
            }

            if (isNew)
            {
                await userContext.FsrsCards.AddAsync(cardAndLog.UpdatedCard);
                pendingNewLogs.Add((cardAndLog.UpdatedCard, cardAndLog.ReviewLog));
            }
            else
            {
                userContext.Entry(card).CurrentValues.SetValues(cardAndLog.UpdatedCard);
                cardAndLog.ReviewLog.CardId = card.CardId;
                await userContext.FsrsReviewLogs.AddAsync(cardAndLog.ReviewLog);
            }

            results.Add(new { wordId = key.WordId, readingIndex = key.ReadingIndex, newState = (int)cardAndLog.UpdatedCard.State });
        }

        // Persist new cards first so EF assigns their CardIds, then attach their logs.
        if (pendingNewLogs.Count > 0)
        {
            await userContext.SaveChangesAsync();
            foreach (var (card, log) in pendingNewLogs)
            {
                log.CardId = card.CardId;
                await userContext.FsrsReviewLogs.AddAsync(log);
            }
        }

        var processed = results.Count;
        await ReviewRollupHelper.ApplyDeltaAsync(
            userContext, userId,
            ReviewRollupHelper.LocalDateOf(now, ResolveTimeZone(studySettings.Timezone)),
            CardType.Word,
            reviewDelta: processed,
            correctDelta: deduped.Count(r => r.Value != FsrsRating.Again
                                             && !(existingMap.TryGetValue(r.Key, out var c) && IsTerminalState(c.State))),
            newCardDelta: firstReviews,
            durationDeltaMs: 0);

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();
        await transaction.CommitAsync();
        await sessionService.BumpStudyOverviewVersion(userId);

        logger.LogInformation("User batch-reviewed {Count} SRS cards ({Suspended} suspended as leeches, {Skipped} skipped).",
                              processed, leechSuspended.Count, skipped.Count);

        var batchResult = new
        {
            success = true,
            processed,
            leechSuspended,
            autoBuried,
            skipped,
            results
        };
        if (hasIdempotency)
            await sessionService.StoreCachedReviewResult(idempotencyScope, request.ClientRequestId!, System.Text.Json.JsonSerializer.Serialize(batchResult));
        return Results.Json(batchResult);
    }

    private static bool IsTerminalState(FsrsState state)
        => state is FsrsState.Suspended or FsrsState.Mastered or FsrsState.Blacklisted;

    /// <summary>Reviews are refused in these states, so they came from an explicit action that undo must keep; Suspended can come from the undone review's leech check.</summary>
    private static bool IsSetAfterLastReview(FsrsState state)
        => state is FsrsState.Mastered or FsrsState.Blacklisted;

    /// <summary>The scheduler has no transition out of New; a first grade is a learning step 0 review.</summary>
    private static void PromoteNewToLearning(FsrsCard card)
    {
        if (card.State != FsrsState.New) return;
        card.State = FsrsState.Learning;
        card.Step = 0;
    }

    [HttpGet("review-history/{wordId}/{readingIndex}")]
    [SwaggerOperation(Summary = "Get review history for a word")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IResult> GetReviewHistory(int wordId, byte readingIndex)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        return Results.Ok(await ReviewHistoryOf(userId, CardKey.ForWord(wordId, readingIndex)));
    }

    private async Task<ReviewHistoryDto> ReviewHistoryOf(string userId, CardKey key)
    {
        var card = await CardQuery(userId, key).Include(c => c.ReviewLogs).AsNoTracking().FirstOrDefaultAsync();
        if (card == null)
            return new ReviewHistoryDto();

        return ToReviewHistory(card, await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, key.Type, enableFuzzing: false));
    }

    private static CardStateDto ToCardState(FsrsCard card, FsrsScheduler scheduler)
        => new()
        {
            State = (int)card.State,
            Stability = card.Stability != null ? scheduler.GetStabilityDays(card) : null,
            Difficulty = card.Difficulty,
            Due = card.Due,
            LastReview = card.LastReview,
            CreatedAt = card.CreatedAt,
            Lapses = card.Lapses,
        };

    private static ReviewHistoryDto ToReviewHistory(FsrsCard card, FsrsScheduler scheduler)
        => new()
        {
            Card = ToCardState(card, scheduler),
            Reviews = card.ReviewLogs
                .OrderByDescending(l => l.ReviewDateTime)
                .Select(l => new ReviewLogDto
                {
                    Rating = (int)l.Rating,
                    ReviewDateTime = l.ReviewDateTime,
                    ReviewDuration = l.ReviewDuration,
                })
                .ToList()
        };

    [HttpGet("review-history")]
    [SwaggerOperation(Summary = "Get paginated review history across all cards of one type",
                      Description = "Word rows carry the word; with cardType=Kanji the rows carry the kanji character instead.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IResult> GetRecentReviews([FromQuery] int offset = 0, [FromQuery] int limit = 100,
                                                [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 100);

        if (cardType == CardType.Kanji)
            return await GetRecentKanjiReviews(userId, offset, limit);

        var totalCount = await userContext.ReviewLogsOf(CardType.Word)
            .Where(l => l.Card.UserId == userId)
            .CountAsync();

        var logs = await userContext.ReviewLogsOf(CardType.Word)
            .AsNoTracking()
            .Where(l => l.Card.UserId == userId)
            .OrderByDescending(l => l.ReviewDateTime)
            .Skip(offset)
            .Take(limit)
            .Select(l => new
            {
                WordId = l.Card.WordId!.Value,
                l.Card.ReadingIndex,
                l.Rating,
                l.ReviewDateTime,
                l.ReviewDuration,
                CardState = (int)l.Card.State
            })
            .ToListAsync();

        var wordIds = logs.Select(l => l.WordId).Distinct().ToList();
        var formDict = await WordFormHelper.LoadWordForms(context, wordIds);

        var reviews = logs.Select(l =>
        {
            var form = formDict.GetValueOrDefault((l.WordId, l.ReadingIndex));
            return new RecentReviewDto
            {
                WordId = l.WordId,
                ReadingIndex = l.ReadingIndex,
                WordText = form?.RubyText ?? form?.Text ?? "",
                Rating = (int)l.Rating,
                ReviewDateTime = l.ReviewDateTime,
                ReviewDuration = l.ReviewDuration,
                CardState = l.CardState
            };
        }).ToList();

        return Results.Ok(new PaginatedResponse<List<RecentReviewDto>>(reviews, totalCount, limit, offset));
    }

    [HttpGet("settings")]
    [SwaggerOperation(Summary = "Get FSRS settings",
                      Description = "Get the user's FSRS settings for one card type (words by default).")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> GetParameters([FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
        {
            return Results.Unauthorized();
        }

        var block = await FsrsSettingsHelper.LoadParameterBlockAsync(userContext, userId, cardType);
        var liveReviewCount = await userContext.ReviewLogsOf(cardType).CountAsync(r => r.Card.UserId == userId);
        // Counts archived history too, so the "N of M reviews" gate matches the corpus the optimizer trains on.
        var archivedReviewCount = await userContext.ArchivesOfType(cardType)
                                                   .Where(a => a.UserId == userId)
                                                   .SumAsync(a => (int?)a.ReviewCount) ?? 0;

        var response = await BuildParametersResponseAsync<FsrsParametersResponse>(block, userId, cardType);
        response.ReviewCount = liveReviewCount + archivedReviewCount;
        response.MinimumReviewsForOptimize = FsrsOptimizer.MinimumReviews;
        return Results.Ok(response);
    }

    [HttpPut("settings")]
    [SwaggerOperation(Summary = "Update FSRS settings",
                      Description = "Update the user's FSRS settings.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> UpdateParameters(UpdateFsrsParametersRequest request, [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
        {
            return Results.Unauthorized();
        }

        var settings = await FsrsSettingsHelper.FindParameterBlockAsync(userContext, userId, cardType);
        var previous = FsrsParameterProvenance.Capture(settings);
        var (currentParameters, currentVersion) = FsrsSettingsHelper.ResolveParameters(settings);
        var currentDesiredRetention = GetDesiredRetention(settings);

        var nextParameters = currentParameters;
        var nextDesiredRetention = currentDesiredRetention;

        if (request.Parameters != null)
        {
            if (string.IsNullOrWhiteSpace(request.Parameters))
            {
                nextParameters = [];
            }
            else if (!TryParseParametersCsv(request.Parameters, out var parsedParameters, out _, out var error))
            {
                return Results.BadRequest(error);
            }
            else
            {
                nextParameters = parsedParameters;
            }
        }

        if (request.DesiredRetention.HasValue)
        {
            if (!IsDesiredRetentionValid(request.DesiredRetention.Value))
            {
                return Results.BadRequest("Desired retention must be between 0 and 1.");
            }

            nextDesiredRetention = request.DesiredRetention.Value;
        }

        var parametersChanged = request.Parameters != null && !SameDisplayedParameters(nextParameters, currentParameters);
        if (!parametersChanged)
            nextParameters = currentParameters;

        var parametersAreDefault = AreParametersDefault(nextParameters);
        var desiredRetentionIsDefault = IsDesiredRetentionDefault(nextDesiredRetention);
        var nextVersion = parametersAreDefault ? FsrsVersions.Unoptimised : FsrsVersions.FromParameterCount(nextParameters.Length) ?? currentVersion;
        var switchesModel = nextVersion != currentVersion;
        var needsRow = !(parametersAreDefault && desiredRetentionIsDefault && !switchesModel) || request.AutoOptimise == false;

        if (settings == null && needsRow)
            settings = FsrsSettingsHelper.AddParameterBlock(userContext, userId, cardType);

        if (settings != null)
        {
            if (switchesModel)
                settings.PreviousParametersJson = JsonSerializer.Serialize(currentParameters);

            settings.Parameters = parametersAreDefault ? [] : nextParameters;
            settings.DesiredRetention = desiredRetentionIsDefault ? null : nextDesiredRetention;

            if (parametersChanged)
                await FsrsParameterProvenance.RecordManualChangeAsync(userContext, settings, previous,
                                                                      parametersAreDefault ? FsrsParametersSource.Default : FsrsParametersSource.Edited);

            if (request.AutoOptimise.HasValue)
                settings.AutoOptimise = request.AutoOptimise.Value;

            await userContext.SaveChangesAsync();
        }

        if (switchesModel)
            await recomputeJob.RecomputeMemoryStates(userId, cardType);
        if (parametersChanged || nextDesiredRetention != currentDesiredRetention)
            await sessionService.BumpStudyOverviewVersion(userId);
        return Results.Ok(await BuildParametersResponseAsync<FsrsParametersResponse>(settings, userId, cardType));
    }

    [HttpPost("settings/optimize")]
    [EnableRateLimiting("compute")]
    [SwaggerOperation(Summary = "Optimize FSRS parameters",
                      Description = "Optimize FSRS parameters based on the user's review history, save them, and recompute scheduling.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> OptimizeParameters([FromQuery] bool reschedule = true, [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        var settings = await FsrsSettingsHelper.FindParameterBlockAsync(userContext, userId, cardType);
        var desiredRetention = GetDesiredRetention(settings);
        var (_, version) = FsrsSettingsHelper.ResolveParameters(settings);

        var (error, result) = await RunOptimizer(userId, cardType, version);
        if (error != null)
            return error;

        await SaveAndReschedule(userId, cardType, settings, result!.Parameters, desiredRetention, reschedule);

        return Results.Ok(new
        {
            parameters = SerializeParametersCsv(result.Parameters),
            loss = Math.Round(result.Loss, 6),
            reviewCount = result.ReviewCount,
            isDefault = false,
            desiredRetention,
            rescheduled = reschedule,
            version = (int)version
        });
    }

    [HttpPost("settings/optimize/preview")]
    [EnableRateLimiting("compute")]
    [SwaggerOperation(Summary = "Preview FSRS optimisation",
                      Description = "Optimizes parameters from the user's review history and projects how many cards a reschedule would leave due at each requested retention. Saves nothing; send the parameters to settings/apply to keep them.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> PreviewOptimizeParameters(ReschedulePreviewRequest request, [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        var settings = await LoadUserSettings(userId);
        var block = await FsrsSettingsHelper.ParameterBlockFor(userContext, userId, cardType, settings);
        var desiredRetention = GetDesiredRetention(block);
        if (ResolvePreviewRetentions(request, desiredRetention) is not { } retentions)
            return Results.BadRequest(new { error = PreviewRetentionsError });

        var (_, version) = FsrsSettingsHelper.ResolveParameters(block);
        var (error, result) = await RunOptimizer(userId, cardType, version);
        if (error != null)
            return error;

        return Results.Ok(new OptimizePreviewResponse
        {
            Parameters = SerializeParametersCsv(result!.Parameters),
            ParameterValues = result.Parameters,
            Loss = Math.Round(result.Loss, 6),
            ReviewCount = result.ReviewCount,
            Version = (int)version,
            DesiredRetention = desiredRetention,
            Preview = await recomputeJob.PreviewDueCounts(userId, cardType, result.Parameters, retentions, ReviewScopeFor(userId, settings, cardType))
        });
    }

    [HttpPost("settings/reschedule-preview")]
    [EnableRateLimiting("compute")]
    [SwaggerOperation(Summary = "Preview a reschedule",
                      Description = "Projects how many cards rescheduling with the stored parameters would leave due at each requested retention. Saves nothing.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> PreviewReschedule(ReschedulePreviewRequest request, [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        var settings = await LoadUserSettings(userId);
        var block = await FsrsSettingsHelper.ParameterBlockFor(userContext, userId, cardType, settings);
        if (ResolvePreviewRetentions(request, GetDesiredRetention(block)) is not { } retentions)
            return Results.BadRequest(new { error = PreviewRetentionsError });

        return Results.Ok(await recomputeJob.PreviewDueCounts(userId, cardType, GetParameters(block), retentions,
                                                              ReviewScopeFor(userId, settings, cardType)));
    }

    [HttpPost("settings/apply")]
    [EnableRateLimiting("compute")]
    [SwaggerOperation(Summary = "Apply previewed FSRS settings",
                      Description = "Saves the parameters and desired retention chosen from a preview, then reschedules every card when asked.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IResult> ApplySettings(ApplyFsrsSettingsRequest request, [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        if (!IsDesiredRetentionValid(request.DesiredRetention))
            return Results.BadRequest(new { error = "Desired retention must be between 0 and 1." });

        var settings = await FsrsSettingsHelper.FindParameterBlockAsync(userContext, userId, cardType);
        if (request.Parameters != null)
        {
            if (request.Parameters.Any(value => !double.IsFinite(value))
                || FsrsVersions.FromParameterCount(request.Parameters.Length) is not { } requestedVersion)
                return Results.BadRequest(new { error = "Invalid parameters." });

            // A preview is tied to the model it was optimised for; applying it after a switch would silently undo the switch.
            if (requestedVersion != FsrsSettingsHelper.ResolveParameters(settings).Version)
                return Results.Conflict(new { error = "Your memory model changed since this preview. Please optimise again." });
        }

        settings = await SaveAndReschedule(userId, cardType, settings, request.Parameters, request.DesiredRetention, request.Reschedule);

        var response = await BuildParametersResponseAsync<FsrsApplyResponse>(settings, userId, cardType);
        response.Rescheduled = request.Reschedule;
        return Results.Ok(response);
    }

    private Func<List<(int WordId, byte ReadingIndex)>, Task<ReviewScopeFilter>>? ReviewScopeFor(string userId, UserFsrsSettings? settings, CardType cardType)
    {
        var studySettings = GetStudySettings(settings);
        return StudyDeckReviewScope.ReviewsLimitedToStudyDecks(studySettings)
            ? wordCards => studyDeckReviewScope.BuildReviewFilter(userId, studySettings, cardType, wordCards)
            : null;
    }



    private const int MaxPreviewRetentions = 6;
    private const string PreviewRetentionsError = "Pick up to 6 desired retentions, each between 0 and 1.";

    /// <summary>The current retention first, then the requested ones; null when the request is unusable.</summary>
    private static List<double>? ResolvePreviewRetentions(ReschedulePreviewRequest request, double currentRetention)
    {
        var requested = request.DesiredRetentions ?? [];
        if (requested.Length > MaxPreviewRetentions || !requested.All(IsDesiredRetentionValid))
            return null;

        var retentions = new List<double> { currentRetention };
        foreach (var retention in requested)
        {
            if (!retentions.Any(r => Math.Abs(r - retention) < 1e-6))
                retentions.Add(retention);
        }

        return retentions;
    }

    private async Task<(IResult? Error, FsrsOptimizationResult? Result)> RunOptimizer(string userId, CardType cardType, FsrsVersion version)
    {
        var (error, result) = await FsrsOptimisationService.OptimiseAsync(userContext, userId, cardType, version);
        return error != null ? (Results.BadRequest(new { error }), null) : (null, result);
    }

    /// <param name="settings">The tracked parameter block of <paramref name="cardType"/>, or null when the user has none yet.</param>
    /// <param name="parameters">Optimiser output; null keeps the stored parameters.</param>
    /// <returns>The saved parameter block.</returns>
    /// <remarks>Without a reschedule, memory states are still rebuilt: they only mean something under the parameters that produced them.</remarks>
    private async Task<FsrsParameterBlock> SaveAndReschedule(string userId, CardType cardType, FsrsParameterBlock? settings, double[]? parameters,
                                                             double desiredRetention, bool reschedule)
    {
        var previous = FsrsParameterProvenance.Capture(settings);
        settings ??= FsrsSettingsHelper.AddParameterBlock(userContext, userId, cardType);
        if (parameters != null)
        {
            settings.Parameters = parameters;
            await FsrsParameterProvenance.RecordManualChangeAsync(userContext, settings, previous, FsrsParametersSource.Optimised);
        }
        settings.DesiredRetention = IsDesiredRetentionDefault(desiredRetention) ? null : desiredRetention;
        await userContext.SaveChangesAsync();

        var (resolvedParameters, _) = FsrsSettingsHelper.ResolveParameters(settings);
        if (reschedule)
        {
            var studySettings = GetStudySettings(settings as UserFsrsSettings ?? await LoadUserSettings(userId));
            await recomputeJob.RecomputeUserSrs(userId, cardType, resolvedParameters, desiredRetention,
                                                studySettings.LoadBalancing, BuildEasyDaysPolicy(studySettings));
        }
        else if (parameters != null)
        {
            await recomputeJob.RecomputeMemoryStates(userId, cardType);
        }
        await sessionService.BumpStudyOverviewVersion(userId);
        return settings;
    }

    [HttpPost("settings/model")]
    [EnableRateLimiting("compute")]
    [SwaggerOperation(Summary = "Switch FSRS model version",
                      Description = "Switches between FSRS-6 and FSRS-7, restoring the parameters used before the previous switch when they match the target version, and rebuilds memory states without rescheduling.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> SwitchModel(SwitchFsrsModelRequest request, [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        if (request.Version is not ((int)FsrsVersion.V6 or (int)FsrsVersion.V7))
            return Results.BadRequest("Version must be 6 or 7.");

        var target = (FsrsVersion)request.Version;
        var settings = await FsrsSettingsHelper.FindParameterBlockAsync(userContext, userId, cardType);
        var (currentParameters, currentVersion) = FsrsSettingsHelper.ResolveParameters(settings);

        if (currentVersion != target)
        {
            settings ??= FsrsSettingsHelper.AddParameterBlock(userContext, userId, cardType);

            var snapshot = FsrsParameterProvenance.Capture(settings);
            var previous = ParseStoredParameters(settings.PreviousParametersJson);
            var restoresPrevious = previous != null && FsrsVersions.FromParameterCount(previous.Length) == target;
            var next = restoresPrevious ? previous! : FsrsVersions.DefaultParameters(target);

            settings.PreviousParametersJson = JsonSerializer.Serialize(currentParameters);
            settings.Parameters = FsrsVersions.FollowsUnoptimised(next) ? [] : next;

            await FsrsParameterProvenance.RecordManualChangeAsync(userContext, settings, snapshot,
                                                                  restoresPrevious && !FsrsVersions.IsDefaultFor(next, target)
                                                                      ? FsrsParametersSource.Legacy
                                                                      : FsrsParametersSource.Default);
            await userContext.SaveChangesAsync();

            logger.LogInformation("User {UserId} switched FSRS model of {CardType} cards {From} -> {To}", userId, cardType, (int)currentVersion, (int)target);
            await recomputeJob.RecomputeMemoryStates(userId, cardType);
            await sessionService.BumpStudyOverviewVersion(userId);
        }

        return Results.Ok(await BuildParametersResponseAsync<FsrsParametersResponse>(settings, userId, cardType));
    }

    private static double[]? ParseStoredParameters(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<double[]>(json) is { Length: > 0 } parameters && parameters.All(double.IsFinite)
                ? parameters
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [HttpGet("settings/history")]
    [SwaggerOperation(Summary = "FSRS parameter history",
                      Description = "The user's last parameter sets of one card type (words by default), newest first, with where each came from.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> GetParameterHistory([FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        var rows = await FsrsParameterProvenance.Ordered(userContext, userId, cardType).AsNoTracking().ToListAsync();
        var current = FsrsParameterProvenance.Current(rows);
        var history = Enumerable.Reverse(rows).Select(h => new FsrsParameterHistoryDto
        {
            Id = h.Id,
            Parameters = SerializeParametersCsv(FsrsSettingsHelper.ResolveStoredJson(h.ParametersJson).Parameters ?? []),
            Version = h.Version,
            Source = h.Source,
            Loss = h.Loss,
            PreviousLoss = h.PreviousLoss,
            ReviewCount = h.ReviewCount,
            CreatedAtUtc = h.CreatedAtUtc,
            RevertedAtUtc = h.RevertedAtUtc,
            IsCurrent = ReferenceEquals(h, current)
        }).ToList();

        return Results.Ok(history);
    }

    [HttpPost("settings/history/{id:long}/restore")]
    [EnableRateLimiting("compute")]
    [SwaggerOperation(Summary = "Restore FSRS parameters from history",
                      Description = "Puts an earlier parameter set back in force for the card type it belongs to and rebuilds those cards' memory states. Due dates do not move.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IResult> RestoreParameters(long id)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        var cardType = await userContext.FsrsParameterHistories
                                        .Where(h => h.Id == id && h.UserId == userId)
                                        .Select(h => (CardType?)h.CardType)
                                        .FirstOrDefaultAsync();
        if (cardType == null)
            return Results.NotFound();

        var rows = await FsrsParameterProvenance.Ordered(userContext, userId, cardType.Value).ToListAsync();
        var target = rows.FirstOrDefault(h => h.Id == id);
        if (target == null)
            return Results.NotFound();
        if (ReferenceEquals(target, FsrsParameterProvenance.Current(rows)))
            return Results.BadRequest(new { error = "These parameters are already in use." });
        if (FsrsSettingsHelper.ResolveStoredJson(target.ParametersJson).Parameters is not { } restored)
            return Results.BadRequest(new { error = "These parameters can no longer be restored." });

        var settings = await FsrsSettingsHelper.FindParameterBlockAsync(userContext, userId, cardType.Value)
                       ?? FsrsSettingsHelper.AddParameterBlock(userContext, userId, cardType.Value);

        var (currentParameters, currentVersion) = FsrsSettingsHelper.ResolveParameters(settings);
        if (FsrsVersions.FromParameterCount(restored.Length) != currentVersion)
            settings.PreviousParametersJson = JsonSerializer.Serialize(currentParameters);
        settings.Parameters = FsrsVersions.FollowsUnoptimised(restored) ? [] : restored;

        FsrsParameterProvenance.SetSource(settings, target.Source, target.ReviewCount, target.CreatedAtUtc);

        var now = DateTime.UtcNow;
        FsrsParameterProvenance.StampAttempt(settings, now, await FsrsOptimisationService.LifetimeReviewTotalAsync(userContext, userId, cardType.Value),
                                             FsrsAutoOptimiseOutcome.None);
        FsrsParameterProvenance.MarkRestored(rows, target, now);
        await userContext.SaveChangesAsync();

        logger.LogInformation("User {UserId} restored FSRS parameters of {CardType} cards from history row {HistoryId} ({Source})",
                              userId, cardType.Value, id, target.Source);
        await recomputeJob.RecomputeMemoryStates(userId, cardType.Value);
        await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(await BuildParametersResponseAsync<FsrsParametersResponse>(settings, userId, cardType.Value));
    }

    private async Task<T> BuildParametersResponseAsync<T>(FsrsParameterBlock? settings, string userId, CardType cardType) where T : FsrsParametersResponse, new()
    {
        var (parameters, version) = FsrsSettingsHelper.ResolveParameters(settings);
        var desiredRetention = GetDesiredRetention(settings);
        var rows = await FsrsParameterProvenance.Ordered(userContext, userId, cardType).AsNoTracking().ToListAsync();
        return new T
        {
            Parameters = SerializeParametersCsv(parameters),
            IsDefault = IsSettingsDefault(parameters, desiredRetention),
            DesiredRetention = desiredRetention,
            Version = (int)version,
            DefaultParameters = FsrsVersions.DefaultParameters(version),
            Source = settings?.ParametersSource ?? FsrsParametersSource.Default,
            FittedAtUtc = settings?.ParametersFittedAtUtc,
            FittedReviewCount = settings?.ParametersFittedReviewCount ?? 0,
            AutoOptimise = settings?.AutoOptimise ?? true,
            AutoOptimiseCheckedAtUtc = settings?.AutoOptimiseAttemptedAtUtc,
            AutoOptimiseOutcome = settings?.AutoOptimiseLastOutcome ?? FsrsAutoOptimiseOutcome.None,
            UndoHistoryId = FsrsParameterProvenance.UndoTarget(rows)?.Id
        };
    }

    /// <summary>Compares at the precision the settings page shows, since every save echoes back the rounded CSV it was served.</summary>
    private static bool SameDisplayedParameters(double[] next, double[] current)
        => SerializeParametersCsv(next.Length == 0 ? FsrsVersions.DefaultParameters(FsrsVersions.Unoptimised) : next) == SerializeParametersCsv(current);

    /// <summary>Corrected grades are a new history for every card type, so the nightly refit may run on them without waiting for growth. Does not save.</summary>
    private async Task ResetAutoOptimiseClock(string userId)
    {
        foreach (var cardType in Enum.GetValues<CardType>())
        {
            if (await FsrsSettingsHelper.FindParameterBlockAsync(userContext, userId, cardType) is { } settings)
                FsrsParameterProvenance.StampAttempt(settings, null, 0, FsrsAutoOptimiseOutcome.None);
        }
    }

    [HttpGet("settings/health")]
    [SwaggerOperation(Summary = "FSRS review-history health check",
                      Description = "Pre-optimize sanity report: review count, grade distribution, same-day reviews, "
                                    + "imported-history breakdown, and grade-usage patterns that corrupt parameter training.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> GetHealth([FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        // Loaded into memory (like the optimizer) so the same-day grouping stays provider-agnostic
        // across Postgres and the SQLite integration harness. Health reads the user's whole grading
        // history, so removed cards' reviews count too.
        var logs = await CardArchiveService.LoadAllReviewsAsync(userContext, userId, cardType);
        return Results.Ok(FsrsOptimisationService.ComputeHealth(logs));
    }

    [HttpPost("settings/remap-hard")]
    [EnableRateLimiting("compute")]
    [SwaggerOperation(Summary = "Remap historical Hard ratings to Again",
                      Description = "Repair for the 'Hard means I failed' pattern: rewrites Hard reviews to Again "
                                    + "(optionally within a date range) and reschedules so parameter training is not biased.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IResult> RemapHardReviews(RemapHardReviewsRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        var query = userContext.FsrsReviewLogs
            .Where(r => r.Card.UserId == userId && r.Rating == FsrsRating.Hard);

        if (request.From.HasValue)
        {
            var from = DateTime.SpecifyKind(request.From.Value, DateTimeKind.Utc);
            query = query.Where(r => r.ReviewDateTime >= from);
        }
        if (request.To.HasValue)
        {
            var to = DateTime.SpecifyKind(request.To.Value, DateTimeKind.Utc);
            query = query.Where(r => r.ReviewDateTime <= to);
        }

        List<CardType> remappedCardTypes = request.Reschedule
            ? await query.Select(r => r.Card.CardType).Distinct().OrderBy(t => t).ToListAsync()
            : [];
        var toRemap = await query.ToListAsync();
        foreach (var log in toRemap)
            log.Rating = FsrsRating.Again;

        // The optimizer trains on archived history as well, so a repair that skipped it would leave the same
        // bias in the corpus it exists to remove.
        var remappedArchived = await RemapArchivedHardReviews(userId, request.From, request.To);

        if (toRemap.Count > 0 || remappedArchived > 0)
        {
            await ResetAutoOptimiseClock(userId);
            await userContext.SaveChangesAsync();
        }

        foreach (var cardType in remappedCardTypes)
            await RescheduleWithStoredParameters(userId, cardType);
        await sessionService.BumpStudyOverviewVersion(userId);

        logger.LogInformation("User remapped Hard→Again reviews: UserId={UserId}, Count={Count}, Archived={Archived}, Rescheduled={Rescheduled}",
                              userId, toRemap.Count, remappedArchived, request.Reschedule && toRemap.Count > 0);

        return Results.Ok(new
                          {
                              remapped = toRemap.Count + remappedArchived,
                              rescheduled = request.Reschedule && toRemap.Count > 0
                          });
    }

    /// <summary>Rewrites Hard to Again inside archived history blobs. Does not save.</summary>
    private async Task<int> RemapArchivedHardReviews(string userId, DateTime? from, DateTime? to)
    {
        var rows = await userContext.FsrsCardArchives
                                    .Where(a => a.UserId == userId && a.ReviewCount > 0 && a.Logs != null && a.FirstReview != null)
                                    .ToListAsync();

        var remapped = 0;

        foreach (var row in rows)
        {
            var (reviews, corrupt) = CardArchiveService.ReadReviews(row);
            if (corrupt)
                continue;

            var changed = 0;
            var rewritten = reviews.Select(r =>
            {
                if (r.Rating != FsrsRating.Hard) return r;
                if (from.HasValue && r.ReviewDateTime < DateTime.SpecifyKind(from.Value, DateTimeKind.Utc)) return r;
                if (to.HasValue && r.ReviewDateTime > DateTime.SpecifyKind(to.Value, DateTimeKind.Utc)) return r;
                changed++;
                return r with { Rating = FsrsRating.Again };
            }).ToList();

            if (changed == 0)
                continue;

            var packed = ReviewLogPacker.Pack(rewritten, markTruncated: row.HistoryTruncated);
            row.Logs = packed.Logs;
            row.FirstReview = packed.FirstReview;
            row.HistoryTruncated = packed.Truncated;
            remapped += changed;
        }

        return remapped;
    }

    [HttpPost("settings/recompute")]
    [EnableRateLimiting("compute")]
    [SwaggerOperation(Summary = "Recompute FSRS scheduling",
                      Description = "Recompute scheduling for all cards of one type (words by default) using that type's stored settings (or defaults).")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> RecomputeParameters([FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
        {
            return Results.Unauthorized();
        }

        await RescheduleWithStoredParameters(userId, cardType);
        await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(new { success = true });
    }

    private async Task RescheduleWithStoredParameters(string userId, CardType cardType)
    {
        var userSettings = await LoadUserSettings(userId);
        var block = await FsrsSettingsHelper.ParameterBlockFor(userContext, userId, cardType, userSettings);
        var studySettings = GetStudySettings(userSettings);
        await recomputeJob.RecomputeUserSrs(userId, cardType, GetParameters(block), GetDesiredRetention(block),
                                            studySettings.LoadBalancing, BuildEasyDaysPolicy(studySettings));
    }

    [HttpPost("settings/recompute-batch")]
    [EnableRateLimiting("compute")]
    [SwaggerOperation(Summary = "Recompute FSRS scheduling batch",
                      Description = "Recompute scheduling in batches for progress tracking.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> RecomputeParametersBatch([FromQuery] long lastCardId = 0, [FromQuery] int batchSize = 500,
                                                        [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null)
        {
            return Results.Unauthorized();
        }

        if (batchSize < 1 || batchSize > 2000)
        {
            batchSize = 500;
        }

        var userSettings = await LoadUserSettings(userId);
        var block = await FsrsSettingsHelper.ParameterBlockFor(userContext, userId, cardType, userSettings);
        var studySettings = GetStudySettings(userSettings);
        var result = await recomputeJob.RecomputeUserSrsBatch(userId, cardType, GetParameters(block), GetDesiredRetention(block), lastCardId, batchSize,
                                                              studySettings.LoadBalancing, null, BuildEasyDaysPolicy(studySettings));
        await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(result);
    }

    [HttpPost("set-vocabulary-state")]
    [EnableRateLimiting("srs")]
    [SwaggerOperation(Summary = "Set vocabulary state",
                      Description = "Set vocabulary state to neverForget or blacklist.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IResult> SetVocabularyState(SetVocabularyStateRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (!debounceService.TryAcquire("state", userId, CardKey.ForWord(request.WordId, request.ReadingIndex)))
        {
            return DebouncedResponse("srs-debounce-state");
        }

        var card = await userContext.WordCards.FirstOrDefaultAsync(c =>
                                                                       c.UserId == userId &&
                                                                       c.WordId == request.WordId &&
                                                                       c.ReadingIndex == request.ReadingIndex);

        switch (request.State)
        {
            case "neverForget-add":
                if (card == null)
                {
                    card = new FsrsCard(userId, request.WordId, request.ReadingIndex,
                                        due: DateTime.UtcNow,
                                        lastReview: DateTime.UtcNow,
                                        state: FsrsState.Mastered) { Source = CardSource.ManualSingle };
                    await userContext.FsrsCards.AddAsync(card);
                }
                else
                {
                    card.State = FsrsState.Mastered;
                }

                await WordFormHelper.RemoveRedundantKanaSrsCards(userContext, wordFormCache, userId, request.WordId, request.ReadingIndex);

                break;

            case "neverForget-remove":
                if (card != null && card.State == FsrsState.Mastered)
                    await ReleaseCard(card);
                break;

            case "blacklist-add":
                if (card == null)
                {
                    card = new FsrsCard(userId, request.WordId, request.ReadingIndex,
                                        state: FsrsState.Blacklisted) { Source = CardSource.ManualSingle };
                    await userContext.FsrsCards.AddAsync(card);
                }
                else
                {
                    card.State = FsrsState.Blacklisted;
                }

                break;

            case "blacklist-remove":
                if (card != null && card.State == FsrsState.Blacklisted)
                {
                    await ReleaseCard(card);
                }
                else if (card == null)
                {
                    // Check if blacklisted via WordSet (two queries — separate DbContexts)
                    var blacklistedSetIds = await userContext.UserWordSetStates
                        .Where(uwss => uwss.UserId == userId && uwss.State == WordSetStateType.Blacklisted)
                        .Select(uwss => uwss.SetId)
                        .ToListAsync();

                    var isSetBlacklisted = blacklistedSetIds.Count > 0 &&
                        await context.WordSetMembers
                            .AnyAsync(wsm => blacklistedSetIds.Contains(wsm.SetId) &&
                                             wsm.WordId == request.WordId &&
                                             wsm.ReadingIndex == request.ReadingIndex);

                    if (isSetBlacklisted)
                    {
                        // Create FsrsCard to override set blacklist
                        card = new FsrsCard(userId, request.WordId, request.ReadingIndex,
                                            state: FsrsState.Learning) { Source = CardSource.ManualSingle };
                        await userContext.FsrsCards.AddAsync(card);
                    }
                }
                break;

            case "suspend-add":
                if (card == null)
                {
                    card = new FsrsCard(userId, request.WordId, request.ReadingIndex,
                                        state: FsrsState.Suspended) { Source = CardSource.ManualSingle };
                    await userContext.FsrsCards.AddAsync(card);
                }
                else if (card.State != FsrsState.Suspended)
                {
                    card.State = FsrsState.Suspended;
                }

                break;

            case "suspend-remove":
                if (card != null && card.State == FsrsState.Suspended)
                {
                    await ReleaseCard(card);
                }

                break;

            default:
                if (!await ApplyCommonCardAction(userId, card, request.State, request.RestoreDue))
                    return Results.BadRequest($"Invalid state: {request.State}");
                break;
        }

        // Only a card this request just created can carry archived history back; an existing one already has it.
        var autoRestored = await CardRestoreService.AutoRestoreAsync(
            userContext, userId, card is { CardId: 0 } ? [card] : []);

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        try
        {
            await userContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return Results.Conflict(new { error_message = "This word's state was just changed by another request. Duplicate ignored." });
        }
        await sessionService.BumpStudyOverviewVersion(userId);

        if (autoRestored > 0)
            await MarkReviewRollupDirty(userId);

        logger.LogInformation("User set vocabulary state: WordId={WordId}, ReadingIndex={ReadingIndex}, State={State}",
                              request.WordId, request.ReadingIndex, request.State);
        return Results.Json(new { success = true, autoRestored });
    }

    private Task MarkReviewRollupDirty(string userId)
        => ReviewRollupHelper.MarkDirtyAndQueue(userContext, backgroundJobs, userId);

    /// <summary>Lifts a terminal state; a card the quick action itself created (no reviews) goes back to unseen.</summary>
    private async Task<bool> ReleaseCard(FsrsCard card)
    {
        var hasReviews = await userContext.FsrsReviewLogs.AnyAsync(l => l.CardId == card.CardId);
        return ReleaseCard(card, hasReviews);
    }

    private static FsrsState HeldStateOf(string action)
        => action.StartsWith("neverForget", StringComparison.Ordinal) ? FsrsState.Mastered
            : action.StartsWith("blacklist", StringComparison.Ordinal) ? FsrsState.Blacklisted
            : FsrsState.Suspended;

    private async Task<int> ReleaseHeldCards(IEnumerable<FsrsCard> cards, FsrsState held)
    {
        var releasing = cards.Where(c => c.State == held).ToList();
        var releasingIds = releasing.Select(c => c.CardId).ToList();
        var reviewed = (await userContext.FsrsReviewLogs
                                         .Where(l => releasingIds.Contains(l.CardId))
                                         .Select(l => l.CardId)
                                         .Distinct()
                                         .ToListAsync()).ToHashSet();

        foreach (var card in releasing)
            ReleaseCard(card, reviewed.Contains(card.CardId));
        return releasing.Count;
    }

    private bool ReleaseCard(FsrsCard card, bool hasReviews)
    {
        if (hasReviews)
        {
            RestoreCardState(card);
            return false;
        }

        userContext.FsrsCards.Remove(card);
        return true;
    }

    private static void RestoreCardState(FsrsCard card)
    {
        if (card.Stability is > 0)
        {
            card.State = FsrsState.Review;
        }
        else
        {
            card.State = FsrsState.Learning;
            card.Step = 0;
        }

        card.Due = DateTime.UtcNow;
    }

    private static void ResetCardSchedule(FsrsCard card)
    {
        card.State = FsrsState.Learning;
        card.Step = 0;
        card.Stability = null;
        card.Difficulty = null;
        card.StabilityFast = null;
        card.Due = DateTime.UtcNow;
        card.LastReview = null;
        card.Lapses = 0;
    }

    /// <summary>The quick actions every card type shares; false for any other state. Each is a no-op without a card.</summary>
    private async Task<bool> ApplyCommonCardAction(string userId, FsrsCard? card, string state, DateTime? restoreDue)
    {
        switch (state)
        {
            case "forget-add":
                if (card != null)
                    await ForgetCards(userId, [card], CardArchiveReason.Forget);
                return true;

            case "bury-add":
                if (card != null)
                    card.Due = BuryDue(DateTime.UtcNow, GetStudySettings(await LoadUserSettings(userId)).Timezone);
                return true;

            case "bury-remove":
                if (card != null)
                    UnburyCard(card, restoreDue);
                return true;

            case "reset-schedule" or "clear-lapses":
                if (card != null)
                    ApplyScheduleEdit(card, state);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Null for a state other than reset-schedule or clear-lapses; otherwise how many cards changed.</summary>
    private static int? ApplyBulkScheduleEdit(IEnumerable<FsrsCard> cards, string state)
    {
        if (state is not ("reset-schedule" or "clear-lapses"))
            return null;

        var changed = 0;
        foreach (var card in cards)
        {
            if (ApplyScheduleEdit(card, state))
                changed++;
        }

        return changed;
    }

    /// <summary>False when clearing lapses on a card that has none.</summary>
    private static bool ApplyScheduleEdit(FsrsCard card, string state)
    {
        if (state == "reset-schedule")
        {
            ResetCardSchedule(card);
            return true;
        }

        if (card.Lapses <= 0)
            return false;
        card.Lapses = 0;
        return true;
    }

    /// <summary>Burying only pushes a card forward, so a restore date later than the current due is not a restore and is discarded.</summary>
    private static void UnburyCard(FsrsCard card, DateTime? restoreDue)
    {
        var restored = restoreDue?.ToUniversalTime();
        card.Due = restored < card.Due ? restored.Value : DateTime.UtcNow;
    }

    private async Task ForgetCards(string userId, IReadOnlyList<FsrsCard> cards, CardArchiveReason reason)
    {
        await CardArchiveService.ArchiveCardsAsync(userContext, userId, cards, reason);
        userContext.FsrsCards.RemoveRange(cards);
    }

    /// <summary>Puts the cards into <paramref name="target"/> and builds unsaved cards for the requested keys that have none.</summary>
    private static (int Changed, List<FsrsCard> Created) HoldCards(string userId, IReadOnlyCollection<FsrsCard> cards, IEnumerable<CardKey> requested,
                                                                   FsrsState target, CardSource source)
    {
        var changed = 0;
        foreach (var card in cards.Where(c => c.State != target))
        {
            card.State = target;
            changed++;
        }

        var existing = cards.Select(CardKey.Of).ToHashSet();
        var created = requested.Where(existing.Add).Select(key => NewHeldCard(userId, key, source, target)).ToList();
        return (changed, created);
    }

    /// <summary>A card created by a quick action in <paramref name="state"/>; a mastered one counts as reviewed now.</summary>
    private static FsrsCard NewHeldCard(string userId, CardKey key, CardSource source, FsrsState state)
    {
        var card = FsrsCard.For(userId, key, state);
        if (state == FsrsState.Mastered)
            card.LastReview = card.Due;
        card.Source = source;
        return card;
    }

    [HttpPost("set-vocabulary-state-bulk")]
    [SwaggerOperation(Summary = "Set vocabulary state for multiple cards",
                      Description = "Applies one state action to a list of cards in a single request.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> SetVocabularyStateBulk(BulkSetVocabularyStateRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (request.Items.Count == 0)
            return Results.BadRequest("No cards specified.");
        if (request.Items.Count > 10000)
            return Results.BadRequest("Too many cards in one request (max 10000).");

        // Two entries for one pair would insert the same new card twice and trip the unique index.
        var items = request.Items.DistinctBy(i => (i.WordId, i.ReadingIndex)).ToList();
        var requestedPairs = items.Select(i => (i.WordId, i.ReadingIndex)).ToHashSet();
        var wordIds = items.Select(i => i.WordId).Distinct().ToList();
        var cards = (await userContext.WordCards
                                      .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value))
                                      .ToListAsync())
                    .Where(c => requestedPairs.Contains(c.WordKey()))
                    .ToList();

        var affected = 0;
        var createdCards = new List<FsrsCard>();

        switch (request.State)
        {
            case "neverForget-add":
            case "blacklist-add":
            case "suspend-add":
            {
                var target = HeldStateOf(request.State);
                var (changed, held) = HoldCards(userId, cards, items.Select(i => CardKey.ForWord(i.WordId, i.ReadingIndex)), target,
                                                CardSource.MassAction);
                affected += changed;
                createdCards.AddRange(held);

                if (target == FsrsState.Mastered)
                {
                    // A kana form mastered alongside its kanji sibling in the same request is not created at
                    // all — the same policy the removal below applies to a live kana card. Keyed to the
                    // request's own items, not the whole collection: an explicitly mastered form only defers
                    // to a sibling this request also masters, never to a card in an unknown state.
                    var redundantCreated = await WordFormHelper.ArchiveRedundantImportCards(
                        userContext, wordFormCache, userId, createdCards,
                        items.Select(i => (i.WordId, i.ReadingIndex)).ToHashSet(), _ => []);
                    createdCards.RemoveAll(redundantCreated.Contains);

                    await WordFormHelper.RemoveRedundantKanaSrsCards(
                        userContext, wordFormCache, userId,
                        items.Select(i => (i.WordId, i.ReadingIndex)).ToList());
                }

                foreach (var created in createdCards)
                    await userContext.FsrsCards.AddAsync(created);
                affected += createdCards.Count;

                break;
            }

            case "neverForget-remove":
            case "blacklist-remove":
            case "suspend-remove":
            {
                affected += await ReleaseHeldCards(cards, HeldStateOf(request.State));
                break;
            }

            case "forget-add":
                await ForgetCards(userId, cards, CardArchiveReason.BulkForget);
                affected = cards.Count;
                break;

            default:
                if (ApplyBulkScheduleEdit(cards, request.State) is not { } edited)
                    return Results.BadRequest($"Invalid state: {request.State}");
                affected = edited;
                break;
        }

        var autoRestored = await CardRestoreService.AutoRestoreAsync(userContext, userId, createdCards);

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();
        await sessionService.BumpStudyOverviewVersion(userId);

        if (autoRestored > 0)
            await MarkReviewRollupDirty(userId);

        logger.LogInformation("User bulk set vocabulary state: State={State}, Requested={Requested}, Affected={Affected}",
                              request.State, items.Count, affected);
        return Results.Json(new { success = true, affectedCount = affected, autoRestored });
    }

    private IResult DebouncedResponse(string policy)
    {
        Response.Headers.RetryAfter = "1";
        RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", policy),
                                        new KeyValuePair<string, object?>("partition", "user"));
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }

    [HttpPost("mass-action/preview")]
    [SwaggerOperation(Summary = "Preview mass action",
                      Description = "Returns count and paginated list of cards matching the filters.")]
    public async Task<IResult> MassActionPreview(MassActionRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var validationError = ValidateMassAction(request, allowDelete: true, previewOnly: true);
        if (validationError != null) return Results.BadRequest(validationError);

        var query = await BuildMassActionQuery(userId, request, CardType.Word);
        var totalCount = await query.CountAsync();

        var limit = Math.Clamp(request.Limit, 1, 100);
        var offset = Math.Max(0, request.Offset);

        var cards = await query
            .OrderBy(c => c.Due)
            .ThenBy(c => c.CardId)
            .Skip(offset)
            .Take(limit)
            .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.State, c.Due, c.CreatedAt })
            .ToListAsync();

        var wordIds = cards.Select(c => c.WordId).Distinct().ToList();
        var formDict = await WordFormHelper.LoadWordForms(context, wordIds);
        var freqDict = await frequencySource.LoadFrequencies(context, wordIds);
        var words = await context.JMDictWords
            .AsNoTracking()
            .Include(w => w.Definitions.OrderBy(d => d.SenseIndex))
            .Where(w => wordIds.Contains(w.WordId))
            .ToDictionaryAsync(w => w.WordId);

        var result = cards.Select(c =>
        {
            var form = formDict.GetValueOrDefault((c.WordId, (short)c.ReadingIndex));
            var freq = freqDict.Resolve(c.WordId, (short)c.ReadingIndex);
            var mainDef = words.GetValueOrDefault(c.WordId)?.Definitions
                .FirstOrDefault()?.EnglishMeanings.FirstOrDefault();

            return new MassActionCardDto
            {
                WordId = c.WordId,
                ReadingIndex = (byte)c.ReadingIndex,
                Reading = form?.RubyText ?? form?.Text ?? "",
                MainDefinition = mainDef,
                FrequencyRank = freq.Rank,
                State = c.State,
                Due = c.Due,
                CreatedAt = c.CreatedAt
            };
        }).ToList();

        return Results.Ok(new PaginatedResponse<List<MassActionCardDto>>(result, totalCount, limit, offset));
    }

    [HttpPost("mass-action/execute")]
    [EnableRateLimiting("heavy")]
    [SwaggerOperation(Summary = "Execute mass action",
                      Description = "Applies the configured action to all matching cards.")]
    public async Task<IResult> MassActionExecute(MassActionRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var validationError = ValidateMassAction(request, allowDelete: true, previewOnly: false);
        if (validationError != null) return Results.BadRequest(validationError);

        var query = await BuildMassActionQuery(userId, request, CardType.Word);
        var affected = request.Action == "delete-cards"
            ? await ArchiveAndDeleteCards(userId, query)
            : await ApplyMassAction(userId, query, request.Action, request.TargetState, request.PushDays, request.StaggerBatchSize);
        if (affected == null) return Results.BadRequest($"Invalid action: {request.Action}");

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await sessionService.BumpStudyOverviewVersion(userId);

        logger.LogInformation("User executed mass action: Action={Action}, AffectedCount={Count}",
            request.Action, affected);

        return Results.Json(new { success = true, affectedCount = affected });
    }

    [HttpPost("composition-inference/preview")]
    [SwaggerOperation(Summary = "Preview composition inference",
                      Description = "Returns words that can be inferred as known via word-composition relationships with the user's already-known words.")]
    public async Task<IResult> CompositionInferencePreview(CompositionInferenceRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var inferred = await ComputeInferredPairs(userId, request.Direction);
        if (inferred == null) return Results.BadRequest($"Invalid direction: {request.Direction}");

        var (items, counts) = await CategorizeAndFilter(
            userId, inferred, request.ShowNew, request.ShowLearning, request.ShowMature);

        var total = items.Count;
        var limit = Math.Clamp(request.Limit, 1, 100);
        var offset = Math.Max(0, request.Offset);
        var page = items.Skip(offset).Take(limit).ToList();

        var dtos = await HydrateInferredPairs(userId, page.Select(p => (p.WordId, p.ReadingIndex)).ToList());
        var catByPair = page.ToDictionary(p => (p.WordId, p.ReadingIndex), p => p.Category);
        foreach (var d in dtos)
            d.Category = catByPair.GetValueOrDefault((d.WordId, d.ReadingIndex));

        return Results.Ok(new CompositionInferencePreviewResponse(
            dtos, total, limit, offset, counts.New, counts.Learning, counts.Mature));
    }

    [HttpPost("composition-inference/execute")]
    [EnableRateLimiting("heavy")]
    [SwaggerOperation(Summary = "Execute composition inference",
                      Description = "Marks all (or a specified subset of) inferred words as Mastered or Blacklisted.")]
    public async Task<IResult> CompositionInferenceExecute(CompositionInferenceExecuteRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        FsrsState target = request.TargetState switch
        {
            "mastered" => FsrsState.Mastered,
            "blacklisted" => FsrsState.Blacklisted,
            _ => (FsrsState)0
        };
        if (target == 0) return Results.BadRequest($"Invalid targetState: {request.TargetState}");

        List<(int WordId, byte ReadingIndex)> pairs;
        if (request.WordKeys is { Count: > 0 })
        {
            pairs = request.WordKeys
                .Select(k => (k.WordId, k.ReadingIndex))
                .Distinct()
                .ToList();
        }
        else
        {
            var inferred = await ComputeInferredPairs(userId, request.Direction);
            if (inferred == null) return Results.BadRequest($"Invalid direction: {request.Direction}");
            var (items, _) = await CategorizeAndFilter(
                userId, inferred, request.ShowNew, request.ShowLearning, request.ShowMature);
            pairs = items.Select(x => (x.WordId, x.ReadingIndex)).ToList();
        }

        if (pairs.Count == 0) return Results.Json(new { success = true, affectedCount = 0 });

        var wordIds = pairs.Select(p => p.WordId).Distinct().ToList();
        var existing = await userContext.WordCards
            .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value))
            .ToListAsync();
        var existingDict = existing.ToDictionary(c => c.WordKey());

        var batch = await cardBatches.BeginAsync(userId,
                                                 CardBatchDetails.Of(request.Direction == "components-to-compound"
                                                                         ? CardBatchKind.CompoundsOfKnown
                                                                         : CardBatchKind.PartsOfKnown),
                                                 target);
        var now = DateTime.UtcNow;
        var affected = 0;
        foreach (var (wid, ri) in pairs)
        {
            if (existingDict.TryGetValue((wid, ri), out var card))
            {
                if (card.State == target) continue;
                card.State = target;
                if (target == FsrsState.Mastered)
                {
                    card.Due = now;
                    card.LastReview = now;
                }
            }
            else
            {
                card = target == FsrsState.Mastered
                    ? new FsrsCard(userId, wid, ri, due: now, lastReview: now, state: FsrsState.Mastered)
                    : new FsrsCard(userId, wid, ri, state: FsrsState.Blacklisted);
                batch.Stamp([card]);
                await userContext.FsrsCards.AddAsync(card);
            }

            if (target == FsrsState.Mastered)
            {
                await WordFormHelper.RemoveRedundantKanaSrsCards(userContext, wordFormCache, userId, wid, ri);
            }
            affected++;
        }

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();
        await cardBatches.CompleteAsync(batch);
        await sessionService.BumpStudyOverviewVersion(userId);

        logger.LogInformation("User executed composition inference: Direction={Direction}, Target={Target}, Affected={Count}",
            request.Direction, target, affected);

        return Results.Json(new { success = true, affectedCount = affected });
    }

    private async Task<List<(int WordId, byte ReadingIndex)>?> ComputeInferredPairs(string userId, string direction)
    {
        var (known, blocked) = await LoadKnownAndBlockedSets(userId);

        if (known.Count == 0)
            return new List<(int, byte)>();

        if (direction == "compound-to-components")
        {
            var knownWordIds = known.Select(k => k.WordId).Distinct().ToList();
            var raw = await context.WordCompositions
                .AsNoTracking()
                .Where(c => knownWordIds.Contains(c.WordId) && !c.IsGrammatical)
                .Select(c => new { c.WordId, c.ReadingIndex, c.ComponentWordId, c.ComponentReadingIndex })
                .ToListAsync();

            return await ExcludeSettledForms(raw
                .Where(r => known.Contains((r.WordId, (byte)r.ReadingIndex)))
                .Select(r => (WordId: r.ComponentWordId, ReadingIndex: (byte)r.ComponentReadingIndex))
                .Distinct()
                .Where(p => !blocked.Contains(p))
                .OrderBy(p => p.WordId).ThenBy(p => p.ReadingIndex)
                .ToList());
        }

        if (direction == "components-to-compound")
        {
            var knownComponentIds = known.Select(k => k.WordId).Distinct().ToList();

            var candidatePairs = await context.WordCompositions
                .AsNoTracking()
                .Where(c => knownComponentIds.Contains(c.ComponentWordId) && !c.IsGrammatical)
                .Select(c => new { c.WordId, c.ReadingIndex })
                .Distinct()
                .ToListAsync();

            if (candidatePairs.Count == 0)
                return new List<(int, byte)>();

            var candidateWordIds = candidatePairs.Select(r => r.WordId).Distinct().ToList();
            var candidateSet = candidatePairs.Select(r => (r.WordId, r.ReadingIndex)).ToHashSet();

            var allRows = await context.WordCompositions
                .AsNoTracking()
                .Where(c => candidateWordIds.Contains(c.WordId) && !c.IsGrammatical)
                .Select(c => new { c.WordId, c.ReadingIndex, c.ComponentWordId, c.ComponentReadingIndex })
                .ToListAsync();

            return await ExcludeSettledForms(allRows
                .Where(r => candidateSet.Contains((r.WordId, r.ReadingIndex)))
                .GroupBy(r => (r.WordId, r.ReadingIndex))
                .Where(g => g.Count() >= 2
                            && g.All(r => known.Contains((r.ComponentWordId, (byte)r.ComponentReadingIndex))))
                .Select(g => (WordId: g.Key.WordId, ReadingIndex: (byte)g.Key.ReadingIndex))
                .Where(p => !blocked.Contains(p))
                .OrderBy(p => p.WordId).ThenBy(p => p.ReadingIndex)
                .ToList());
        }

        return null;
    }

    /// <summary>Word-set states and redundant forms carry no card of their own, so the card-based blocked set misses them.</summary>
    private async Task<List<(int WordId, byte ReadingIndex)>> ExcludeSettledForms(List<(int WordId, byte ReadingIndex)> pairs)
    {
        if (pairs.Count == 0) return pairs;

        var states = await currentUserService.GetKnownWordsState(pairs);
        return pairs
            .Where(p => !states.TryGetValue(p, out var s)
                        || !s.Any(x => x is KnownState.Mastered or KnownState.Blacklisted or KnownState.Redundant))
            .ToList();
    }

    private async Task<(List<(int WordId, byte ReadingIndex, string Category)> Items, (int New, int Learning, int Mature) Counts)>
        CategorizeAndFilter(string userId, List<(int WordId, byte ReadingIndex)> pairs,
                            bool showNew, bool showLearning, bool showMature)
    {
        if (pairs.Count == 0)
            return (new List<(int, byte, string)>(), (0, 0, 0));

        var wordIds = pairs.Select(p => p.WordId).Distinct().ToList();
        var cards = await userContext.WordCards
            .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value))
            .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.State, c.Due, c.LastReview })
            .ToListAsync();
        var cardDict = cards.ToDictionary(c => (c.WordId, c.ReadingIndex));

        string Categorize((int WordId, byte ReadingIndex) p)
        {
            if (!cardDict.TryGetValue(p, out var c) || c.State == FsrsState.New)
                return "new";
            if (c.State == FsrsState.Review && KnownWordRules.IsMatureInterval(c.Due, c.LastReview))
                return "mature";
            return "learning";
        }

        var categorized = pairs
            .Select(p => (p.WordId, p.ReadingIndex, Category: Categorize(p)))
            .ToList();

        var counts = (
            New: categorized.Count(x => x.Category == "new"),
            Learning: categorized.Count(x => x.Category == "learning"),
            Mature: categorized.Count(x => x.Category == "mature")
        );

        var allowed = new HashSet<string>();
        if (showNew) allowed.Add("new");
        if (showLearning) allowed.Add("learning");
        if (showMature) allowed.Add("mature");

        var filtered = categorized.Where(x => allowed.Contains(x.Category)).ToList();
        if (filtered.Count == 0)
            return (new List<(int, byte, string)>(), counts);

        var filteredWordIds = filtered.Select(x => x.WordId).Distinct().ToList();
        var freqDict = await WordFormHelper.LoadWordFormFrequencies(context, filteredWordIds);

        var items = filtered
            .Select(x =>
            {
                var rank = freqDict.GetValueOrDefault((x.WordId, (short)x.ReadingIndex))?.FrequencyRank ?? 0;
                return (x.WordId, x.ReadingIndex, x.Category, Rank: rank);
            })
            .OrderBy(x => x.Rank <= 0)
            .ThenBy(x => x.Rank)
            .ThenBy(x => x.WordId)
            .ThenBy(x => x.ReadingIndex)
            .Select(x => (x.WordId, x.ReadingIndex, x.Category))
            .ToList();

        return (items, counts);
    }

    private async Task<(HashSet<(int WordId, byte ReadingIndex)> Known, HashSet<(int WordId, byte ReadingIndex)> Blocked)>
        LoadKnownAndBlockedSets(string userId)
    {
        var raw = await userContext.WordCards
            .Where(c => c.UserId == userId
                        && (c.State == FsrsState.Mastered
                            || c.State == FsrsState.Blacklisted
                            || (c.State == FsrsState.Review && c.LastReview != null)))
            .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.State, c.Due, c.LastReview })
            .ToListAsync();

        var known = new HashSet<(int, byte)>();
        var blocked = new HashSet<(int, byte)>();

        foreach (var c in raw)
        {
            var pair = (c.WordId, c.ReadingIndex);
            if (c.State == FsrsState.Mastered)
            {
                known.Add(pair);
                blocked.Add(pair);
            }
            else if (c.State == FsrsState.Blacklisted)
            {
                blocked.Add(pair);
            }
            else if (KnownWordRules.IsMatureInterval(c.Due, c.LastReview))
            {
                known.Add(pair);
            }
        }

        return (known, blocked);
    }

    private async Task<List<MassActionCardDto>> HydrateInferredPairs(
        string userId, List<(int WordId, byte ReadingIndex)> pairs)
    {
        if (pairs.Count == 0) return new List<MassActionCardDto>();
        var wordIds = pairs.Select(p => p.WordId).Distinct().ToList();

        var formDict = await WordFormHelper.LoadWordForms(context, wordIds);
        var freqDict = await frequencySource.LoadFrequencies(context, wordIds);
        var words = await context.JMDictWords
            .AsNoTracking()
            .Include(w => w.Definitions.OrderBy(d => d.SenseIndex))
            .Where(w => wordIds.Contains(w.WordId))
            .ToDictionaryAsync(w => w.WordId);

        var cardStates = await userContext.WordCards
            .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value))
            .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.State })
            .ToListAsync();
        var stateDict = cardStates
            .ToDictionary(c => (c.WordId, c.ReadingIndex), c => c.State);

        return pairs.Select(p =>
        {
            var form = formDict.GetValueOrDefault((p.WordId, (short)p.ReadingIndex));
            var freq = freqDict.Resolve(p.WordId, (short)p.ReadingIndex);
            var mainDef = words.GetValueOrDefault(p.WordId)?.Definitions
                .FirstOrDefault()?.EnglishMeanings.FirstOrDefault();
            var state = stateDict.GetValueOrDefault((p.WordId, p.ReadingIndex), (FsrsState)0);
            return new MassActionCardDto
            {
                WordId = p.WordId,
                ReadingIndex = p.ReadingIndex,
                Reading = form?.RubyText ?? form?.Text ?? "",
                MainDefinition = mainDef,
                FrequencyRank = freq.Rank,
                State = state,
                Due = default,
                CreatedAt = default,
            };
        }).ToList();
    }

    private async Task<IQueryable<FsrsCard>> BuildMassActionQuery(string userId, MassActionRequest request, CardType cardType)
    {
        var query = await FilterCards(userContext.CardsOfType(cardType).Where(c => c.UserId == userId), userId, CardQueryFilter.Of(request));
        return ScopeToAction(query, request.Action, cardType);
    }

    /// <summary>Restoring kanji only touches held cards; restoring words resets every matching card.</summary>
    private static IQueryable<FsrsCard> ScopeToAction(IQueryable<FsrsCard> query, string action, CardType cardType) => action switch
    {
        "clear-lapses" => query.Where(c => c.Lapses > 0),
        "restore-state" when cardType == CardType.Kanji => query.Where(c => HeldKanjiStates.Contains(c.State)),
        _ => query
    };

    private sealed record CardQueryFilter(int[]? StateFilter, string? DateType, DateOnly? DateFrom, DateOnly? DateTo,
                                          int? MinLapses, int? MaxLapses)
    {
        public static CardQueryFilter Of(CardFilter filter)
            => new(filter.StateFilter, filter.DateType, filter.DateFrom, filter.DateTo, (filter as ILapseRangeFilter)?.MinLapses,
                   (filter as ILapseRangeFilter)?.MaxLapses);

        public bool IsSet => StateFilter is { Length: > 0 }
                             || DateType != null && (DateFrom.HasValue || DateTo.HasValue)
                             || MinLapses.HasValue
                             || MaxLapses.HasValue;

        public string? Validate()
        {
            if (StateFilter != null && StateFilter.Any(s => !Enum.IsDefined((FsrsState)s)))
                return "Invalid state filter.";

            if (DateType is not (null or "created" or "due" or "lastReview"))
                return $"Invalid date type: {DateType}";

            if (DateFrom.HasValue && DateTo.HasValue && DateFrom > DateTo)
                return "DateFrom must not be after DateTo.";

            if (MinLapses is < 0 || MaxLapses is < 0 || MinLapses > MaxLapses)
                return "Lapse limits must not be negative, and MinLapses must not exceed MaxLapses.";

            return null;
        }
    }

    private async Task<IQueryable<FsrsCard>> FilterCards(IQueryable<FsrsCard> query, string userId, CardQueryFilter filter)
    {
        if (filter.StateFilter is { Length: > 0 })
        {
            var states = filter.StateFilter.Select(s => (FsrsState)s).ToList();
            query = query.Where(c => states.Contains(c.State));
        }

        if (filter.MinLapses is { } min)
            query = query.Where(c => c.Lapses >= min);

        if (filter.MaxLapses is { } max)
            query = query.Where(c => c.Lapses <= max);

        if (filter.DateType is "created" or "due" or "lastReview")
        {
            var timezone = GetStudySettings(await LoadUserSettings(userId)).Timezone;
            if (filter.DateFrom.HasValue)
            {
                var from = FsrsSettingsHelper.LocalDateStartUtc(filter.DateFrom.Value, timezone);
                query = filter.DateType switch
                {
                    "created" => query.Where(c => c.CreatedAt >= from),
                    "due" => query.Where(c => c.Due >= from),
                    _ => query.Where(c => c.LastReview >= from)
                };
            }

            if (filter.DateTo.HasValue)
            {
                var to = FsrsSettingsHelper.LocalDateStartUtc(filter.DateTo.Value.AddDays(1), timezone);
                query = filter.DateType switch
                {
                    "created" => query.Where(c => c.CreatedAt < to),
                    "due" => query.Where(c => c.Due < to),
                    _ => query.Where(c => c.LastReview < to)
                };
            }
        }

        return query;
    }

    /// <summary>The archive rows commit in the delete's own transaction, since ExecuteDeleteAsync bypasses the change tracker.</summary>
    private async Task<int> ArchiveAndDeleteCards(string userId, IQueryable<FsrsCard> query)
    {
        await using var transaction = await userContext.Database.BeginTransactionAsync();
        await CardArchiveService.ArchiveByQueryAsync(userContext, userId, query, CardArchiveReason.MassAction);
        await userContext.SaveChangesAsync();
        var deleted = await query.ExecuteDeleteAsync();
        await transaction.CommitAsync();
        return deleted;
    }

    /// <summary>Null for an action it does not know. Staggered pushes and restore-state are all-or-nothing.</summary>
    private async Task<int?> ApplyMassAction(string userId, IQueryable<FsrsCard> query, string action, int? targetState, int? pushDays,
                                             int? staggerBatchSize)
    {
        int affected;

        switch (action)
        {
            case "change-state":
            {
                var target = (FsrsState)targetState!.Value;
                affected = target switch
                {
                    FsrsState.Learning => await query.ExecuteUpdateAsync(s => s
                        .SetProperty(c => c.State, FsrsState.Learning)
                        .SetProperty(c => c.Step, 0)
                        .SetProperty(c => c.Due, DateTime.UtcNow)),
                    _ => await query.ExecuteUpdateAsync(s => s.SetProperty(c => c.State, target))
                };
                break;
            }

            case "push-due":
            {
                var days = pushDays!.Value;

                if (staggerBatchSize is > 0)
                {
                    var cardIds = await query.OrderBy(c => c.Due).ThenBy(c => c.CardId).Select(c => c.CardId).ToListAsync();
                    var batchSize = staggerBatchSize.Value;
                    affected = 0;

                    await using var transaction = await userContext.Database.BeginTransactionAsync();
                    for (var i = 0; i < cardIds.Count; i += batchSize)
                    {
                        var batch = cardIds.GetRange(i, Math.Min(batchSize, cardIds.Count - i));
                        var totalDays = days + i / batchSize;

                        affected += await userContext.FsrsCards
                                                    .Where(c => c.UserId == userId && batch.Contains(c.CardId))
                                                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Due, c => c.Due.AddDays(totalDays)));
                    }

                    await transaction.CommitAsync();
                }
                else
                {
                    affected = await query.ExecuteUpdateAsync(s => s.SetProperty(c => c.Due, c => c.Due.AddDays(days)));
                }

                break;
            }

            case "reset-schedule":
                affected = await query.ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.State, FsrsState.Learning)
                    .SetProperty(c => c.Step, 0)
                    .SetProperty(c => c.Stability, (double?)null)
                    .SetProperty(c => c.Difficulty, (double?)null)
                    .SetProperty(c => c.StabilityFast, (double?)null)
                    .SetProperty(c => c.Due, DateTime.UtcNow)
                    .SetProperty(c => c.LastReview, (DateTime?)null)
                    .SetProperty(c => c.Lapses, 0));
                break;

            case "clear-lapses":
                affected = await query.ExecuteUpdateAsync(s => s.SetProperty(c => c.Lapses, 0));
                break;

            case "restore-state":
            {
                await using var transaction = await userContext.Database.BeginTransactionAsync();
                affected = await query.Where(c => c.Stability > 0)
                                      .ExecuteUpdateAsync(s => s
                                                              .SetProperty(c => c.State, FsrsState.Review)
                                                              .SetProperty(c => c.Due, DateTime.UtcNow));
                affected += await query.Where(c => c.Stability == null || c.Stability <= 0)
                                       .ExecuteUpdateAsync(s => s
                                                               .SetProperty(c => c.State, FsrsState.Learning)
                                                               .SetProperty(c => c.Step, 0)
                                                               .SetProperty(c => c.Due, DateTime.UtcNow));
                await transaction.CommitAsync();
                break;
            }

            default:
                return null;
        }

        return affected;
    }

    private static string? ValidateMassAction(MassActionRequest request, bool allowDelete, bool previewOnly)
    {
        var action = request.Action;
        var filter = CardQueryFilter.Of(request);
        if (action is not ("change-state" or "push-due" or "reset-schedule" or "restore-state" or "clear-lapses")
            && !(allowDelete && action == "delete-cards"))
            return $"Invalid action: {action}";

        if (filter.Validate() is { } filterError)
            return filterError;

        if (previewOnly)
            return null;

        if (action is "delete-cards" or "reset-schedule" or "restore-state" && !filter.IsSet)
            return "At least one filter is required for this action.";

        switch (action)
        {
            case "change-state":
                if (request.TargetState is not ((int)FsrsState.Learning or (int)FsrsState.Blacklisted
                    or (int)FsrsState.Mastered or (int)FsrsState.Suspended))
                    return "Invalid target state. Must be Learning, Blacklisted, Mastered, or Suspended.";
                break;

            case "push-due":
                if (request.PushDays is null or < -365 or > 365)
                    return "PushDays is required and must be between -365 and 365.";
                if (request.StaggerBatchSize is < 1 or > 10000)
                    return "StaggerBatchSize must be between 1 and 10000.";
                break;
        }

        return null;
    }

    private Task<UserFsrsSettings?> LoadUserSettings(string userId) => FsrsSettingsHelper.LoadAsync(userContext, userId);

    /// <summary>Only cards served by a rotating study batch carry a hint; grades from elsewhere leave the cursor alone.</summary>
    private async Task AdvanceNewCardCursor(string userId, CardKey key)
    {
        var nextDeckId = await sessionService.TakeNewCardCursorHint(userId, key.CursorHint);
        if (nextDeckId == null) return;

        var settings = userContext.UserFsrsSettings.Where(s => s.UserId == userId);
        var updated = key.Type switch
        {
            CardType.Word => await settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.NewCardCursorStudyDeckId, nextDeckId)),
            CardType.Kanji => await settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.KanjiNewCardCursorStudyDeckId, nextDeckId)),
            _ => throw new ArgumentOutOfRangeException(nameof(key), key.Type, "Unknown card type.")
        };
        if (updated == 0)
            userContext.UserFsrsSettings.Add(key.Type switch
            {
                CardType.Word => new UserFsrsSettings { UserId = userId, NewCardCursorStudyDeckId = nextDeckId },
                CardType.Kanji => new UserFsrsSettings { UserId = userId, KanjiNewCardCursorStudyDeckId = nextDeckId },
                _ => throw new ArgumentOutOfRangeException(nameof(key), key.Type, "Unknown card type.")
            });
    }

    private static bool AreParametersDefault(double[] parameters) => FsrsVersions.FollowsUnoptimised(parameters);

    private static bool IsDesiredRetentionDefault(double desiredRetention)
    {
        return Math.Abs(desiredRetention - FsrsConstants.DefaultDesiredRetention) < 1e-6;
    }

    private static bool IsSettingsDefault(double[] parameters, double desiredRetention)
    {
        return AreParametersDefault(parameters) && IsDesiredRetentionDefault(desiredRetention);
    }

    private static bool IsDesiredRetentionValid(double desiredRetention) => FsrsSettingsHelper.IsDesiredRetentionValid(desiredRetention);

    private static double[] GetParameters(FsrsParameterBlock? settings) => FsrsSettingsHelper.GetParameters(settings);

    private static double GetDesiredRetention(FsrsParameterBlock? settings) => FsrsSettingsHelper.GetDesiredRetention(settings);

    private static bool TryGetStoredParameters(FsrsParameterBlock? settings, out double[] parameters)
        => FsrsSettingsHelper.TryGetStoredParameters(settings, out parameters);

    private static bool TryParseParametersCsv(string? csv, out double[] parameters, out FsrsVersion version, out string error)
    {
        parameters = Array.Empty<double>();
        version = FsrsVersion.V6;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(csv))
        {
            error = "Parameters are required.";
            return false;
        }

        var parts = csv.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (FsrsVersions.FromParameterCount(parts.Length) is not { } parsedVersion)
        {
            error = $"Parameters must contain {FsrsVersions.ParameterCount(FsrsVersion.V6)} comma-separated values (FSRS-6) or {FsrsVersions.ParameterCount(FsrsVersion.V7)} (FSRS-7).";
            return false;
        }

        version = parsedVersion;
        var parsed = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                double.IsNaN(value) || double.IsInfinity(value))
            {
                error = $"Invalid parameter at position {i + 1}.";
                return false;
            }

            parsed[i] = value;
        }

        parameters = parsed;
        return true;
    }

    private static string SerializeParametersCsv(double[] parameters)
    {
        return string.Join(", ", parameters.Select(value => value.ToString("0.####", CultureInfo.InvariantCulture)));
    }


    private static DateTime BuryDue(DateTime utcNow, string? timezone)
        => ComputeLocalMidnightUtc(utcNow, timezone, daysAhead: 1).AddSeconds(1);

    private static DateTime ComputeLocalMidnightUtc(DateTime utcNow, string? timezone, int daysAhead)
        => FsrsSettingsHelper.LocalDayStartUtc(utcNow, timezone, daysAhead);

    private static StudySettingsDto GetStudySettings(UserFsrsSettings? settings) => FsrsSettingsHelper.GetStudySettings(settings);

    /// <summary>
    /// Builds a load balancer seeded from the user's currently-scheduled review load, so freshly fuzzed
    /// due dates settle on the least-busy day within their fuzz window. Returns null when load balancing
    /// is disabled, leaving the scheduler on plain random fuzz.
    /// </summary>
    private async Task<IFsrsLoadBalancer?> BuildLoadBalancer(string userId, StudySettingsDto studySettings, CardType cardType = CardType.Word)
    {
        if (!studySettings.LoadBalancing) return null;
        return await FsrsLoadBalancerSeeder.SeedAsync(userContext, userId,
                                                      ResolveOffsetHours(DateTime.UtcNow, studySettings.Timezone), cardType);
    }

    private static EasyDaysPolicy? BuildEasyDaysPolicy(StudySettingsDto studySettings)
        => FsrsSettingsHelper.BuildEasyDaysPolicy(studySettings, DateTime.UtcNow);

    private static double ResolveOffsetHours(DateTime utcNow, string? timezone)
        => FsrsSettingsHelper.ResolveOffsetHours(utcNow, timezone);

    private static TimeZoneInfo? ResolveTimeZone(string? timezone)
        => FsrsSettingsHelper.ResolveTimeZone(timezone);


    [HttpPost("reader-study-decks")]
    [SwaggerOperation(Summary = "Get user's study decks for the reader extension",
                      Description = "Returns all the user's study decks with their type. The extension uses the type to "
                                    + "classify deck membership and to offer only static word-list decks for manual adding.")]
    public async Task<IResult> GetReaderStudyDecks()
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var decks = await userContext.UserStudyDecks
            .AsNoTracking()
            .Where(sd => sd.UserId == userId && sd.IsActive && sd.DeckType != StudyDeckType.KanjiDynamic)
            .OrderBy(sd => sd.SortOrder)
            .Select(sd => new { sd.UserStudyDeckId, sd.Name, DeckType = (int)sd.DeckType })
            .ToListAsync();

        return Results.Ok(decks);
    }
}

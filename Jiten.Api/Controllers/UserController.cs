using Hangfire;
using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Api.Jobs;
using Jiten.Api.Middleware;
using Jiten.Api.Services;
using Jiten.Api.Services.ExternalMediaList;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using StackExchange.Redis;
using Swashbuckle.AspNetCore.Annotations;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WanaKanaShaapu;
using Jiten.Core.Utils;

namespace Jiten.Api.Controllers;

[ApiController]
[Route("api/user")]
[Authorize]
public partial class UserController(
    ICurrentUserService userService,
    JitenDbContext jitenContext,
    IDbContextFactory<JitenDbContext> contextFactory,
    UserDbContext userContext,
    IBackgroundJobClient backgroundJobs,
    IWordFormSiblingCache wordFormCache,
    IDerivationLinkCache derivationCache,
    IMemoryCache memoryCache,
    IConfiguration configuration,
    IConnectionMultiplexer redis,
    IDeckWordResolver deckWordResolver,
    IFrequencySourceResolver frequencySource,
    IDeckDownloadService downloadService,
    IExternalMediaListClient externalListClient,
    IUserLimitsService userLimits,
    IStudySessionService sessionService,
    Jiten.Api.Services.SmartDeck.ISmartDeckDirtyService smartDeckDirty,
    IProfileAccessService profileAccess,
    IProfileCacheService profileCache,
    IJitenPlusService jitenPlus,
    ICardBatchService cardBatches,
    IKnownWordAmountService knownWordAmounts,
    ICardChangeNotifier cardChanges,
    IKanjiDeckResolver kanjiDeckResolver,
    IKanjiKnowledgeService kanjiKnowledge,
    ILogger<UserController> logger) : ControllerBase
{
    private const int MaxAnkiTxtBytes = 50 * 1024 * 1024;

    private const int MaxAnkiTxtLines = 50_000;

    [GeneratedRegex("<[^<>]*>")]
    private static partial Regex AnkiMarkupRegex();

    private const int MaxBulkRestore = 2000;

    private const int MaxResolvePairs = 2000;

    private const int MaxResolveParsedPairs = 500;

    private const int MaxFormsPerResolvedWord = 8;

    private const int MaxSentenceImportItems = 500;

    private const int MaxUserExampleSentences = 200_000;

    private const int PurgeCardChunkSize = 2000;

    /// <summary>
    /// Get all known JMdict word IDs for the current user.
    /// </summary>
    [HttpGet("vocabulary/known-ids/amount")]
    public async Task<IResult> GetKnownWordAmount()
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var amounts = await knownWordAmounts.ComputeAsync(userId);
        amounts.ArchivedCards = await userContext.WordCardArchives.AsNoTracking().CountAsync(a => a.UserId == userId);

        return Results.Ok(amounts);
    }

    /// <summary>
    /// Get all known JMdict word IDs for the current user.
    /// </summary>
    [HttpGet("vocabulary/known-ids")]
    public async Task<IResult> GetKnownWordIds()
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var ids = await userContext.WordCards
                                   .AsNoTracking()
                                   .Where(uk => uk.UserId == userId)
                                   .Select(uk => new { WordId = uk.WordId!.Value, uk.ReadingIndex })
                                   .ToListAsync();


        return Results.Ok(ids);
    }

    /// <summary>
    /// Remove all known words for the current user.
    /// </summary>
    [HttpDelete("vocabulary/known-ids/clear")]
    public async Task<IResult> ClearKnownWordIds([FromServices] IOnboardingStore onboarding)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        // Deliberately not archived: this is a Danger Zone action behind an explicit confirm, archiving would
        // double-write the whole card table, and backup export already covers "I want this back".
        int removedLogs, removedCards;
        await using (var transaction = await userContext.Database.BeginTransactionAsync())
        {
            removedLogs = await userContext.FsrsReviewLogs
                                           .Where(rl => rl.Card.UserId == userId)
                                           .ExecuteDeleteAsync();
            removedCards = await userContext.FsrsCards
                                            .Where(c => c.UserId == userId)
                                            .ExecuteDeleteAsync();
            await userContext.CardBatches
                             .Where(b => b.UserId == userId)
                             .ExecuteDeleteAsync();
            await transaction.CommitAsync();
        }

        await onboarding.ForgetCheckResultsAsync(userId);

        if (removedCards == 0) return Results.Ok(new { removed = 0 });

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();
        backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserCoverage(userId));

        await MarkReviewRollupDirty(userId);

        logger.LogInformation("User cleared all known words: UserId={UserId}, RemovedCount={RemovedCount}, RemovedLogsCount={RemovedLogsCount}",
                              userId, removedCards, removedLogs);
        return Results.Ok(new { removed = removedCards, removedLogs });
    }

    /// <summary>
    /// Add known words for the current user. Per-spelling cards mark only the studied form; bare word IDs fall back
    /// to the most frequent form, widened by <c>FrequencyThreshold</c>.
    /// </summary>
    [HttpPost("vocabulary/import-from-ids")]
    public async Task<IResult> ImportWordsFromIds([FromBody] ImportFromIdsRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (request.Source is not (CardSource.Unknown or CardSource.JpdbImport or CardSource.WordListImport))
            return Results.BadRequest("Source must be JpdbImport, WordListImport or Unknown");

        var knownIds = (request.WordIds ?? []).Where(id => id > 0).Distinct().ToList();
        var blacklistedIds = (request.BlacklistedWordIds ?? []).Where(id => id > 0).Distinct().ToList();
        var suspendedIds = (request.SuspendedWordIds ?? []).Where(id => id > 0).Distinct().ToList();
        var cards = (request.Cards ?? [])
                    .Where(c => c.WordId > 0 && ParseImportState(c.State) != null)
                    .ToList();

        var allIds = knownIds.Union(blacklistedIds).Union(suspendedIds).Union(cards.Select(c => c.WordId)).ToList();
        if (allIds.Count == 0) return Results.BadRequest("No word IDs provided");

        var jmdictWords = await jitenContext.JMDictWords
                                            .AsNoTracking()
                                            .Where(w => allIds.Contains(w.WordId))
                                            .ToListAsync();

        if (jmdictWords.Count == 0) return Results.BadRequest("Invalid words provided");

        var jmdictWordIds = jmdictWords.Select(w => w.WordId).ToList();
        var jmdictWordIdSet = jmdictWordIds.ToHashSet();

        var formFrequencies = await jitenContext.WordFormFrequencies
                                                .AsNoTracking()
                                                .Where(wff => jmdictWordIds.Contains(wff.WordId))
                                                .ToListAsync();
        var formFreqsByWord = formFrequencies
            .GroupBy(wff => wff.WordId)
            .ToDictionary(g => g.Key, g => g.OrderBy(wff => wff.ReadingIndex).ToList());

        var cardWordIds = cards.Where(c => c.WordId <= int.MaxValue).Select(c => (int)c.WordId).Distinct().ToList();
        var formsByWord = cardWordIds.Count == 0
            ? new Dictionary<int, List<JmDictWordForm>>()
            : (await jitenContext.WordForms
                                 .AsNoTracking()
                                 .Where(wf => cardWordIds.Contains(wf.WordId))
                                 .ToListAsync())
              .GroupBy(wf => wf.WordId)
              .ToDictionary(g => g.Key, g => g.ToList());

        var alreadyKnown = await userContext.WordCards
                                            .AsNoTracking()
                                            .CountAsync(uk => uk.UserId == userId && jmdictWordIds.Contains(uk.WordId!.Value));

        var blacklistedSet = blacklistedIds.ToHashSet();
        var suspendedSet = suspendedIds.ToHashSet();

        var targets = new Dictionary<(int WordId, byte ReadingIndex), FsrsState>();

        foreach (var word in jmdictWords)
        {
            if (!knownIds.Contains(word.WordId) && !blacklistedSet.Contains(word.WordId) && !suspendedSet.Contains(word.WordId))
                continue;

            var state = blacklistedSet.Contains(word.WordId) ? FsrsState.Blacklisted
                      : suspendedSet.Contains(word.WordId)   ? FsrsState.Suspended
                      : FsrsState.Mastered;

            foreach (var i in GetReadingIndicesToImport(formFreqsByWord.GetValueOrDefault(word.WordId), request.FrequencyThreshold))
                AddImportTarget(targets, (word.WordId, (byte)i), state);
        }

        var unmatchedWords = new List<ImportSkippedWord>();
        var applyToExisting = new HashSet<(int WordId, byte ReadingIndex)>();
        foreach (var card in cards)
        {
            if (card.WordId > int.MaxValue || !jmdictWordIdSet.Contains((int)card.WordId))
            {
                unmatchedWords.Add(new ImportSkippedWord(card.WordId, card.Spelling, ImportSkipReason.NotInDictionary));
                continue;
            }

            var wordId = (int)card.WordId;

            var readingIndex = formsByWord.TryGetValue(wordId, out var forms) && forms.Any(f => f.Text == card.Spelling)
                ? ResolveReadingIndex(forms, card.Spelling)
                : (byte)GetReadingIndicesToImport(formFreqsByWord.GetValueOrDefault(wordId), null)[0];

            AddImportTarget(targets, (wordId, readingIndex), ParseImportState(card.State)!.Value);
            if (card.ApplyToExisting)
                applyToExisting.Add((wordId, readingIndex));
        }

        var updated = await ApplyStatesToExistingCards(userId, targets, applyToExisting);

        var now = DateTime.UtcNow;
        // A suspended card with a LastReview derives as Young and counts as known; the UI suspend path leaves it null.
        var targetCards = targets.Select(t => new FsrsCard(userId, t.Key.WordId, t.Key.ReadingIndex, due: now,
                                                           lastReview: t.Value == FsrsState.Suspended ? null : now, state: t.Value))
                                 .ToList();
        var seeded = await cardBatches.SeedAsync(userId, targetCards, CardBatchDetails.Of(ImportFromIdsKind(request.Source)));

        logger.LogInformation("User imported words from IDs: UserId={UserId}, AddedCount={AddedCount}, UpdatedCount={UpdatedCount}, SkippedCount={SkippedCount}, PrunedCount={PrunedCount}",
                              userId, seeded.Inserted, updated, alreadyKnown - updated, seeded.Pruned);
        return Results.Ok(new
                          {
                              added = seeded.Inserted, updated, skipped = alreadyKnown - updated, pruned = seeded.Pruned,
                              unmatched = unmatchedWords.Count, unmatchedWords = ImportSkippedWord.Cap(unmatchedWords)
                          });
    }

    private async Task<int> ApplyStatesToExistingCards(string userId, Dictionary<(int WordId, byte ReadingIndex), FsrsState> targets,
                                                       HashSet<(int WordId, byte ReadingIndex)> keys)
    {
        if (keys.Count == 0) return 0;

        var wordIds = keys.Select(k => k.WordId).Distinct().ToList();
        var scheduled = (await userContext.WordCards
                                          .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value)
                                                      && c.State != FsrsState.Mastered && c.State != FsrsState.Blacklisted
                                                      && c.State != FsrsState.Suspended)
                                          .ToListAsync())
                        .Where(c => keys.Contains((c.RequireWordId(), c.ReadingIndex)))
                        .ToList();

        foreach (var card in scheduled)
            card.State = targets[(card.RequireWordId(), card.ReadingIndex)];

        await userContext.SaveChangesAsync();
        return scheduled.Count;
    }

    private static CardBatchKind ImportFromIdsKind(CardSource source) => source switch
    {
        CardSource.JpdbImport => CardBatchKind.JpdbKnownWords,
        CardSource.WordListImport => CardBatchKind.WordList,
        _ => CardBatchKind.WordIds
    };

    /// <summary>Blacklisted beats Suspended beats Mastered when the same form arrives with several states.</summary>
    private static void AddImportTarget(Dictionary<(int WordId, byte ReadingIndex), FsrsState> targets,
                                        (int WordId, byte ReadingIndex) key, FsrsState state)
    {
        if (!targets.TryGetValue(key, out var existing) || ImportStateRank(state) > ImportStateRank(existing))
            targets[key] = state;
    }

    private static int ImportStateRank(FsrsState state) => state switch
    {
        FsrsState.Blacklisted => 2,
        FsrsState.Suspended => 1,
        _ => 0
    };

    private static FsrsState? ParseImportState(string state) => state switch
    {
        "known" => FsrsState.Mastered,
        "blacklisted" => FsrsState.Blacklisted,
        "suspended" => FsrsState.Suspended,
        _ => null
    };

    private static List<int> GetReadingIndicesToImport(
        List<JmDictWordFormFrequency>? formFreqs,
        int? threshold)
    {
        if (formFreqs == null || formFreqs.Count <= 1)
            return [0];

        var bestRank = int.MaxValue;
        var bestIndex = 0;

        foreach (var ff in formFreqs)
        {
            if (ff.FrequencyRank > 0 && ff.FrequencyRank < bestRank)
            {
                bestRank = ff.FrequencyRank;
                bestIndex = ff.ReadingIndex;
            }
        }

        if (bestRank == int.MaxValue)
            return [0];

        var result = new List<int> { bestIndex };

        if (threshold == null)
            return result;

        foreach (var ff in formFreqs)
        {
            if (ff.ReadingIndex == bestIndex)
                continue;

            if (ff.FrequencyRank > 0 && ff.FrequencyRank <= bestRank + threshold.Value)
                result.Add(ff.ReadingIndex);
        }

        return result;
    }

    [HttpPost("vocabulary/import-jpdb-reviews")]
    [EnableRateLimiting("import-export")]
    public async Task<IResult> ImportJpdbReviews([FromBody] ImportJpdbReviewsRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (request.Cards == null || request.Cards.Count == 0)
            return Results.BadRequest("No cards provided");

        var distinctWordIds = request.Cards
            .Where(c => c.WordId is > 0 and <= int.MaxValue)
            .Select(c => (int)c.WordId).Distinct().ToList();

        var wordForms = await jitenContext.WordForms
                                          .AsNoTracking()
                                          .Where(wf => distinctWordIds.Contains(wf.WordId))
                                          .ToListAsync();

        var formsByWord = wordForms.GroupBy(wf => wf.WordId)
                                   .ToDictionary(g => g.Key, g => g.ToList());

        var existingCards = await userContext.WordCards
                                             .Where(c => c.UserId == userId && distinctWordIds.Contains(c.WordId!.Value))
                                             .ToDictionaryAsync(c => (c.RequireWordId(), (int)c.ReadingIndex));

        var existingCardIds = existingCards.Values.Select(c => c.CardId).ToList();
        // Tracked so we can update the rating of already-imported reviews on reimport (e.g. after a grade-mapping change),
        // instead of skipping them on a duplicate timestamp.
        var existingLogs = await userContext.FsrsReviewLogs
                                            .Where(l => existingCardIds.Contains(l.CardId))
                                            .ToListAsync();
        var existingLogMap = new Dictionary<(long CardId, DateTime ReviewDateTime), FsrsReviewLog>();
        foreach (var log in existingLogs)
            existingLogMap[(log.CardId, log.ReviewDateTime)] = log;

        var scheduler = await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, CardType.Word, enableFuzzing: false);

        var cardsToAdd = new List<FsrsCard>();
        var logsToAdd = new List<FsrsReviewLog>();
        var pendingLogKeys = new HashSet<(int WordId, int ReadingIndex, DateTime ReviewDateTime)>();
        var cardsToReplay = new List<FsrsCard>();
        var skippedWords = new List<ImportSkippedWord>();
        var spellingByCard = new Dictionary<FsrsCard, string>();
        int updatedLogs = 0;

        foreach (var jpdbCard in request.Cards)
        {
            if (jpdbCard.WordId is <= 0 or > int.MaxValue)
            {
                skippedWords.Add(new ImportSkippedWord(jpdbCard.WordId, jpdbCard.Spelling, ImportSkipReason.NotInDictionary));
                continue;
            }

            var wordId = (int)jpdbCard.WordId;
            if (!formsByWord.TryGetValue(wordId, out var forms))
            {
                skippedWords.Add(new ImportSkippedWord(wordId, jpdbCard.Spelling, ImportSkipReason.NotInDictionary));
                continue;
            }

            var validReviews = jpdbCard.Reviews
                .Where(r => MapJpdbGrade(r.Grade) != null)
                .OrderBy(r => r.Timestamp)
                .ToList();

            if (validReviews.Count == 0)
            {
                skippedWords.Add(new ImportSkippedWord(wordId, jpdbCard.Spelling, ImportSkipReason.NoReviews));
                continue;
            }

            byte readingIndex = ResolveReadingIndex(forms, jpdbCard.Spelling);
            var key = (wordId, (int)readingIndex);

            FsrsCard card;
            if (existingCards.TryGetValue(key, out var existingCard))
            {
                card = existingCard;
            }
            else
            {
                card = new FsrsCard(userId, wordId, readingIndex) { Source = CardSource.JpdbImport };
                cardsToAdd.Add(card);
                existingCards[key] = card;
                spellingByCard[card] = jpdbCard.Spelling;
            }

            foreach (var review in validReviews)
            {
                var reviewDt = DateTimeOffset.FromUnixTimeSeconds(review.Timestamp).UtcDateTime;
                var rating = MapJpdbGrade(review.Grade)!.Value;

                if (card.CardId > 0 && existingLogMap.TryGetValue((card.CardId, reviewDt), out var existingLog))
                {
                    if (existingLog.Rating != rating)
                    {
                        existingLog.Rating = rating;
                        updatedLogs++;
                    }

                    continue;
                }

                var pendingKey = (wordId, (int)readingIndex, reviewDt);
                if (!pendingLogKeys.Add(pendingKey))
                    continue;

                logsToAdd.Add(new FsrsReviewLog(card.CardId, rating, reviewDt) { Card = card });
            }

            cardsToReplay.Add(card);
        }

        var allJpdbCardKeys = cardsToReplay.Select(c => c.WordKey())
            .Concat(existingCards.Values.Select(c => c.WordKey()))
            .ToHashSet();

        var pendingByCard = logsToAdd.GroupBy(l => l.Card).ToDictionary(g => g.Key, g => g.ToList());

        var coveringByCard = await WordFormHelper.ArchiveRedundantImportCards(
            userContext, wordFormCache, userId, cardsToAdd, allJpdbCardKeys,
            card => pendingByCard.TryGetValue(card, out var logs)
                ? logs.Select(l => new PackedReview(l.Rating, l.ReviewDateTime, l.ReviewDuration)).ToList()
                : [],
            scheduler);

        var archivedRedundant = coveringByCard.Archived;

        if (coveringByCard.Count > 0)
        {
            foreach (var card in coveringByCard.Covering.Keys)
                skippedWords.Add(new ImportSkippedWord(card.RequireWordId(), spellingByCard.GetValueOrDefault(card, ""), ImportSkipReason.Redundant));
            cardsToAdd.RemoveAll(coveringByCard.Contains);
            cardsToReplay.RemoveAll(coveringByCard.Contains);
            logsToAdd.RemoveAll(l => coveringByCard.Contains(l.Card));
        }
        var skipped = skippedWords.Count;

        var restoredCards = await CardRestoreService.AutoRestoreAsync(
            userContext, userId, cardsToAdd, restoreSchedule: false,
            pendingReviewTimes: card => pendingByCard.TryGetValue(card, out var logs)
                ? logs.Select(l => l.ReviewDateTime)
                : []);

        var batch = await cardBatches.BeginAsync(userId, CardBatchDetails.Of(CardBatchKind.JpdbReviewHistory), null);
        batch.Stamp(cardsToAdd);

        if (cardsToAdd.Count > 0)
        {
            await userContext.FsrsCards.AddRangeAsync(cardsToAdd);
            await userContext.SaveChangesAsync();
        }

        foreach (var log in logsToAdd)
        {
            log.CardId = log.Card.CardId;
        }

        if (logsToAdd.Count > 0)
        {
            await userContext.FsrsReviewLogs.AddRangeAsync(logsToAdd);
            await userContext.SaveChangesAsync();
        }

        // Flush rating updates to existing logs so the AsNoTracking replay below reads them (no-op if already saved above)
        if (updatedLogs > 0)
            await userContext.SaveChangesAsync();

        // Replay all reviews for affected cards to compute state
        var replayCardIds = cardsToReplay.Where(c => c.CardId > 0).Select(c => c.CardId).ToList();
        var allLogs = await userContext.FsrsReviewLogs
                                       .AsNoTracking()
                                       .Where(l => replayCardIds.Contains(l.CardId))
                                       .OrderBy(l => l.ReviewDateTime)
                                       .ThenBy(l => l.ReviewLogId)
                                       .ToListAsync();
        var logsByCard = allLogs.GroupBy(l => l.CardId).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var card in cardsToReplay)
        {
            if (!logsByCard.TryGetValue(card.CardId, out var cardLogs) || cardLogs.Count == 0)
                continue;

            FsrsReplay.Recompute(card, cardLogs, scheduler, scheduler,
                                 preserveTerminalState: !request.OverwriteCardStates);
        }

        await userContext.SaveChangesAsync();

        var droppedFromArchive = await CardArchiveService.DropReviewsHeldLiveAsync(
            userContext, userId, cardsToReplay,
            card => logsByCard.TryGetValue(card.CardId, out var live) ? live.Select(l => l.ReviewDateTime) : []);
        if (droppedFromArchive > 0)
            await userContext.SaveChangesAsync();

        var pruned = await WordFormHelper.PruneRedundantForms(userContext, wordFormCache, userId, distinctWordIds);
        if (pruned > 0)
            await userContext.SaveChangesAsync();
        await cardBatches.CompleteAsync(batch);

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();
        backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserCoverage(userId));

        await MarkReviewRollupDirty(userId);

        logger.LogInformation(
                              "User imported JPDB reviews: UserId={UserId}, Cards={Cards}, Reviews={Reviews}, Updated={Updated}, Skipped={Skipped}, Archived={Archived}, Restored={Restored}, Pruned={Pruned}",
                              userId, cardsToReplay.Count, logsToAdd.Count, updatedLogs, skipped, archivedRedundant, restoredCards, pruned);
        return Results.Ok(new
                          {
                              cardsProcessed = cardsToReplay.Count, reviewsImported = logsToAdd.Count,
                              reviewsUpdated = updatedLogs, skipped, archivedRedundant, restoredCards, pruned,
                              skippedWords = ImportSkippedWord.Cap(skippedWords)
                          });
    }

    /// <summary>Anki's incoming reviews for a card, minus the ratings the import would refuse anyway.</summary>
    private static IReadOnlyList<PackedReview> AnkiHistoryOf(
        Dictionary<(int WordId, byte ReadingIndex), (FsrsCard Card, List<AnkiReviewLogImport> AllReviewLogs)> processedPairs,
        FsrsCard card)
        => processedPairs.TryGetValue(card.WordKey(), out var processed)
            ? processed.AllReviewLogs
                       .Where(l => l.Rating is >= FsrsRating.Again and <= FsrsRating.Easy)
                       .Select(l => new PackedReview(l.Rating, l.ReviewDateTime, l.ReviewDuration, l.State))
                       .ToList()
            : [];

    private static int ReviewCountAfterAnkiMerge(FsrsCard card, IReadOnlyList<PackedReview> incoming)
    {
        var knownReviewTimes = card.ReviewLogs.Select(l => ReviewLogPacker.TruncateToSecond(l.ReviewDateTime)).ToHashSet();
        return card.ReviewLogs.Count + incoming.Count(r => knownReviewTimes.Add(ReviewLogPacker.TruncateToSecond(r.ReviewDateTime)));
    }

    private static FsrsRating? MapJpdbGrade(string grade) => grade switch
    {
        "nothing" or "unknown" or "fail" or "something" => FsrsRating.Again,
        "hard" => FsrsRating.Hard,
        "okay" or "pass" => FsrsRating.Good,
        "easy" or "known" => FsrsRating.Easy,
        _ => null
    };

    /// <summary>FSRS-7 cannot read Anki's FSRS-6/SM-2 stability, so it replays the history or bridges from the interval; lapses stay as the import set them.</summary>
    private static void AdoptAnkiMemoryState(FsrsCard card, List<FsrsReviewLog> logs, FsrsScheduler scheduler)
    {
        var lapses = card.Lapses;
        if (logs.Count > 0)
        {
            FsrsReplay.Recompute(card, logs, scheduler, scheduler, preserveSchedule: true);
        }
        else if (card.Stability is > 0 and var interval)
        {
            var state = FsrsHelperV7.FromSm2(interval, Math.Min(scheduler.DesiredRetention, 0.99), scheduler.Parameters);
            card.Stability = state.Stability;
            card.Difficulty = state.Difficulty;
            card.StabilityFast = state.StabilityFast;
        }

        card.Lapses = lapses;
    }

    private static List<FsrsReviewLog> ToReviewLogs(IEnumerable<FsrsReviewLogExportDto> logs)
        => logs.Select(l => new FsrsReviewLog
                            {
                                Rating = l.Rating,
                                ReviewDateTime = DateTimeOffset.FromUnixTimeSeconds(l.ReviewDateTime).UtcDateTime,
                                ReviewDuration = l.ReviewDuration,
                                State = l.State
                            }).ToList();

    /// <summary>A recount above the stored value means the user cleared lapses, which must stay cleared.</summary>
    private static int LowerLapsesOnly(int stored, int recounted) => Math.Min(stored, recounted);

    private static int CountLapsesFromLogs(List<FsrsReviewLogExportDto> logs, FsrsScheduler scheduler)
        => FsrsReplay.CountLapses(ToReviewLogs(logs), scheduler);

    private static int CountLapsesFromLogs(IEnumerable<FsrsReviewLog> logs, FsrsScheduler scheduler)
        => FsrsReplay.CountLapses(logs.Select(l => new FsrsReviewLog
                                                   {
                                                       Rating = l.Rating, ReviewDateTime = l.ReviewDateTime,
                                                       ReviewDuration = l.ReviewDuration, State = l.State
                                                   })
                                      .ToList(),
                                  scheduler);

    public record ImportSkippedWord(long WordId, string Spelling, ImportSkipReason Reason)
    {
        public const int MaxReturned = 500;

        public static List<ImportSkippedWord> Cap(List<ImportSkippedWord> words) =>
            words.Count <= MaxReturned ? words : words.Take(MaxReturned).ToList();
    }

    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    public enum ImportSkipReason
    {
        NotInDictionary,
        NoReviews,
        Redundant
    }

    private static byte ResolveReadingIndex(List<JmDictWordForm> forms, string spelling)
    {
        var match = forms.FirstOrDefault(f => f.Text == spelling);
        if (match != null)
            return (byte)match.ReadingIndex;

        return 0;
    }

    [HttpGet("vocabulary/redundant-forms")]
    [SwaggerOperation(Summary = "List redundant vocabulary forms",
                      Description = "Returns the caller's cards that a Mastered sibling form already covers")]
    public async Task<IResult> GetRedundantForms()
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var found = await ComputeRedundantForms(userId);
        if (found.Count == 0)
            return Results.Ok(new { items = Array.Empty<RedundantFormDto>(), totalItems = 0 });

        var wordIds = found.Select(f => f.Card.RequireWordId()).Distinct().ToList();
        var presentation = await WordFormHelper.LoadWordPresentation(jitenContext, wordIds,
                                                                    await frequencySource.LoadFrequencies(jitenContext, wordIds));

        var items = found
                    .Select(f => new RedundantFormDto
                    {
                        WordId = f.Card.RequireWordId(),
                        ReadingIndex = f.Card.ReadingIndex,
                        Reading = presentation.FormText(f.Card.RequireWordId(), f.Card.ReadingIndex),
                        State = f.Card.State,
                        ReviewCount = f.ReviewCount,
                        CoveringReadingIndex = f.CoveringReadingIndex,
                        CoveringReading = presentation.FormText(f.Card.RequireWordId(), f.CoveringReadingIndex),
                        CoveringState = FsrsState.Mastered,
                        MainDefinition = presentation.Definition(f.Card.RequireWordId()),
                        FrequencyRank = presentation.FrequencyRank(f.Card.RequireWordId(), f.Card.ReadingIndex)
                    })
                    .OrderBy(i => i.FrequencyRank == 0 ? int.MaxValue : i.FrequencyRank)
                    .ThenBy(i => i.WordId)
                    .ToList();

        return Results.Ok(new { items, totalItems = items.Count });
    }

    [HttpPost("vocabulary/redundant-forms/resolve")]
    [SwaggerOperation(Summary = "Remove redundant vocabulary forms",
                      Description = "Deletes the listed cards, but only those still confirmed redundant server-side. Their review history is archived and can be restored from Recently Removed.")]
    public async Task<IResult> ResolveRedundantForms([FromBody] ResolveRedundantFormsRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (request.Forms == null || request.Forms.Count == 0)
            return Results.BadRequest("No forms provided");

        var requested = request.Forms.Select(f => (f.WordId, f.ReadingIndex)).ToHashSet();

        var found = await ComputeRedundantForms(userId);
        var confirmed = found.Where(f => requested.Contains(f.Card.WordKey())).ToList();
        var toRemove = confirmed.Select(f => f.Card).ToList();

        if (toRemove.Count == 0)
            return Results.Ok(new { removed = 0, skipped = requested.Count });

        var coveringByCardId = confirmed.ToDictionary(f => f.Card.CardId, f => f.CoveringReadingIndex);
        await CardArchiveService.ArchiveCardsAsync(userContext, userId, toRemove, CardArchiveReason.RedundancyResolve,
                                                   c => coveringByCardId.TryGetValue(c.CardId, out var ri) ? ri : null);
        userContext.FsrsCards.RemoveRange(toRemove);
        await userContext.SaveChangesAsync();

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();
        backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserCoverage(userId));

        await sessionService.BumpStudyOverviewVersion(userId);

        logger.LogInformation("User removed redundant vocabulary forms: UserId={UserId}, Removed={Removed}, Skipped={Skipped}",
                              userId, toRemove.Count, requested.Count - toRemove.Count);
        return Results.Ok(new { removed = toRemove.Count, skipped = requested.Count - toRemove.Count });
    }

    /// <summary>Adds the file's batches the user lacks and maps each file id to the id its cards carry; an id another account owns gets a fresh one.</summary>
    private async Task<Dictionary<Guid, Guid>> ImportBatchesSection(string userId, List<CardBatchExportDto>? section)
    {
        var map = new Dictionary<Guid, Guid>();
        if (section is not { Count: > 0 })
            return map;

        var fileIds = section.Select(b => b.BatchId).Where(id => id != Guid.Empty).Distinct().ToList();
        var owners = (await userContext.CardBatches
                                       .AsNoTracking()
                                       .Where(b => fileIds.Contains(b.BatchId))
                                       .Select(b => new { b.BatchId, b.UserId })
                                       .ToListAsync())
                     .ToDictionary(b => b.BatchId, b => b.UserId);

        foreach (var dto in section.Where(b => b.BatchId != Guid.Empty).DistinctBy(b => b.BatchId))
        {
            var owned = owners.TryGetValue(dto.BatchId, out var owner);
            if (owned && string.Equals(owner, userId, StringComparison.OrdinalIgnoreCase))
            {
                map[dto.BatchId] = dto.BatchId;
                continue;
            }

            var details = dto.Details?.Sanitised() ?? new CardBatchDetails();
            var batch = new CardBatch
                        {
                            BatchId = owned ? Guid.NewGuid() : dto.BatchId,
                            UserId = userId,
                            Source = details.Kind.Source(),
                            CreatedAt = dto.CreatedAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(dto.CreatedAt).UtcDateTime : DateTime.UtcNow,
                            CardCount = Math.Max(0, dto.CardCount),
                            Details = details,
                            CardState = dto.CardState is { } state && Enum.IsDefined(state) ? state : null,
                            Undone = dto.Undone
                        };
            userContext.CardBatches.Add(batch);
            map[dto.BatchId] = batch.BatchId;
        }

        return map;
    }

    /// <summary>
    /// Restores the archive section of a backup
    /// </summary>
    private async Task<int> ImportArchiveSection(string userId, List<FsrsCardArchiveExportDto>? section)
    {
        if (section is not { Count: > 0 })
            return 0;

        var wordIds = section.Select(a => a.WordId).Distinct().ToList();
        var readingCounts = await jitenContext.WordForms
                                              .AsNoTracking()
                                              .Where(wf => wordIds.Contains(wf.WordId))
                                              .GroupBy(wf => wf.WordId)
                                              .Select(g => new { WordId = g.Key, ReadingCount = g.Count() })
                                              .ToDictionaryAsync(w => w.WordId, w => w.ReadingCount);

        var incoming = section.Where(dto => readingCounts.TryGetValue(dto.WordId, out var readingCount) && dto.ReadingIndex < readingCount)
                              .Select(dto =>
                              {
                                  var row = FsrsExportMapping.ArchiveFromExport(userId, dto);
                                  row.WordId = dto.WordId;
                                  row.ReadingIndex = dto.ReadingIndex;
                                  row.CoveringReadingIndex = dto.CoveringReadingIndex;
                                  return row;
                              })
                              .ToList();

        await UpsertImportedArchives(userId, incoming);
        if (incoming.Count > 0)
            await userContext.SaveChangesAsync();

        return incoming.Count;
    }

    /// <summary>Adds a backup's archive rows, each merged into the row already kept for its card.</summary>
    private async Task UpsertImportedArchives(string userId, IReadOnlyList<FsrsCardArchive> incoming)
    {
        var existing = await CardArchiveService.LoadExistingAsync(userContext, userId, incoming.Select(CardKey.Of));
        foreach (var row in incoming)
        {
            var key = CardKey.Of(row);
            if (existing.TryGetValue(key, out var current))
            {
                CardArchiveService.MergeArchiveRows(current, row);
            }
            else
            {
                userContext.FsrsCardArchives.Add(row);
                existing[key] = row;
            }
        }
    }

    private sealed class CardImportTally
    {
        public int Imported { get; set; }
        public int Updated { get; set; }
        public int Skipped { get; set; }
        public int ReviewLogs { get; set; }
    }

    /// <param name="LiveTimes">Each written card's review times, for dropping them from the archive rows that also hold them.</param>
    private sealed record CardUpsertResult(List<FsrsCard> Added, Dictionary<FsrsCard, List<DateTime>> LiveTimes, CardBatch? RestoreBatch);

    /// <summary>Writes a backup's cards over the existing ones only when overwriting. New cards come back unadded; those without a recorded source share one fresh BackupRestore batch, which the caller completes.</summary>
    private async Task<CardUpsertResult> UpsertImportedCards(string userId, IEnumerable<(CardKey Key, FsrsCardScheduleExportDto Dto)> entries,
                                                             IReadOnlyDictionary<CardKey, FsrsCard> existing, bool overwrite,
                                                             FsrsScheduler scheduler, IReadOnlyDictionary<Guid, Guid> batchIds,
                                                             CardImportTally tally)
    {
        var added = new List<FsrsCard>();
        var liveTimes = new Dictionary<FsrsCard, List<DateTime>>();
        CardBatch? restoreBatch = null;

        foreach (var (key, dto) in entries)
        {
            var uniqueLogs = dto.ReviewLogs.DistinctBy(l => l.ReviewDateTime).ToList();
            var lapses = CountLapsesFromLogs(uniqueLogs, scheduler);
            FsrsCard card;

            if (existing.TryGetValue(key, out var existingCard))
            {
                if (!overwrite)
                {
                    tally.Skipped++;
                    continue;
                }

                card = existingCard;
                FsrsExportMapping.ApplySchedule(card, dto);
                card.Lapses = lapses;

                userContext.FsrsReviewLogs.RemoveRange(card.ReviewLogs);
                foreach (var log in ToReviewLogs(uniqueLogs))
                    card.ReviewLogs.Add(log);

                FsrsReplay.AdoptMemoryModel(card, ToReviewLogs(uniqueLogs), scheduler);
                tally.Updated++;
            }
            else
            {
                card = FsrsCard.For(userId, key);
                FsrsExportMapping.ApplySchedule(card, dto);
                card.Lapses = lapses;
                card.ReviewLogs = ToReviewLogs(uniqueLogs);

                if (dto.Source is { } source)
                {
                    card.Source = Enum.IsDefined(source) ? source : CardSource.Unknown;
                    card.SourceBatchId = dto.SourceBatchId is { } fileBatchId && batchIds.TryGetValue(fileBatchId, out var restoredBatchId)
                        ? restoredBatchId
                        : null;
                }
                else
                {
                    restoreBatch ??= await cardBatches.BeginAsync(userId, CardBatchDetails.Of(CardBatchKind.BackupRestore), null);
                    card.Source = CardSource.BackupRestore;
                    card.SourceBatchId = restoreBatch.BatchId;
                }

                FsrsReplay.AdoptMemoryModel(card, card.ReviewLogs.ToList(), scheduler);
                added.Add(card);
                tally.Imported++;
            }

            tally.ReviewLogs += dto.ReviewLogs.Count;
            liveTimes[card] = uniqueLogs.Select(l => DateTimeOffset.FromUnixTimeSeconds(l.ReviewDateTime).UtcDateTime).ToList();
        }

        return new CardUpsertResult(added, liveTimes, restoreBatch);
    }

    private static void DropInvalidRatings(FsrsExportDto export)
    {
        List<FsrsCardScheduleExportDto> cards = [.. export.Cards ?? [], .. export.KanjiCards ?? []];
        foreach (var card in cards)
        {
            card.ReviewLogs ??= [];
            card.ReviewLogs.RemoveAll(l => !l.Rating.IsValid());
        }

        List<FsrsArchiveScheduleExportDto> archives = [.. export.Archive ?? [], .. export.KanjiArchive ?? []];
        foreach (var archived in archives)
        {
            archived.ReviewLogs ??= [];
            archived.ReviewLogs.RemoveAll(l => !l.Rating.IsValid());
        }
    }

    /// <summary>
    /// Restores the kanji sections of a backup, keyed by character, under the same overwrite rule as word cards.
    /// Returns the number of review log entries restored, live and archived.
    /// </summary>
    private async Task<int> ImportKanjiSections(string userId, FsrsExportDto export, bool overwrite, FsrsImportResultDto result)
    {
        var cardSection = export.KanjiCards ?? [];
        var archiveSection = export.KanjiArchive ?? [];
        if (cardSection.Count == 0 && archiveSection.Count == 0)
            return 0;

        var dictionaryKanji = await kanjiDeckResolver.Describe(cardSection.Select(c => c.Character)
                                                                          .Concat(archiveSection.Select(a => a.Character))
                                                                          .Where(KanjiCharacters.IsSingle));

        var validCards = new Dictionary<string, FsrsKanjiCardExportDto>();
        foreach (var card in cardSection)
        {
            if (card.State == FsrsState.New)
            {
                result.KanjiCardsSkipped++;
                continue;
            }

            if (!KanjiCharacters.IsSingle(card.Character) || !dictionaryKanji.ContainsKey(card.Character))
            {
                result.ValidationErrors.Add(card.Character is { Length: <= 4 }
                                                ? $"Kanji {card.Character} does not exist in the kanji dictionary"
                                                : "Kanji entry does not exist in the kanji dictionary");
                continue;
            }

            validCards[card.Character] = card;
        }

        var validArchive = archiveSection.Where(a => KanjiCharacters.IsSingle(a.Character) && dictionaryKanji.ContainsKey(a.Character))
                                         .ToList();

        if (validCards.Count == 0 && validArchive.Count == 0)
            return 0;

        var kanjiScheduler = await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, CardType.Kanji, enableFuzzing: false);
        var tally = new CardImportTally();

        await using var transaction = await userContext.Database.BeginTransactionAsync();
        try
        {
            var batchIds = validCards.Values.Any(c => c.SourceBatchId != null)
                ? await ImportBatchesSection(userId, export.Batches)
                : new Dictionary<Guid, Guid>();

            var cardCharacters = validCards.Keys.ToList();
            IQueryable<FsrsCard> existingQuery = userContext.KanjiCards
                                                            .Where(c => c.UserId == userId && cardCharacters.Contains(c.KanjiCharacter!));
            if (overwrite)
                existingQuery = existingQuery.Include(c => c.ReviewLogs);
            var existingCards = (await existingQuery.ToListAsync()).ToDictionary(CardKey.Of);

            var writes = await UpsertImportedCards(userId, validCards.Select(c => (CardKey.ForKanji(c.Key), (FsrsCardScheduleExportDto)c.Value)),
                                                   existingCards, overwrite, kanjiScheduler, batchIds, tally);
            userContext.FsrsCards.AddRange(writes.Added);

            await UpsertImportedArchives(userId, validArchive.Select(dto =>
                                                              {
                                                                  var row = FsrsExportMapping.ArchiveFromExport(userId, dto);
                                                                  row.CardType = CardType.Kanji;
                                                                  row.KanjiCharacter = dto.Character;
                                                                  return row;
                                                              })
                                                              .ToList());

            await userContext.SaveChangesAsync();

            if (await CardArchiveService.DropReviewsHeldLiveAsync(userContext, userId, writes.LiveTimes.Keys.ToList(),
                                                                  card => writes.LiveTimes[card]) > 0)
                await userContext.SaveChangesAsync();
            if (writes.RestoreBatch != null)
                await cardBatches.CompleteAsync(writes.RestoreBatch);

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }

        result.KanjiCardsImported += tally.Imported;
        result.KanjiCardsUpdated += tally.Updated;
        result.KanjiCardsSkipped += tally.Skipped;
        result.KanjiReviewLogsImported += tally.ReviewLogs;

        await cardChanges.Committed(userId, CardType.Kanji);

        return tally.ReviewLogs + validArchive.Sum(a => a.ReviewLogs.Count);
    }

    private async Task<bool> HasKanjiHistory(string userId)
        => await userContext.KanjiCards.AnyAsync(c => c.UserId == userId)
           || await userContext.KanjiCardArchives.AnyAsync(a => a.UserId == userId);

    /// <summary>
    /// Restores the per-day activity counters from a backup
    /// </summary>
    private async Task<(bool Imported, bool SkippedExisting)> ImportReviewActivitySection(
        string userId, List<UserReviewDailyExportDto>? section, bool overwrite)
    {
        if (section is not { Count: > 0 })
            return (false, false);

        var incoming = new Dictionary<DateOnly, UserReviewDailyExportDto>();
        foreach (var dto in section)
            if (DateOnly.TryParse(dto.LocalDate, out var date))
                incoming[date] = dto;

        if (incoming.Count == 0)
            return (false, false);

        var dates = incoming.Keys.ToList();
        var existing = await userContext.UserReviewDailies
                                        .Where(d => d.UserId == userId && dates.Contains(d.LocalDate))
                                        .ToDictionaryAsync(d => d.LocalDate);

        var written = 0;
        var skippedExisting = false;
        foreach (var (date, dto) in incoming)
        {
            if (!existing.TryGetValue(date, out var row))
            {
                row = new UserReviewDaily { UserId = userId, LocalDate = date };
                userContext.UserReviewDailies.Add(row);
            }
            else if (!overwrite)
            {
                skippedExisting = true;
                continue;
            }

            row.ReviewCount = Math.Max(0, dto.ReviewCount);
            row.KanjiReviewCount = Math.Clamp(dto.KanjiReviewCount, 0, row.ReviewCount);
            row.CorrectCount = Math.Max(0, dto.CorrectCount);
            row.NewCardCount = Math.Max(0, dto.NewCardCount);
            row.TotalDurationMs = Math.Max(0, dto.TotalDurationMs);
            written++;
        }

        if (written > 0)
        {
            await userContext.SaveChangesAsync();
            if (!skippedExisting)
                await ReviewRollupHelper.MarkRebuilt(userContext, userId);
        }

        return (true, skippedExisting);
    }

    /// <summary>
    /// Restores the custom sentence section of a backup. Appends into each form's free slots and never replaces,
    /// so re-importing the same file does not duplicate what is already saved.
    /// </summary>
    private async Task<(int Imported, int Skipped)> ImportCustomSentencesSection(string userId, List<UserExampleSentenceExportDto>? section)
    {
        if (section is not { Count: > 0 })
            return (0, 0);

        var wordIds = section.Select(s => s.WordId).Distinct().ToList();

        var limits = await userLimits.GetLimitsAsync(userId);
        var remainingGlobal = MaxUserExampleSentences - await userContext.UserExampleSentences.CountAsync(e => e.UserId == userId);

        var existing = await userContext.UserExampleSentences
                                        .AsNoTracking()
                                        .Where(e => e.UserId == userId && wordIds.Contains(e.WordId))
                                        .ToListAsync();

        var counts = new Dictionary<(int WordId, byte ReadingIndex), int>();
        var nextSortOrders = new Dictionary<(int WordId, byte ReadingIndex), int>();
        var texts = new Dictionary<(int WordId, byte ReadingIndex), HashSet<string>>();

        foreach (var row in existing)
        {
            var key = (row.WordId, row.ReadingIndex);
            counts[key] = counts.GetValueOrDefault(key) + 1;
            nextSortOrders[key] = Math.Max(nextSortOrders.GetValueOrDefault(key, -1), row.SortOrder);
            if (!texts.TryGetValue(key, out var set))
                texts[key] = set = [];
            set.Add(StripSentenceMarkers(row.Text));
        }

        var imported = 0;
        var skipped = 0;

        foreach (var dto in section.OrderBy(s => s.WordId).ThenBy(s => s.ReadingIndex).ThenBy(s => s.SortOrder))
        {
            var text = dto.Text?.Trim() ?? "";
            var source = dto.Source?.Trim();

            if (text.Length is 0 or > 150 || text.Any(char.IsControl) || text.Contains('<') || text.Contains('>')
                || source?.Length > 150 || !MarkerRegex.IsMatch(text))
            {
                skipped++;
                continue;
            }

            var stripped = StripSentenceMarkers(text);
            var key = (dto.WordId, dto.ReadingIndex);
            if (!texts.TryGetValue(key, out var seen))
                texts[key] = seen = [];

            if (stripped.Length == 0 || !seen.Add(stripped))
            {
                skipped++;
                continue;
            }

            var sortOrder = nextSortOrders.GetValueOrDefault(key, -1) + 1;
            if (counts.GetValueOrDefault(key) >= limits.CustomSentencesPerWord || sortOrder > byte.MaxValue || remainingGlobal <= 0)
            {
                seen.Remove(stripped);
                skipped++;
                continue;
            }

            userContext.UserExampleSentences.Add(new UserExampleSentence
                                                 {
                                                     UserId = userId,
                                                     WordId = dto.WordId,
                                                     ReadingIndex = dto.ReadingIndex,
                                                     Text = text,
                                                     Source = string.IsNullOrEmpty(source) ? null : source,
                                                     SortOrder = (byte)sortOrder,
                                                     CreatedAt = dto.CreatedAt > 0
                                                         ? DateTimeOffset.FromUnixTimeSeconds(dto.CreatedAt).UtcDateTime
                                                         : DateTime.UtcNow
                                                 });

            counts[key] = counts.GetValueOrDefault(key) + 1;
            nextSortOrders[key] = sortOrder;
            remainingGlobal--;
            imported++;
        }

        if (imported > 0)
            await userContext.SaveChangesAsync();

        return (imported, skipped);
    }

    /// <summary>
    /// Restores the per-word notes of a backup. An existing note is only replaced when the import overwrites, and one the backup lacks is kept.
    /// </summary>
    private async Task<(int Imported, int Skipped)> ImportCustomMeaningsSection(string userId, List<UserCustomMeaningExportDto>? section, bool overwrite)
    {
        if (section is not { Count: > 0 })
            return (0, 0);

        var wordIds = section.Select(m => m.WordId).Distinct().ToList();

        var existing = await userContext.UserCustomMeanings
                                        .Where(m => m.UserId == userId && wordIds.Contains(m.WordId))
                                        .ToDictionaryAsync(m => m.WordId);

        var imported = 0;
        var skipped = 0;

        foreach (var dto in section)
        {
            var text = dto.Text.NullIfBlank();
            var cardNote = dto.CardNote.NullIfBlank();

            if ((text == null && cardNote == null) || text?.Length > UserCustomMeaning.TextMaxLength
                                                   || cardNote?.Length > UserCustomMeaning.CardNoteMaxLength)
            {
                skipped++;
                continue;
            }

            if (existing.TryGetValue(dto.WordId, out var row))
            {
                var mergedText = overwrite ? text ?? row.Text : row.Text ?? text;
                var mergedCardNote = overwrite ? cardNote ?? row.CardNote : row.CardNote ?? cardNote;
                if (row.Text == mergedText && row.CardNote == mergedCardNote)
                {
                    skipped++;
                    continue;
                }

                row.Text = mergedText;
                row.CardNote = mergedCardNote;
                row.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                row = new UserCustomMeaning
                      {
                          UserId = userId,
                          WordId = dto.WordId,
                          Text = text,
                          CardNote = cardNote,
                          CreatedAt = dto.CreatedAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(dto.CreatedAt).UtcDateTime : DateTime.UtcNow,
                          UpdatedAt = dto.UpdatedAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(dto.UpdatedAt).UtcDateTime : DateTime.UtcNow
                      };
                userContext.UserCustomMeanings.Add(row);
                existing[dto.WordId] = row;
            }

            imported++;
        }

        if (imported > 0)
            await userContext.SaveChangesAsync();

        return (imported, skipped);
    }

    #region Card archive

    [HttpGet("vocabulary/archive")]
    [SwaggerOperation(Summary = "List removed cards",
                      Description = "Cards removed from the collection, newest first, with the review history kept for each.")]
    public async Task<IResult> GetArchivedCards(
        [FromQuery] CardArchiveReason? reason = null,
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 50)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 200);

        var (totalItems, rows) = await userContext.WordCardArchives.AsNoTracking()
                                                  .Where(a => a.UserId == userId)
                                                  .WithReason(reason)
                                                  .PageAsync(offset, limit, a => new
                                                                                 {
                                                                                     WordId = a.WordId!.Value, a.ReadingIndex, a.ArchivedAt, a.Reason,
                                                                                     a.CoveringReadingIndex, a.State, a.ReviewCount, a.FirstReview,
                                                                                     a.LastReview, a.Lapses, a.HistoryTruncated
                                                                                 });

        if (rows.Count == 0)
            return Results.Ok(new PaginatedResponse<List<ArchivedCardDto>>([], totalItems, limit, offset));

        var wordIds = rows.Select(r => r.WordId).Distinct().ToList();
        var presentation = await WordFormHelper.LoadWordPresentation(jitenContext, wordIds,
                                                                    await frequencySource.LoadFrequencies(jitenContext, wordIds));

        var items = rows.Select(r => new ArchivedCardDto
                                     {
                                         WordId = r.WordId,
                                         ReadingIndex = r.ReadingIndex,
                                         Reading = presentation.FormText(r.WordId, r.ReadingIndex),
                                         MainDefinition = presentation.Definition(r.WordId),
                                         FrequencyRank = presentation.FrequencyRank(r.WordId, r.ReadingIndex),
                                         ArchivedAt = r.ArchivedAt,
                                         Reason = r.Reason,
                                         CoveringReadingIndex = r.CoveringReadingIndex,
                                         CoveringReading = r.CoveringReadingIndex.HasValue
                                             ? presentation.FormText(r.WordId, r.CoveringReadingIndex.Value)
                                             : null,
                                         State = r.State,
                                         ReviewCount = r.ReviewCount,
                                         FirstReview = r.FirstReview,
                                         LastReview = r.LastReview,
                                         Lapses = r.Lapses,
                                         HistoryTruncated = r.HistoryTruncated,
                                         AutoRestores = r.Reason.IsAutoRestorable()
                                     }).ToList();

        return Results.Ok(new PaginatedResponse<List<ArchivedCardDto>>(items, totalItems, limit, offset));
    }

    [HttpGet("vocabulary/archive/{wordId:int}/{readingIndex}")]
    [SwaggerOperation(Summary = "Look up one removed form",
                      Description = "Returns the archived entry for a single form, or null when nothing was removed for it")]
    public async Task<IResult> GetArchivedCard(int wordId, byte readingIndex)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var row = await userContext.WordCardArchives
                                   .AsNoTracking()
                                   .Where(a => a.UserId == userId && a.WordId == wordId && a.ReadingIndex == readingIndex)
                                   .Select(a => new
                                                {
                                                    WordId = a.WordId!.Value, a.ReadingIndex, a.ArchivedAt, a.Reason,
                                                    a.ReviewCount, a.State, a.HistoryTruncated
                                                })
                                   .FirstOrDefaultAsync();

        if (row == null)
            return Results.Ok(new { found = false });

        return Results.Ok(new
                          {
                              found = true,
                              row.WordId,
                              row.ReadingIndex,
                              row.ArchivedAt,
                              row.Reason,
                              row.ReviewCount,
                              row.State,
                              historyTruncated = row.HistoryTruncated,
                              autoRestores = row.Reason.IsAutoRestorable()
                          });
    }

    [HttpPost("vocabulary/archive/restore")]
    [SwaggerOperation(Summary = "Restore removed cards",
                      Description = "Puts archived cards and their review history back")]
    public async Task<IResult> RestoreArchivedCards([FromBody] RestoreArchivedCardsRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        List<(int WordId, byte ReadingIndex)> keys;
        var remaining = 0;

        if (request.All)
        {
            var (forms, left) = await userContext.WordCardArchives.AsNoTracking()
                                                 .Where(a => a.UserId == userId)
                                                 .WithReason(request.Reason)
                                                 .TakeForRestoreAsync(MaxBulkRestore, a => new { WordId = a.WordId!.Value, a.ReadingIndex });
            keys = forms.Select(a => (a.WordId, a.ReadingIndex)).ToList();
            remaining = left;
        }
        else
        {
            if (request.Forms == null || request.Forms.Count == 0)
                return Results.BadRequest("No forms provided");
            if (request.Forms.Count > MaxBulkRestore)
                return Results.BadRequest($"Too many forms in one request (max {MaxBulkRestore}).");

            keys = request.Forms.Select(f => (f.WordId, f.ReadingIndex)).ToList();
        }

        if (keys.Count == 0)
            return Results.Ok(new { restored = 0, skipped = 0, remaining = 0, results = Array.Empty<CardRestoreOutcome>() });

        var outcomes = await CardRestoreService.RestoreAsync(userContext, jitenContext, userId, keys);

        var restored = outcomes.Count(o => o.Restored);
        if (restored > 0)
        {
            await cardChanges.MarkPending(userId, CardType.Word);
            await userContext.SaveChangesAsync();
            backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserCoverage(userId));
            await MarkReviewRollupDirty(userId);
            await cardChanges.Committed(userId, CardType.Word);
        }

        logger.LogInformation("User restored archived cards: UserId={UserId}, Restored={Restored}, Requested={Requested}",
                              userId, restored, keys.Count);

        var restoredStates = restored > 0
            ? await userService.GetKnownWordsState(outcomes.Where(o => o.Restored).Select(o => (o.WordId, o.ReadingIndex)))
            : new Dictionary<(int WordId, byte ReadingIndex), List<KnownState>>();

        return Results.Ok(new
                          {
                              restored,
                              skipped = outcomes.Count - restored,
                              remaining,
                              results = outcomes.Select(o => new
                                                             {
                                                                 o.WordId,
                                                                 o.ReadingIndex,
                                                                 o.Restored,
                                                                 o.ReviewsRestored,
                                                                 o.HistoryTruncated,
                                                                 o.Error,
                                                                 knownStates = restoredStates.GetValueOrDefault((o.WordId, o.ReadingIndex))
                                                             })
                          });
    }

    [HttpDelete("vocabulary/archive")]
    [SwaggerOperation(Summary = "Permanently forget removed cards",
                      Description = "Drops archived entries for good")]
    public async Task<IResult> ForgetArchivedCards([FromBody] ForgetArchivedCardsRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var query = userContext.WordCardArchives.Where(a => a.UserId == userId).WithReason(request.Reason);

        int removed;

        if (request.Forms is { Count: > 0 })
        {
            var keys = request.Forms.Select(f => (f.WordId, f.ReadingIndex)).ToHashSet();
            var wordIds = keys.Select(k => k.WordId).Distinct().ToList();
            var ids = (await query.Where(a => wordIds.Contains(a.WordId!.Value))
                                  .Select(a => new { a.ArchiveId, WordId = a.WordId!.Value, a.ReadingIndex })
                                  .ToListAsync())
                      .Where(a => keys.Contains((a.WordId, a.ReadingIndex)))
                      .Select(a => a.ArchiveId)
                      .ToList();

            removed = ids.Count == 0
                ? 0
                : await userContext.WordCardArchives.Where(a => ids.Contains(a.ArchiveId)).ExecuteDeleteAsync();
        }
        else
        {
            removed = await query.ExecuteDeleteAsync();
        }

        // Their reviews leave the rebuildable corpus with them, so the day counters no longer match.
        if (removed > 0)
            await MarkReviewRollupDirty(userId);

        logger.LogInformation("User forgot archived cards: UserId={UserId}, Removed={Removed}, Reason={Reason}",
                              userId, removed, request.Reason);

        return Results.Ok(new { removed });
    }

    [HttpDelete("vocabulary/review-history")]
    [SwaggerOperation(Summary = "Erase review history",
                      Description = "Deletes review logs in the given range and clears the history kept on archived entries, then reschedules the cards that keep part of their history and removes the ones left with none. Card removal never does this; only this action does.")]
    public async Task<IResult> PurgeReviewHistory([FromQuery] DateTime? since = null,
                                                  [FromQuery] DateTime? until = null,
                                                  [FromQuery] bool dropEmptyArchives = false)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var from = since?.ToUniversalTime() ?? DateTime.UnixEpoch;
        var to = until?.ToUniversalTime() ?? DateTime.UtcNow.AddYears(1);
        if (from > to)
            return Results.BadRequest("The start of the range is after its end.");

        var userCardIds = userContext.FsrsCards.Where(c => c.UserId == userId).Select(c => c.CardId);

        var emptiedCardIds = await userContext.FsrsCards
                                              .Where(c => c.UserId == userId
                                                          && (c.State == FsrsState.Learning
                                                              || c.State == FsrsState.Review
                                                              || c.State == FsrsState.Relearning)
                                                          && userContext.FsrsReviewLogs.Any(l => l.CardId == c.CardId)
                                                          && !userContext.FsrsReviewLogs
                                                                         .Any(l => l.CardId == c.CardId
                                                                                   && (l.ReviewDateTime < from || l.ReviewDateTime > to)))
                                              .Select(c => c.CardId)
                                              .ToListAsync();

        var deletedLogs = await userContext.FsrsReviewLogs
                                           .Where(l => userCardIds.Contains(l.CardId)
                                                       && l.ReviewDateTime >= from
                                                       && l.ReviewDateTime <= to)
                                           .ExecuteDeleteAsync();

        var deletedCards = 0;
        foreach (var chunk in emptiedCardIds.Chunk(PurgeCardChunkSize))
            deletedCards += await userContext.FsrsCards.Where(c => chunk.Contains(c.CardId)).ExecuteDeleteAsync();

        var archiveRows = await userContext.FsrsCardArchives
                                           .Where(a => a.UserId == userId && a.ReviewCount > 0)
                                           .ToListAsync();

        var clearedArchives = 0;
        foreach (var row in archiveRows)
        {
            var (reviews, corrupt) = CardArchiveService.ReadReviews(row);
            if (corrupt)
                continue;

            var kept = reviews.Where(r => r.ReviewDateTime < from || r.ReviewDateTime > to).ToList();
            if (kept.Count == reviews.Count)
                continue;

            var packed = ReviewLogPacker.Pack(kept, markTruncated: row.HistoryTruncated);
            row.Logs = packed.Logs;
            row.FirstReview = packed.FirstReview;
            row.HistoryTruncated = packed.Truncated;
            row.ReviewCount = packed.ReviewCount;
            clearedArchives++;
        }

        if (clearedArchives > 0)
            await userContext.SaveChangesAsync();

        var droppedArchives = 0;
        if (dropEmptyArchives)
            droppedArchives = await userContext.FsrsCardArchives
                                               .Where(a => a.UserId == userId && a.ReviewCount == 0)
                                               .ExecuteDeleteAsync();

        if (deletedCards > 0)
        {
            await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
            await userContext.SaveChangesAsync();
            backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserCoverage(userId));
        }

        await MarkReviewRollupDirty(userId);

        var settings = await FsrsSettingsHelper.LoadAsync(userContext, userId);
        var loadBalancing = FsrsSettingsHelper.GetStudySettings(settings).LoadBalancing;
        foreach (var cardType in Enum.GetValues<CardType>())
        {
            if (cardType != CardType.Word && !await userContext.CardsOfType(cardType).AnyAsync(c => c.UserId == userId))
                continue;

            var parameterBlock = await FsrsSettingsHelper.ParameterBlockFor(userContext, userId, cardType, settings);
            var parameters = FsrsSettingsHelper.GetParameters(parameterBlock);
            var desiredRetention = FsrsSettingsHelper.GetDesiredRetention(parameterBlock);
            backgroundJobs.Enqueue<SrsRecomputeJob>(job => job.RecomputeUserSrs(userId, cardType, parameters, desiredRetention, loadBalancing, null));
        }

        await sessionService.BumpStudyOverviewVersion(userId);

        logger.LogInformation(
            "User purged review history: UserId={UserId}, DeletedLogs={DeletedLogs}, DeletedCards={DeletedCards}, ClearedArchives={ClearedArchives}, DroppedArchives={DroppedArchives}",
            userId, deletedLogs, deletedCards, clearedArchives, droppedArchives);

        return Results.Ok(new { deletedLogs, deletedCards, clearedArchives, droppedArchives });
    }

    [HttpPost("vocabulary/review-activity/rebuild")]
    [SwaggerOperation(Summary = "Rebuild activity history",
                      Description = "Discards the stored per-day activity counters and recomputes them from review logs and archived history")]
    public async Task<IResult> RebuildReviewActivity()
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var cleared = await userContext.UserReviewDailies.Where(d => d.UserId == userId).ExecuteDeleteAsync();
        await MarkReviewRollupDirty(userId);

        logger.LogInformation("User queued an activity history rebuild: UserId={UserId}, ClearedDays={ClearedDays}", userId, cleared);

        return Results.Ok(new { clearedDays = cleared, queued = true });
    }

    #endregion

    private Task MarkReviewRollupDirty(string userId)
        => ReviewRollupHelper.MarkDirtyAndQueue(userContext, backgroundJobs, userId);

    private async Task<List<(FsrsCard Card, byte CoveringReadingIndex, int ReviewCount)>> ComputeRedundantForms(string userId)
    {
        var candidateWordIds = await userContext.WordCards
                                                .Where(c => c.UserId == userId)
                                                .GroupBy(c => c.WordId!.Value)
                                                .Where(g => g.Count() > 1 && g.Any(c => c.State == FsrsState.Mastered))
                                                .Select(g => g.Key)
                                                .ToListAsync();

        if (candidateWordIds.Count == 0)
            return [];

        var cards = await userContext.WordCards
                                     .Where(c => c.UserId == userId && candidateWordIds.Contains(c.WordId!.Value))
                                     .ToListAsync();

        var reviewCounts = await WordFormHelper.LoadReviewCounts(userContext, cards.Select(c => c.CardId).ToList());

        var result = new List<(FsrsCard, byte, int)>();
        foreach (var group in cards.GroupBy(c => c.RequireWordId()))
        {
            var byIndex = group.ToDictionary(c => c.ReadingIndex);
            foreach (var pair in WordFormHelper.FindRedundantForms(wordFormCache, group.Key, group.ToList(), reviewCounts))
            {
                if (byIndex.TryGetValue(pair.ReadingIndex, out var card))
                    result.Add((card, pair.CoveringReadingIndex, reviewCounts.GetValueOrDefault(card.CardId)));
            }
        }

        return result;
    }

    /// <summary>
    /// Parse an Anki-exported TXT file and add all parsed words as known for the current user.
    /// </summary>
    [HttpPost("vocabulary/import-from-anki-txt")]
    [Consumes("multipart/form-data")]
    [EnableRateLimiting("import-export")]
    [RequestSizeLimit(MaxAnkiTxtBytes)]
    public async Task<IResult> AddKnownFromAnkiTxt(IFormFile? file, [FromQuery] bool parseWords = false,
                                                   [FromQuery] bool overwriteExisting = false)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (file == null) return Results.BadRequest("No file provided.");
        if (file.Length == 0) return Results.BadRequest("File is empty.");
        if (file.Length > MaxAnkiTxtBytes) return Results.BadRequest("File exceeds 50 MB limit.");

        using var reader = new StreamReader(file.OpenReadStream());
        var lineCount = 0;
        var validWords = new List<string>();

        while (await reader.ReadLineAsync() is { } line)
        {
            lineCount++;
            if (lineCount > MaxAnkiTxtLines)
                return Results.BadRequest($"File has more than {MaxAnkiTxtLines:N0} lines.");
            if (line.StartsWith("#"))
                continue;

            line = AnkiMarkupRegex().Replace(line, "");

            var tabIndex = line.IndexOf('\t');
            if (tabIndex <= 0)
                tabIndex = line.IndexOf(',');
            if (tabIndex <= 0)
                tabIndex = line.Length;

            var word = WebUtility.HtmlDecode(line[..tabIndex]).Trim().Trim('"');
            if (word.Length is > 0 and <= 25)
                validWords.Add(word);
        }

        if (validWords.Count == 0)
            return Results.BadRequest("No valid words found in file");

        var combinedText = string.Join(Environment.NewLine, validWords);
        var parsedWords = parseWords
            ? await Parser.Parser.ParseText(contextFactory, combinedText)
            : await Parser.Parser.GetWordsDirectLookup(contextFactory, validWords);
        var batch = await cardBatches.BeginAsync(userId, CardBatchDetails.Of(CardBatchKind.AnkiFile, Path.GetFileName(file.FileName)),
                                                 FsrsState.Mastered);
        var result = await userService.AddKnownWords(parsedWords, batch.Source, batch.BatchId, overwriteExisting);
        await cardBatches.CompleteAsync(batch);

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();
        backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserCoverage(userId));

        logger.LogInformation("User imported words from Anki TXT: UserId={UserId}, ParsedCount={ParsedCount}, AddedCount={AddedCount}, UpdatedCount={UpdatedCount}",
                              userId, parsedWords.Count, result.Inserted, result.Updated);
        return Results.Ok(new { parsed = parsedWords.Count, added = result.Inserted, updated = result.Updated });
    }

    /// <summary>
    /// Resolve (word, reading) pairs to (WordId, ReadingIndex) with the word's writings, for clients that
    /// need to address a form after an import resolved it server-side.
    /// </summary>
    [HttpPost("vocabulary/resolve-words")]
    [EnableRateLimiting("fixed")]
    public async Task<IResult> ResolveWords([FromBody] ResolveWordsRequest? request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (request?.Pairs is not { Count: > 0 })
            return Results.BadRequest("No pairs provided.");

        var maxPairs = request.ParseWords ? MaxResolveParsedPairs : MaxResolvePairs;
        if (request.Pairs.Count > maxPairs)
            return Results.BadRequest($"Maximum of {maxPairs} pairs per request.");

        var pairs = request.Pairs
                           .Where(p => !string.IsNullOrWhiteSpace(p.Word))
                           .Select(p => (Word: p.Word.Trim(), Reading: p.Reading?.Trim() ?? ""))
                           .Distinct()
                           .ToList();

        if (pairs.Count == 0) return Results.Ok(new ResolveWordsResponse());

        var resolved = new List<ResolvedWordDto>();

        if (request.ParseWords)
        {
            // Surface-only, matching the ParseWords branch of ImportFromAnki: a conjugated surface
            // resolves the same way regardless of the reading the client happened to send.
            var combinedText = string.Join(Environment.NewLine, pairs.Select(p => p.Word).Distinct());
            var parsedWords = await Parser.Parser.ParseText(contextFactory, combinedText);

            var bySurface = new Dictionary<string, (int WordId, byte ReadingIndex)>();
            foreach (var parsed in parsedWords)
                bySurface.TryAdd(parsed.OriginalText, (parsed.WordId, parsed.ReadingIndex));

            foreach (var (word, reading) in pairs)
            {
                if (!bySurface.TryGetValue(word, out var hit)) continue;
                resolved.Add(new ResolvedWordDto
                             { Word = word, Reading = reading, WordId = hit.WordId, ReadingIndex = hit.ReadingIndex });
            }
        }
        else
        {
            var lookup = await Parser.Parser.GetWordsDirectLookupByReading(contextFactory, pairs);
            foreach (var (key, word) in lookup)
                resolved.Add(new ResolvedWordDto
                             { Word = key.Word, Reading = key.Reading, WordId = word.WordId, ReadingIndex = word.ReadingIndex });
        }

        await AttachWordFormsAsync(resolved);

        return Results.Ok(new ResolveWordsResponse { Resolved = resolved });
    }

    private async Task AttachWordFormsAsync(List<ResolvedWordDto> resolved)
    {
        if (resolved.Count == 0) return;

        var wordIds = resolved.Select(r => r.WordId).Distinct().ToList();
        var forms = await jitenContext.WordForms
                                      .AsNoTracking()
                                      .Where(f => wordIds.Contains(f.WordId) && !f.IsSearchOnly)
                                      .OrderBy(f => f.ReadingIndex)
                                      .Select(f => new { f.WordId, f.Text })
                                      .ToListAsync();

        var formsByWord = forms.GroupBy(f => f.WordId)
                               .ToDictionary(g => g.Key,
                                             g => g.Select(f => f.Text)
                                                   .Where(t => !string.IsNullOrEmpty(t))
                                                   .Distinct()
                                                   .Take(MaxFormsPerResolvedWord)
                                                   .ToList());

        foreach (var word in resolved)
        {
            if (formsByWord.TryGetValue(word.WordId, out var texts))
                word.Forms = texts;
        }
    }

    /// <summary>
    /// Parse a JSON coming from AnkiConnect
    /// </summary>
    [HttpPost("vocabulary/import-from-anki")]
    [Consumes("text/json", "application/json")]
    [EnableRateLimiting("anki-import")]
    [AcceptsCompressedBody]
    [RequestSizeLimit(MaxAnkiImportBodyBytes)]
    public async Task<IResult> ImportFromAnki([FromBody] AnkiImportRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (request?.Cards == null || request.Cards.Count == 0)
            return Results.BadRequest("No cards provided.");

        await userContext.Database.OpenConnectionAsync();
        try
        {
            await LockAnkiImport(userId, HttpContext.RequestAborted);
            try
            {
                return await ImportAnkiCardsWithRetry(request, userId);
            }
            finally
            {
                await UnlockAnkiImport(userId);
            }
        }
        finally
        {
            await userContext.Database.CloseConnectionAsync();
        }
    }

    private async Task<IResult> ImportAnkiCardsWithRetry(AnkiImportRequest request, string userId)
    {
        for (var attempt = 0;; attempt++)
        {
            try
            {
                return await ImportAnkiCards(request, userId);
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation())
            {
                userContext.ChangeTracker.Clear();
                if (attempt == MaxAnkiImportConflictRetries)
                {
                    logger.LogError(ex, "Anki import failed");
                    return Results.Problem("Import failed: " + ex.Message);
                }

                logger.LogInformation("Anki import collided with a concurrent card write, retrying: UserId={UserId}, Attempt={Attempt}",
                                      userId, attempt + 1);
            }
        }
    }

    /// <summary>Serialises one user's parallel import chunks, which can touch the same card; session-scoped, so the connection must stay open until unlock.</summary>
    private Task LockAnkiImport(string userId, CancellationToken ct) =>
        userContext.Database.IsNpgsql()
            ? userContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock({0}, hashtext({1}))", [AnkiImportLockClass, userId], ct)
            : Task.CompletedTask;

    private Task UnlockAnkiImport(string userId) =>
        userContext.Database.IsNpgsql()
            ? userContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock({0}, hashtext({1}))", AnkiImportLockClass, userId)
            : Task.CompletedTask;

    /// <summary>Namespaces the import's advisory locks so the per-user key cannot collide with another feature's.</summary>
    private const int AnkiImportLockClass = 0x414E4B;
    private const int MaxAnkiImportConflictRetries = 2;
    private const long MaxAnkiImportBodyBytes = 30_000_000;

    private async Task<IResult> ImportAnkiCards(AnkiImportRequest request, string userId)
    {
        var lapseScheduler = await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, CardType.Word, enableFuzzing: false);

        // Step 1: Resolve cards to WordId + ReadingIndex
        if (!request.Cards.Any(c => !string.IsNullOrWhiteSpace(c.Card.Word)))
            return Results.BadRequest("No valid words found.");

        // Track skipped words (no reviews)
        List<string> skippedWordsNoReviews = new List<string>();
        int skippedCountNoReviews = 0;

        var reviewedCards = new List<AnkiCardWrapper>(request.Cards.Count);
        foreach (var wrapper in request.Cards)
        {
            if (wrapper.Card.LastReview != null)
            {
                reviewedCards.Add(wrapper);
                continue;
            }

            skippedWordsNoReviews.Add(wrapper.Card.Word);
            skippedCountNoReviews++;
        }

        // Valid embedded IDs bypass text lookup, and stale ones fall through below.
        var resolvedByWrapper = await AnkiWordIdGuard.ResolveAsync(jitenContext, reviewedCards);

        // Resolve to (WordId, ReadingIndex), keyed by (surface, reading). The optional reading lets
        // us disambiguate cards that share a surface but have different readings — without it they
        // would collapse to a single resolution. ParseWords (conjugated) path stays surface-only.
        var wordLookup = new Dictionary<(string Word, string Reading), (int WordId, byte ReadingIndex)>();
        var surfacesInDictionary = new HashSet<string>();
        var fallbackCards = reviewedCards
            .Where(c => !resolvedByWrapper.ContainsKey(c) && !string.IsNullOrWhiteSpace(c.Card.Word))
            .ToList();

        if (fallbackCards.Count > 0)
        {
            if (request.ParseWords)
            {
                var fallbackWords = fallbackCards.Select(c => c.Card.Word.Trim()).Distinct().ToList();
                var combinedText = string.Join(Environment.NewLine, fallbackWords);
                var parsedWords = await Parser.Parser.ParseText(contextFactory, combinedText);
                foreach (var parsed in parsedWords)
                    wordLookup.TryAdd((parsed.OriginalText, ""), (parsed.WordId, parsed.ReadingIndex));
            }
            else
            {
                var uniquePairs = fallbackCards
                    .Select(c => (Word: c.Card.Word.Trim(), Reading: c.Card.Reading?.Trim() ?? ""))
                    .Distinct()
                    .ToList();

                var resolved = await Parser.Parser.GetWordsDirectLookupByReading(contextFactory, uniquePairs, surfacesInDictionary);
                foreach (var kv in resolved)
                    wordLookup[kv.Key] = (kv.Value.WordId, kv.Value.ReadingIndex);
            }
        }

        // Step 2: Get existing cards
        var parsedWordIds = resolvedByWrapper.Values
            .Concat(wordLookup.Values)
            .Select(v => v.WordId)
            .Distinct()
            .ToList();
        var existingCards = parsedWordIds.Count > 0
            ? await userContext.WordCards
                               .Include(c => c.ReviewLogs)
                               .Where(c => c.UserId == userId && parsedWordIds.Contains(c.WordId!.Value))
                               .ToListAsync()
            : [];

        var existingCardsMap = existingCards
            .ToDictionary(c => c.WordKey());

        // Step 3: Process cards - separate new cards vs updates
        var cardsToAdd = new List<FsrsCard>();
        var cardsToUpdate = new List<FsrsCard>();
        var cardToAnkiMap = new Dictionary<FsrsCard, AnkiCardWrapper>();

        var processedPairs = new Dictionary<(int WordId, byte ReadingIndex), (FsrsCard Card, List<AnkiReviewLogImport> AllReviewLogs)>();

        // Track skipped words (not in dictionary)
        int skippedCount = 0;
        var skippedWords = new List<string>();
        var skippedWordsReadingMismatch = new List<string>();

        foreach (var wrapper in reviewedCards)
        {
            var word = wrapper.Card.Word?.Trim();
            if (string.IsNullOrWhiteSpace(word))
            {
                skippedCount++;
                continue;
            }

            var reading = wrapper.Card.Reading?.Trim() ?? "";
            if (!resolvedByWrapper.TryGetValue(wrapper, out var wordInfo)
                && !wordLookup.TryGetValue((word, reading), out wordInfo)
                && (!request.ParseWords || reading.Length == 0 || !wordLookup.TryGetValue((word, ""), out wordInfo)))
            {
                if (reading.Length > 0 && surfacesInDictionary.Contains(word))
                    skippedWordsReadingMismatch.Add($"{word} ({reading})");
                else
                    skippedWords.Add(word);
                skippedCount++;
                continue;
            }

            var key = (wordInfo.WordId, wordInfo.ReadingIndex);

            // Check for duplicates
            if (processedPairs.TryGetValue(key, out var existing))
            {
                logger.LogDebug("Duplicate word detected in import request: {Word} (WordId={WordId}, ReadingIndex={ReadingIndex})",
                                  word, wordInfo.WordId, wordInfo.ReadingIndex);
                skippedCount++;
                continue;
            }

            // Validate and clamp values
            var stability = Math.Max(0, wrapper.Card.Stability ?? 0);
            var difficulty = Math.Clamp(wrapper.Card.Difficulty ?? 5.0, 1.0, 10.0);
            var state = wrapper.Card.State;

            if (state == FsrsState.New)
            {
                skippedCount++;
                continue;
            }

            // Check if card already exists
            if (existingCardsMap.TryGetValue(key, out var existingCard))
            {
                if (!request.Overwrite)
                {
                    skippedCount++;
                    continue;
                }

                // Scheduling belongs to whichever side was studied most recently, so someone who kept
                // reviewing in Jiten does not get pulled back to a stale Anki schedule.
                if (existingCard.LastReview == null || wrapper.Card.LastReview > existingCard.LastReview)
                {
                    existingCard.State = state;
                    existingCard.Stability = stability;
                    existingCard.Difficulty = difficulty;
                    existingCard.Due = wrapper.Card.Due;
                    existingCard.LastReview = wrapper.Card.LastReview;
                    existingCard.Step = state == FsrsState.Learning ? (byte?)0 : null;
                }

                cardsToUpdate.Add(existingCard);
                cardToAnkiMap[existingCard] = wrapper;
                processedPairs[key] = (existingCard, new List<AnkiReviewLogImport>(wrapper.ReviewLogs));
            }
            else
            {
                // Create new card
                var fsrsCard = new FsrsCard(
                                            userId,
                                            wordInfo.WordId,
                                            wordInfo.ReadingIndex,
                                            state: state,
                                            due: wrapper.Card.Due,
                                            lastReview: wrapper.Card.LastReview
                                           )
                               {
                                   Stability = stability, Difficulty = difficulty, Step = state == FsrsState.Learning ? (byte?)0 : null,
                                   Source = CardSource.AnkiImport
                               };

                cardsToAdd.Add(fsrsCard);
                cardToAnkiMap[fsrsCard] = wrapper;
                processedPairs[key] = (fsrsCard, new List<AnkiReviewLogImport>(wrapper.ReviewLogs));
            }
        }

        var allAnkiCardKeys = processedPairs.Keys
            .Concat(existingCardsMap.Keys.Select(k => (k.WordId, k.ReadingIndex)))
            .ToHashSet();

        var redundantAnkiCards = await WordFormHelper.ArchiveRedundantImportCards(
            userContext, wordFormCache, userId, cardsToAdd, allAnkiCardKeys,
            card => AnkiHistoryOf(processedPairs, card),
            liveCountsAfterImport: cardsToUpdate.ToDictionary(
                card => card.WordKey(), card => ReviewCountAfterAnkiMerge(card, AnkiHistoryOf(processedPairs, card))));
        var archivedRedundant = redundantAnkiCards.Archived;

        if (redundantAnkiCards.Count > 0)
        {
            cardsToAdd.RemoveAll(redundantAnkiCards.Contains);
            foreach (var card in redundantAnkiCards.Covering.Keys)
                processedPairs.Remove(card.WordKey());
            skippedCount += redundantAnkiCards.Count;
        }

        // Step 4: Bulk insert/update with transaction
        if (cardsToAdd.Count == 0 && cardsToUpdate.Count == 0)
        {
            if (archivedRedundant > 0)
            {
                await userContext.SaveChangesAsync();
                await ReviewRollupHelper.MarkDirty(userContext, userId);
            }

            return Results.Ok(new
                              {
                                  imported = 0, updated = 0, skipped = skippedCount, reviewLogs = 0,
                                  skippedWords = skippedWords.Take(50).ToList(),
                                  skippedWordsReadingMismatch = skippedWordsReadingMismatch.Take(50).ToList(),
                                  skippedWordsNoReviews = skippedWordsNoReviews.Take(50).ToList(), skippedCountNoReviews,
                                  archivedRedundant, restoredCards = 0, pruned = 0
                              });
        }

        await using var transaction = await userContext.Database.BeginTransactionAsync();
        try
        {
            var restoredCards = await CardRestoreService.AutoRestoreAsync(
                userContext, userId, cardsToAdd, restoreSchedule: false,
                pendingReviewTimes: card => processedPairs.TryGetValue(card.WordKey(), out var processed)
                    ? processed.AllReviewLogs.Select(l => l.ReviewDateTime)
                    : []);

            var batch = await cardBatches.BeginAsync(userId, CardBatchDetails.Of(CardBatchKind.AnkiConnect, request.DeckName), null, request.BatchId);
            batch.Stamp(cardsToAdd);

            // Insert new cards
            if (cardsToAdd.Count > 0)
            {
                await userContext.FsrsCards.AddRangeAsync(cardsToAdd);
                await userContext.SaveChangesAsync();
            }

            // Handle review logs
            var logsToAdd = new List<FsrsReviewLog>();
            var allCards = cardsToAdd.Concat(cardsToUpdate).ToList();
            var updatedCards = cardsToUpdate.ToHashSet();
            var liveTimesByCard = new Dictionary<FsrsCard, HashSet<DateTime>>();

            foreach (var card in allCards)
            {
                var key = card.WordKey();

                // Get ALL review logs for this card (including from duplicates)
                if (!processedPairs.TryGetValue(key, out var processed))
                    continue;

                // Jiten's own history is kept and Anki's merged into it. A review already stored for the
                // same second is that same review re-imported, so repeating an import adds nothing.
                var knownReviewTimes = card.ReviewLogs.Select(l => ReviewLogPacker.TruncateToSecond(l.ReviewDateTime)).ToHashSet();
                liveTimesByCard[card] = knownReviewTimes;
                var statelessLogsByTime = card.ReviewLogs.Where(l => l.State == null)
                                              .GroupBy(l => ReviewLogPacker.TruncateToSecond(l.ReviewDateTime))
                                              .ToDictionary(g => g.Key, g => g.First());
                var mergedLogs = new List<FsrsReviewLog>();
                var statesFilled = false;

                foreach (var log in processed.AllReviewLogs)
                {
                    // Validate rating
                    if (log.Rating is < FsrsRating.Again or > FsrsRating.Easy)
                        continue;

                    var reviewSecond = ReviewLogPacker.TruncateToSecond(log.ReviewDateTime);
                    if (!knownReviewTimes.Add(reviewSecond))
                    {
                        if (log.State != null && statelessLogsByTime.Remove(reviewSecond, out var stateless))
                        {
                            stateless.State = log.State;
                            statesFilled = true;
                        }

                        continue;
                    }

                    mergedLogs.Add(new FsrsReviewLog
                                   {
                                       CardId = card.CardId, Rating = log.Rating, ReviewDateTime = log.ReviewDateTime,
                                       ReviewDuration = log.ReviewDuration, State = log.State,
                                   });
                }

                logsToAdd.AddRange(mergedLogs);

                if (updatedCards.Contains(card))
                {
                    if (mergedLogs.Count > 0)
                        card.Lapses = CountLapsesFromLogs(card.ReviewLogs.Concat(mergedLogs), lapseScheduler);
                    else if (statesFilled)
                        card.Lapses = LowerLapsesOnly(card.Lapses, CountLapsesFromLogs(card.ReviewLogs, lapseScheduler));
                }
                else
                {
                    // Anki's own counter covers history the export left out; the log replay covers Anki decks that never tracked it.
                    card.Lapses = Math.Max(cardToAnkiMap[card].Card.Lapses, CountLapsesFromLogs(mergedLogs, lapseScheduler));
                }

                if (lapseScheduler.Version == FsrsVersion.V7)
                    AdoptAnkiMemoryState(card, card.ReviewLogs.Concat(mergedLogs).ToList(), lapseScheduler);
            }

            if (logsToAdd.Count > 0)
            {
                await userContext.FsrsReviewLogs.AddRangeAsync(logsToAdd);
            }

            await userContext.SaveChangesAsync();

            // A form forgotten and re-imported would otherwise keep a copy of these reviews in its archive
            // row, counted a second time by every whole-history statistic. knownReviewTimes ends the merge
            // loop holding every review now live on the card, Jiten's own and the file's.
            var droppedFromArchive = await CardArchiveService.DropReviewsHeldLiveAsync(
                userContext, userId, allCards,
                card => liveTimesByCard.TryGetValue(card, out var times) ? times : []);
            if (droppedFromArchive > 0)
                await userContext.SaveChangesAsync();

            var pruned = await WordFormHelper.PruneRedundantForms(userContext, wordFormCache, userId, parsedWordIds);
            if (pruned > 0)
                await userContext.SaveChangesAsync();
            await cardBatches.CompleteAsync(batch);

            await transaction.CommitAsync();

            // Chunked uploads hit this once per chunk; the dirty flags let the sweeps rebuild once instead.
            await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
            await ReviewRollupHelper.MarkDirty(userContext, userId);
            await userContext.SaveChangesAsync();

            logger.LogInformation(
                                  "Anki import completed: UserId={UserId}, Imported={Imported}, Updated={Updated}, Skipped={Skipped}, Logs={Logs}, NotFound={NotFound}, Archived={Archived}, Restored={Restored}, Pruned={Pruned}",
                                  userId, cardsToAdd.Count, cardsToUpdate.Count, skippedCount, logsToAdd.Count, skippedWords.Count,
                                  archivedRedundant, restoredCards, pruned
                                 );

            return Results.Ok(new
                              {
                                  imported = cardsToAdd.Count, updated = cardsToUpdate.Count, skipped = skippedCount,
                                  reviewLogs = logsToAdd.Count, skippedWords = skippedWords, skippedWordsReadingMismatch,
                                  skippedWordsNoReviews = skippedWordsNoReviews.ToList(), skippedCountNoReviews = skippedCountNoReviews,
                                  archivedRedundant, restoredCards, pruned
                              });
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            await transaction.RollbackAsync();
            throw;
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync();
            logger.LogError(ex, "Anki import failed");
            return Results.Problem("Import failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Add a single word for the current user.
    /// </summary>
    /// <returns></returns>
    [HttpPost("vocabulary/add/{wordId}/{readingIndex}")]
    public async Task<IResult> AddKnownWord(int wordId, byte readingIndex)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var upsert = await userService.AddKnownWord(wordId, readingIndex);

        await WordFormHelper.RemoveRedundantKanaSrsCards(userContext, wordFormCache, userId, wordId, readingIndex);
        await userContext.SaveChangesAsync();

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();

        if (upsert.Restored > 0)
            await MarkReviewRollupDirty(userId);

        return Results.Ok(new
                          {
                              restored = upsert.Restored,
                              restoredReviews = upsert.Restored > 0 ? await CountRestoredReviews(userId, wordId, readingIndex) : 0
                          });
    }

    /// <summary>Review count of a just-restored card, for the toast that tells the user their history came back.</summary>
    private Task<int> CountRestoredReviews(string userId, int wordId, byte readingIndex)
        => userContext.FsrsReviewLogs
                      .CountAsync(l => l.Card.UserId == userId
                                       && l.Card.WordId == wordId
                                       && l.Card.ReadingIndex == readingIndex);

    /// <summary>
    /// Remove a single word for the current user.
    /// </summary>
    /// <returns></returns>
    [HttpPost("vocabulary/remove/{wordId}/{readingIndex}")]
    public async Task<IResult> RemoveKnownWord(int wordId, byte readingIndex)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        await userService.RemoveKnownWord(wordId, readingIndex);

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();

        return Results.Ok();
    }

    [HttpPost("vocabulary/blacklist/{wordId}/{readingIndex}")]
    public async Task<IResult> BlacklistWord(int wordId, byte readingIndex)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        await userService.BlacklistWords([new DeckWord { WordId = wordId, ReadingIndex = readingIndex }], CardSource.ManualSingle);

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();

        return Results.Ok();
    }

    /// <summary>
    /// Add known words for the current user by frequency rank range (inclusive).
    /// Only readings whose per-reading frequency rank falls within the range are imported.
    /// </summary>
    [HttpPost("vocabulary/import-from-frequency/{minFrequency:int}/{maxFrequency:int}")]
    public async Task<IResult> ImportWordsFromFrequency(int minFrequency, int maxFrequency)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (minFrequency < 0 || maxFrequency < minFrequency || maxFrequency > 10000)
            return Results.BadRequest("Invalid frequency range");

        var (seeded, wordsInRange) = await cardBatches.SeedFrequencyRangeAsync(userId, minFrequency, maxFrequency,
                                                                               new CardBatchDetails
                                                                               {
                                                                                   Kind = CardBatchKind.FrequencyRange, MinRank = Math.Max(1, minFrequency),
                                                                                   MaxRank = maxFrequency
                                                                               });
        if (wordsInRange == 0)
            return Results.BadRequest("No readings found for the requested frequency range");

        logger.LogInformation("User imported words from frequency range: UserId={UserId}, MinFreq={MinFrequency}, MaxFreq={MaxFrequency}, WordCount={WordCount}, FormCount={FormCount}, PrunedCount={PrunedCount}",
                              userId, minFrequency, maxFrequency, seeded.InsertedWords, seeded.Inserted, seeded.Pruned);
        return Results.Ok(new { words = seeded.InsertedWords, forms = seeded.Inserted, pruned = seeded.Pruned, batchId = seeded.BatchId });
    }

    [HttpGet("vocabulary/wanikani-levels")]
    [SwaggerOperation(Summary = "WaniKani vocabulary size per level",
                      Description = "Distinct words in WaniKani levels 1 to N, at index N - 1.")]
    public IResult GetWaniKaniLevelWordCounts() => Results.Ok(WaniKaniVocabulary.CumulativeWordCounts);

    [HttpPost("vocabulary/import-from-wanikani-level/{level:int}")]
    [SwaggerOperation(Summary = "Add the vocabulary of WaniKani levels 1 to the given level as known words")]
    public async Task<IResult> ImportWordsFromWaniKaniLevel(int level)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (level < 1 || level > WaniKaniVocabulary.MaxLevel)
            return Results.BadRequest("Invalid WaniKani level");

        var now = DateTime.UtcNow;
        var cards = WaniKaniVocabulary.FormsUpTo(level)
                                      .Select(f => new FsrsCard(userId, f.WordId, f.ReadingIndex, due: now, lastReview: now, state: FsrsState.Mastered))
                                      .ToList();
        var seeded = await cardBatches.SeedAsync(userId, cards, new CardBatchDetails { Kind = CardBatchKind.WaniKaniLevels, MaxLevel = level });

        logger.LogInformation("User imported WaniKani levels: UserId={UserId}, Level={Level}, WordCount={WordCount}, FormCount={FormCount}, PrunedCount={PrunedCount}",
                              userId, level, seeded.InsertedWords, seeded.Inserted, seeded.Pruned);
        return Results.Ok(new { words = seeded.InsertedWords, forms = seeded.Inserted, pruned = seeded.Pruned, batchId = seeded.BatchId });
    }

    [HttpPost("vocabulary/import-from-wanikani")]
    [SwaggerOperation(Summary = "Add words studied on WaniKani as review cards",
                      Description = "Takes the vocabulary the client read from the WaniKani API; the WaniKani token never reaches this server. Each card gets a review history rebuilt from its stage, milestone dates and answer totals; burned words are mastered.")]
    public async Task<IResult> ImportWordsFromWaniKani([FromBody] ImportFromWaniKaniRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var words = (request?.Words ?? [])
                    .Where(w => !string.IsNullOrWhiteSpace(w.Characters) && WaniKaniCardBuilder.IsStudiedStage(w.SrsStage))
                    .DistinctBy(w => w.Characters)
                    .ToList();
        if (words.Count == 0) return Results.BadRequest("No words provided");
        if (words.Count > ImportFromWaniKaniRequest.MaxWords) return Results.BadRequest("Too many words");

        var forms = new Dictionary<(int WordId, byte ReadingIndex), WaniKaniWord>();
        var outsideList = new List<(WaniKaniWord Source, string Word, string Reading)>();

        void Keep((int WordId, byte ReadingIndex) form, WaniKaniWord word)
        {
            if (!forms.TryGetValue(form, out var current) || word.SrsStage > current.SrsStage)
                forms[form] = word;
        }

        var unmatched = new List<string>();
        foreach (var word in words)
        {
            if (WaniKaniVocabulary.TryResolve(word.Characters, out var form))
            {
                Keep(form, word);
                continue;
            }

            var bare = word.Characters.Replace("〜", "").Replace("～", "").Trim();
            if (bare.Length == 0)
                unmatched.Add(word.Characters);
            else
                outsideList.Add((word, bare, word.Reading?.Trim() ?? ""));
        }

        if (outsideList.Count > 0)
        {
            var lookup = await Parser.Parser.GetWordsDirectLookupByReading(
                contextFactory, outsideList.Select(w => (w.Word, w.Reading)).Distinct().ToList());
            foreach (var word in outsideList)
            {
                if (lookup.TryGetValue((word.Word, word.Reading), out var hit))
                    Keep((hit.WordId, hit.ReadingIndex), word.Source);
                else
                    unmatched.Add(word.Source.Characters);
            }
        }

        var now = DateTime.UtcNow;
        var scheduler = await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, CardType.Word, enableFuzzing: false);
        var cards = forms.Select(f => WaniKaniCardBuilder.Build(
                                     userId, f.Key,
                                     new WaniKaniProgress(f.Value.SrsStage, f.Value.StartedAt, f.Value.PassedAt, f.Value.BurnedAt, f.Value.AvailableAt,
                                                          f.Value.Reviews, f.Value.Incorrect),
                                     now, scheduler))
                         .ToList();
        var seeded = await cardBatches.SeedAsync(userId, cards, CardBatchDetails.Of(CardBatchKind.WaniKaniProgress));
        if (seeded.Inserted > 0)
            await MarkReviewRollupDirty(userId);

        logger.LogInformation("User imported WaniKani progress: UserId={UserId}, Received={Received}, WordCount={WordCount}, FormCount={FormCount}, Unmatched={Unmatched}",
                              userId, words.Count, seeded.InsertedWords, seeded.Inserted, unmatched.Count);
        return Results.Ok(new
                          {
                              words = seeded.InsertedWords, forms = seeded.Inserted, matched = words.Count - unmatched.Count,
                              unmatched = unmatched.Count, unmatchedWords = unmatched.Take(ImportSkippedWord.MaxReturned), batchId = seeded.BatchId
                          });
    }

    [HttpGet("vocabulary/batches")]
    [SwaggerOperation(Summary = "List bulk card additions",
                      Description = "Imports and other bulk additions, newest first, each with how many cards an undo would remove now.")]
    public async Task<IResult> GetCardBatches([FromQuery] int offset = 0, [FromQuery] int limit = 20)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        return Results.Ok(await cardBatches.ListAsync(userId, Math.Max(0, offset), Math.Clamp(limit, 1, 50)));
    }

    [HttpPost("vocabulary/batches/{batchId:guid}/undo")]
    [SwaggerOperation(Summary = "Undo a bulk card addition",
                      Description = "Removes the cards the batch added, keeping any reviewed or changed since. Repeating it does nothing.")]
    public async Task<IResult> UndoCardBatch(Guid batchId)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var result = await cardBatches.UndoAsync(userId, batchId);
        if (result == null) return Results.NotFound();

        logger.LogInformation("User undid card batch: UserId={UserId}, BatchId={BatchId}, Removed={Removed}, Kept={Kept}, AlreadyUndone={AlreadyUndone}",
                              userId, batchId, result.Removed, result.Kept, result.AlreadyUndone);
        return Results.Ok(result);
    }

    /// <summary>
    /// Get user metadata
    /// </summary>
    [HttpGet("metadata")]
    public async Task<IResult> GetMetadata()
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var metadata = await userContext.UserMetadatas.SingleOrDefaultAsync(m => m.UserId == userId);
        if (metadata == null)
            return Results.Ok(new UserMetadata());

        return Results.Ok(metadata);
    }

    /// <summary>
    /// Queue a coverage refresh
    /// </summary>
    [HttpPost("coverage/refresh")]
    public async Task<IResult> RefreshCoverage()
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var cooldownSeconds = 90;
        var lockKey = $"jiten:coverage-refresh:{userId}";

        try
        {
            var redisDb = redis.GetDatabase();
            var lockAcquired = await redisDb.StringSetAsync(
                lockKey,
                DateTime.UtcNow.ToString("O"),
                TimeSpan.FromSeconds(cooldownSeconds),
                When.NotExists);

            if (!lockAcquired)
            {
                var ttl = await redisDb.KeyTimeToLiveAsync(lockKey);
                var retryAfter = ttl.HasValue ? (int)Math.Ceiling(ttl.Value.TotalSeconds) : cooldownSeconds;
                logger.LogInformation("Coverage refresh already in progress for user {UserId}, retry after {RetryAfter}s", userId, retryAfter);
                return Results.Json(new { status = "already_in_progress", retryAfterSeconds = retryAfter });
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Redis unavailable for coverage refresh lock, proceeding without deduplication");
        }

        await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        await userContext.SaveChangesAsync();
        backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserCoverage(userId));

        return Results.Json(new { status = "queued" });
    }

    /// <summary>
    /// Get deck preference for a specific deck
    /// </summary>
    [HttpGet("deck-preferences/{deckId}")]
    public async Task<IResult> GetDeckPreference(int deckId)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var preference = await userContext.UserDeckPreferences
                                          .AsNoTracking()
                                          .FirstOrDefaultAsync(p => p.UserId == userId && p.DeckId == deckId);

        if (preference == null)
            return Results.Ok(new { deckId, status = DeckStatus.None, isFavourite = false, isIgnored = false });

        return Results.Ok(new { preference.DeckId, preference.Status, preference.IsFavourite, preference.IsIgnored });
    }

    /// <summary>
    /// Set favourite status for a deck
    /// </summary>
    [HttpPost("deck-preferences/{deckId}/favourite")]
    public async Task<IResult> SetFavourite(int deckId, [FromBody] SetFavouriteRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var preference = await userContext.UserDeckPreferences
                                          .FirstOrDefaultAsync(p => p.UserId == userId && p.DeckId == deckId);

        if (preference == null)
        {
            preference = new UserDeckPreference { UserId = userId, DeckId = deckId };
            userContext.UserDeckPreferences.Add(preference);
        }

        if (request.IsFavourite && preference.IsIgnored)
            return Results.BadRequest("A deck cannot be both favourited and ignored");

        preference.IsFavourite = request.IsFavourite;
        try
        {
            await userContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation() && userContext.Entry(preference).State == EntityState.Added)
        {
            userContext.ChangeTracker.Clear();
            await userContext.UserDeckPreferences
                             .Where(p => p.UserId == userId && p.DeckId == deckId && !(request.IsFavourite && p.IsIgnored))
                             .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsFavourite, request.IsFavourite));
            preference = await userContext.UserDeckPreferences.AsNoTracking()
                                          .FirstAsync(p => p.UserId == userId && p.DeckId == deckId);
        }

        return Results.Ok(new { preference.DeckId, preference.Status, preference.IsFavourite, preference.IsIgnored });
    }

    /// <summary>
    /// Set ignore status for a deck
    /// </summary>
    [HttpPost("deck-preferences/{deckId}/ignore")]
    public async Task<IResult> SetIgnore(int deckId, [FromBody] SetIgnoreRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var preference = await userContext.UserDeckPreferences
                                          .FirstOrDefaultAsync(p => p.UserId == userId && p.DeckId == deckId);

        if (preference == null)
        {
            preference = new UserDeckPreference { UserId = userId, DeckId = deckId };
            userContext.UserDeckPreferences.Add(preference);
        }

        if (request.IsIgnored && preference.IsFavourite)
            return Results.BadRequest("A deck cannot be both favourited and ignored");

        preference.IsIgnored = request.IsIgnored;
        await userContext.SaveChangesAsync();

        return Results.Ok(new { preference.DeckId, preference.Status, preference.IsFavourite, preference.IsIgnored });
    }

    /// <summary>
    /// Set status for a deck
    /// </summary>
    [HttpPost("deck-preferences/{deckId}/status")]
    public async Task<IResult> SetDeckStatus(int deckId, [FromBody] SetDeckStatusRequest request)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (request.Date is { } requested && !MediaListEntryHelper.IsAllowedDate(requested))
            return Results.BadRequest(new { message = DateOutOfRangeMessage });

        DateOnly? date = request.DateUnknown ? null : request.Date ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var deck = await jitenContext.Decks.AsNoTracking()
                                     .Where(d => d.DeckId == deckId)
                                     .Select(d => new
                                                  {
                                                      d.ParentDeckId,
                                                      Parent = d.ParentDeck == null
                                                          ? null
                                                          : new { d.ParentDeck.OriginalTitle, d.ParentDeck.RomajiTitle, d.ParentDeck.EnglishTitle }
                                                  })
                                     .FirstOrDefaultAsync();
        var previous = await TakeSnapshotsAsync(userId, deck?.ParentDeckId is { } seriesDeckId ? [deckId, seriesDeckId] : [deckId]);
        var outcome = await DeckPreferenceHelper.ApplyStatusesAsync(userContext, jitenContext, userId, [(deckId, request.Status)],
                                                                    overwriteExisting: true, skipIgnored: false,
                                                                    date, request.NewEntry, request.UndoCompletion, recordNewDrop: true);
        if (outcome.SkippedFull > 0)
            return Results.BadRequest(new { message = MediaListEntryHelper.HistoryFullMessage });

        var preference = outcome.Preferences[deckId];
        await SnapshotCoverageAtFinishAsync(userId, [preference.CurrentEntry]);
        await userContext.SaveChangesAsync();

        if (outcome.TotalsChanged)
        {
            backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserAccomplishments(userId));
        }

        // Auto-cascade status to parent deck
        int? parentDeckId = null;
        DeckStatus? parentStatus = null;
        bool allChildrenCompleted = false;

        if (deck?.ParentDeckId != null)
        {
            var result = await UpdateParentDeckStatus(userId, deck.ParentDeckId.Value, request.Status, date, changedVolumeIds: [deckId]);
            parentDeckId = result.ParentDeckId;
            parentStatus = result.ParentStatus;
            allChildrenCompleted = result.AllChildrenCompleted;
            if (allChildrenCompleted)
                parentDeckId ??= deck.ParentDeckId;
        }

        await smartDeckDirty.MarkDirty(userId);

        var listEntry = preference.Status == DeckStatus.None
            ? null
            : (await MediaListEntryHelper.BuildSummariesAsync(userContext, jitenContext, userId, [deckId], [deckId])).GetValueOrDefault(deckId);

        return Results.Ok(new
                          {
                              preference.DeckId, preference.Status, preference.IsFavourite, preference.IsIgnored, listEntry, parentDeckId, parentStatus,
                              allChildrenCompleted, parent = allChildrenCompleted ? deck?.Parent : null, previous
                          });
    }

    /// <summary>Coverage is only meaningful for a completion recorded on the day; a back-dated one would show today's knowledge.</summary>
    private async Task SnapshotCoverageAtFinishAsync(string userId, IEnumerable<UserMediaListEntry?> entries)
    {
        var earliest = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        var finished = entries.OfType<UserMediaListEntry>()
                              .Where(e => e is { State: MediaListEntryState.Completed, CoverageAtFinish: null, FinishedOn: { } finishedOn } &&
                                          finishedOn >= earliest)
                              .ToList();
        if (finished.Count == 0)
            return;

        var coverage = await UserCoverageChunkHelper.GetCoverage(userContext, userId, finished.Select(e => e.DeckId).Distinct().ToList());
        foreach (var entry in finished)
        {
            if (coverage.MatureCoverage.TryGetValue(entry.DeckId, out var mature))
                entry.CoverageAtFinish = Math.Min(mature + coverage.YoungCoverage.GetValueOrDefault(entry.DeckId), 100f);
        }
    }

    /// <param name="changedVolumeIds">Volumes whose change prompted this; when it starts a series pass, their current entries belong to it.</param>
    private async Task<(int? ParentDeckId, DeckStatus? ParentStatus, bool AllChildrenCompleted)> UpdateParentDeckStatus(
        string userId, int parentDeckId, DeckStatus childNewStatus, DateOnly? date, bool setOnSeries = false,
        IReadOnlyCollection<int>? changedVolumeIds = null)
    {
        var siblingIds = await jitenContext.Decks.AsNoTracking()
                                           .Where(d => d.ParentDeckId == parentDeckId)
                                           .Select(d => d.DeckId)
                                           .ToListAsync();

        var parentPref = await userContext.UserDeckPreferences
                                          .Include(p => p.CurrentEntry)
                                          .FirstOrDefaultAsync(p => p.UserId == userId && p.DeckId == parentDeckId);

        var previousParentStatus = parentPref?.Status ?? DeckStatus.None;
        var allCompleted = (await MediaListEntryHelper.CompletedUnitIdsAsync(userContext, userId, parentDeckId, siblingIds)).Count == siblingIds.Count;
        var newParentStatus = MediaListEntryHelper.ResolveSeriesStatus(previousParentStatus, allCompleted, childNewStatus, setOnSeries);
        var allChildrenCompleted = allCompleted && newParentStatus is not (DeckStatus.Completed or DeckStatus.Dropped);

        if (newParentStatus == previousParentStatus)
            return (null, null, allChildrenCompleted);

        if (parentPref != null && MediaListEntryHelper.StartsEntry(parentPref, newParentStatus, newEntry: false) &&
            (await MediaListEntryHelper.FullHistoryDeckIdsAsync(userContext, userId, [parentDeckId])).Count > 0)
            return (null, null, allChildrenCompleted);

        if (parentPref == null)
        {
            parentPref = new UserDeckPreference { UserId = userId, DeckId = parentDeckId };
            userContext.UserDeckPreferences.Add(parentPref);
        }

        var previousEntry = parentPref.CurrentEntry;
        MediaListEntryHelper.ApplyStatus(userContext, parentPref, newParentStatus, date, newEntry: false);
        parentPref.Status = newParentStatus;
        if (parentPref.CurrentEntry is { State: MediaListEntryState.InProgress } startedPass && startedPass != previousEntry && changedVolumeIds is { Count: > 0 })
        {
            var volumeEntries = await userContext.UserDeckPreferences
                                                 .Where(p => p.UserId == userId && changedVolumeIds.Contains(p.DeckId) && p.CurrentEntry != null &&
                                                             p.CurrentEntry.SeriesEntryId == null)
                                                 .Select(p => p.CurrentEntry!)
                                                 .ToListAsync();
            foreach (var volumeEntry in volumeEntries)
                volumeEntry.SeriesEntry = startedPass;
        }

        await userContext.SaveChangesAsync();

        if (previousParentStatus == DeckStatus.Completed)
            backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserAccomplishments(userId));

        return (parentDeckId, newParentStatus, allChildrenCompleted);
    }

    /// <summary>
    /// Delete all preferences for a deck
    /// </summary>
    [HttpDelete("deck-preferences/{deckId}")]
    public async Task<IResult> DeleteDeckPreference(int deckId)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var preference = await userContext.UserDeckPreferences
                                          .FirstOrDefaultAsync(p => p.UserId == userId && p.DeckId == deckId);

        if (preference == null)
            return Results.Ok(new { deleted = false });

        await MediaListEntryHelper.RemoveReadsAsync(userContext, userId, [deckId]);
        userContext.UserDeckPreferences.Remove(preference);
        await userContext.SaveChangesAsync();
        await UnpinAsync(userId, [deckId]);
        await smartDeckDirty.MarkDirty(userId);
        backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserAccomplishments(userId));

        return Results.Ok(new { deleted = true });
    }

    /// <summary>
    /// Export all FSRS cards and review logs for the current user as JSON.
    /// </summary>
    /// <param name="includeWordText">Adds the surface and kana reading of every form, so a backup stays readable without JMdict ids.</param>
    [HttpGet("vocabulary/export")]
    [EnableRateLimiting("import-export")]
    public async Task<IResult> ExportVocabulary([FromQuery] bool includeWordText = false)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var cards = await userContext.WordCards
                                     .AsNoTracking()
                                     .Include(c => c.ReviewLogs)
                                     .Where(c => c.UserId == userId)
                                     .OrderBy(c => c.WordId)
                                     .ThenBy(c => c.ReadingIndex)
                                     .ToListAsync();

        var archiveRows = await userContext.WordCardArchives
                                           .AsNoTracking()
                                           .Where(a => a.UserId == userId)
                                           .OrderBy(a => a.WordId)
                                           .ThenBy(a => a.ReadingIndex)
                                           .ToListAsync();

        var activityRows = await userContext.UserReviewDailies
                                            .AsNoTracking()
                                            .Where(d => d.UserId == userId)
                                            .OrderBy(d => d.LocalDate)
                                            .ToListAsync();

        // Sentences and notes attach to words, not to cards, so they are exported whole rather than joined
        // against the collection: a word the user has no card for still keeps what they wrote about it.
        var sentenceRows = await userContext.UserExampleSentences
                                            .AsNoTracking()
                                            .Where(e => e.UserId == userId)
                                            .OrderBy(e => e.WordId)
                                            .ThenBy(e => e.ReadingIndex)
                                            .ThenBy(e => e.SortOrder)
                                            .ToListAsync();

        var meaningRows = await userContext.UserCustomMeanings
                                           .AsNoTracking()
                                           .Where(m => m.UserId == userId)
                                           .OrderBy(m => m.WordId)
                                           .ToListAsync();

        var kanjiNoteRows = await userContext.UserKanjiNotes
                                             .AsNoTracking()
                                             .Where(n => n.UserId == userId)
                                             .OrderBy(n => n.KanjiCharacter)
                                             .ToListAsync();

        var batchRows = await userContext.CardBatches
                                         .AsNoTracking()
                                         .Where(b => b.UserId == userId)
                                         .OrderBy(b => b.CreatedAt)
                                         .ToListAsync();

        var kanjiCards = await userContext.KanjiCards
                                          .AsNoTracking()
                                          .Include(c => c.ReviewLogs)
                                          .Where(c => c.UserId == userId)
                                          .OrderBy(c => c.KanjiCharacter)
                                          .ToListAsync();

        var kanjiArchiveRows = await userContext.KanjiCardArchives
                                                .AsNoTracking()
                                                .Where(a => a.UserId == userId)
                                                .OrderBy(a => a.KanjiCharacter)
                                                .ToListAsync();

        Dictionary<(int, short), JmDictWordForm> wordForms = [];
        if (includeWordText)
        {
            var textWordIds = cards.Select(c => c.RequireWordId())
                                   .Concat(archiveRows.Select(a => a.RequireWordId()))
                                   .Concat(sentenceRows.Select(s => s.WordId))
                                   .Concat(meaningRows.Select(m => m.WordId))
                                   .Distinct().ToList();
            if (textWordIds.Count > 0)
                wordForms = await WordFormHelper.LoadWordForms(jitenContext, textWordIds);
        }

        var exportDto = new FsrsExportDto
                        {
                            ExportDate = DateTime.UtcNow, UserId = userId, TotalCards = cards.Count,
                            TotalReviews = cards.Sum(c => c.ReviewLogs.Count), Cards = cards.Select(c => new FsrsCardExportDto
                                {
                                    WordId = c.RequireWordId(), ReadingIndex = c.ReadingIndex,
                                    Text = FormText(c.RequireWordId(), c.ReadingIndex), Reading = FormReading(c.RequireWordId(), c.ReadingIndex)
                                }.WithSchedule(c)).ToList(),
                            Batches = batchRows.Select(b => new CardBatchExportDto
                                                            {
                                                                BatchId = b.BatchId,
                                                                CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(b.CreatedAt, DateTimeKind.Utc))
                                                                    .ToUnixTimeSeconds(),
                                                                CardCount = b.CardCount, Details = b.Details, CardState = b.CardState,
                                                                Undone = b.Undone
                                                            }).ToList(),
                            Archive = archiveRows.Select(a => new FsrsCardArchiveExportDto
                                {
                                    WordId = a.RequireWordId(), ReadingIndex = a.ReadingIndex, CoveringReadingIndex = a.CoveringReadingIndex,
                                    Text = FormText(a.RequireWordId(), a.ReadingIndex), Reading = FormReading(a.RequireWordId(), a.ReadingIndex),
                                    CoveringText = a.CoveringReadingIndex.HasValue ? FormText(a.RequireWordId(), a.CoveringReadingIndex.Value) : null
                                }.WithSchedule(a)).ToList(),
                            ReviewActivity = activityRows.Select(d => new UserReviewDailyExportDto
                                                                      {
                                                                          LocalDate = d.LocalDate.ToString("yyyy-MM-dd"),
                                                                          ReviewCount = d.ReviewCount,
                                                                          CorrectCount = d.CorrectCount,
                                                                          NewCardCount = d.NewCardCount,
                                                                          TotalDurationMs = d.TotalDurationMs,
                                                                          KanjiReviewCount = d.KanjiReviewCount
                                                                      }).ToList(),
                            CustomSentences = sentenceRows.Select(s => new UserExampleSentenceExportDto
                                                                       {
                                                                           WordId = s.WordId, ReadingIndex = s.ReadingIndex,
                                                                           Text = s.Text, Source = s.Source, SortOrder = s.SortOrder,
                                                                           CreatedAt = new DateTimeOffset(s.CreatedAt).ToUnixTimeSeconds(),
                                                                           WordText = FormText(s.WordId, s.ReadingIndex),
                                                                           WordReading = FormReading(s.WordId, s.ReadingIndex)
                                                                       }).ToList(),
                            CustomMeanings = meaningRows.Select(m => new UserCustomMeaningExportDto
                                                                     {
                                                                         WordId = m.WordId, Text = m.Text, CardNote = m.CardNote,
                                                                         CreatedAt = new DateTimeOffset(m.CreatedAt).ToUnixTimeSeconds(),
                                                                         UpdatedAt = new DateTimeOffset(m.UpdatedAt).ToUnixTimeSeconds(),
                                                                         WordText = FormText(m.WordId, 0),
                                                                         WordReading = FormReading(m.WordId, 0)
                                                                     }).ToList(),
                            KanjiNotes = kanjiNoteRows.Count == 0
                                ? null
                                : kanjiNoteRows.Select(n => new UserKanjiNoteExportDto
                                                            {
                                                                Character = n.KanjiCharacter, Keyword = n.Keyword, Text = n.Text, CardNote = n.CardNote,
                                                                CreatedAt = new DateTimeOffset(n.CreatedAt).ToUnixTimeSeconds(),
                                                                UpdatedAt = new DateTimeOffset(n.UpdatedAt).ToUnixTimeSeconds()
                                                            }).ToList(),
                            KanjiCards = kanjiCards.Count == 0
                                ? null
                                : kanjiCards.Select(c => new FsrsKanjiCardExportDto { Character = c.KanjiCharacter! }.WithSchedule(c)).ToList(),
                            KanjiArchive = kanjiArchiveRows.Count == 0
                                ? null
                                : kanjiArchiveRows.Select(a => new FsrsKanjiCardArchiveExportDto { Character = a.KanjiCharacter! }.WithSchedule(a))
                                                  .ToList()
                        };

        logger.LogInformation(
            "User exported vocabulary: UserId={UserId}, CardCount={CardCount}, ReviewCount={ReviewCount}, ArchiveCount={ArchiveCount}, ActivityDays={ActivityDays}, Sentences={Sentences}, Meanings={Meanings}, WordText={WordText}",
            userId, exportDto.TotalCards, exportDto.TotalReviews, archiveRows.Count, activityRows.Count, sentenceRows.Count,
            meaningRows.Count, includeWordText);

        return Results.Ok(exportDto);

        string? FormText(int wordId, byte readingIndex)
            => wordForms.GetValueOrDefault((wordId, (short)readingIndex))?.Text;

        string? FormReading(int wordId, byte readingIndex)
        {
            var form = wordForms.GetValueOrDefault((wordId, (short)readingIndex));
            if (form == null) return null;
            return form.FormType == JmDictFormType.KanaForm ? form.Text : RubyTextHelper.KanaFromRubyText(form.RubyText);
        }
    }

    /// <summary>
    /// Export user's vocabulary as a TXT organised by learning state.
    /// </summary>
    [HttpGet("vocabulary/export-words")]
    [EnableRateLimiting("import-export")]
    [Produces("text/plain")]
    public async Task<IResult> ExportWords(
        [FromQuery] bool exportKanaOnly = false,
        [FromQuery] bool exportMastered = true,
        [FromQuery] bool exportMature = true,
        [FromQuery] bool exportYoung = true,
        [FromQuery] bool exportBlacklisted = true)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (!exportMastered && !exportMature && !exportYoung && !exportBlacklisted)
            return Results.BadRequest("At least one category must be selected");

        var cards = await userContext.WordCards
                                     .AsNoTracking()
                                     .Where(c => c.UserId == userId)
                                     .OrderBy(c => c.WordId)
                                     .ThenBy(c => c.ReadingIndex)
                                     .ToListAsync();

        if (cards.Count == 0)
        {
            return Results.NoContent();
        }

        var masteredCards = new List<FsrsCard>();
        var matureCards = new List<FsrsCard>();
        var youngCards = new List<FsrsCard>();
        var blacklistedCards = new List<FsrsCard>();

        var knownStates = await userService.GetKnownWordsState(cards.Select(c => c.WordKey()));

        foreach (var card in cards)
        {
            var states = knownStates[card.WordKey()];

            if (exportMastered && states.Contains(KnownState.Mastered))
            {
                masteredCards.Add(card);
            }

            if (exportBlacklisted && states.Contains(KnownState.Blacklisted))
            {
                blacklistedCards.Add(card);
            }

            if (exportMature && states.Contains(KnownState.Mature))
            {
                matureCards.Add(card);
            }

            if (exportYoung && states.Contains(KnownState.Young))
            {
                youngCards.Add(card);
            }
        }

        var allCards = masteredCards.Concat(matureCards).Concat(youngCards).Concat(blacklistedCards).ToList();
        var wordIds = allCards.Select(c => c.RequireWordId()).Distinct().ToList();

        var jmdictWords = await jitenContext.JMDictWords
                                            .AsNoTracking()
                                            .Where(w => wordIds.Contains(w.WordId))
                                            .Select(w => new { w.WordId })
                                            .ToDictionaryAsync(w => w.WordId);
        var exportForms = await WordFormHelper.LoadWordForms(jitenContext, wordIds);

        var txt = new StringBuilder();

        AppendSection("MASTERED", masteredCards);
        AppendSection("MATURE", matureCards);
        AppendSection("YOUNG", youngCards);
        AppendSection("BLACKLISTED", blacklistedCards);

        var txtBytes = Encoding.UTF8.GetBytes(txt.ToString());

        logger.LogInformation(
                              "User exported words: UserId={UserId}, TotalCards={TotalCards}, Mastered={Mastered}, Mature={Mature}, Young={Young}, Blacklisted={Blacklisted}",
                              userId, allCards.Count, masteredCards.Count, matureCards.Count, youngCards.Count, blacklistedCards.Count);

        var dateStr = DateTime.UtcNow.ToString("yyyy-MM-dd");
        return Results.File(txtBytes, "text/plain", $"jiten-vocabulary-export-{dateStr}.txt");

        void AppendSection(string sectionName, List<FsrsCard> sectionCards)
        {
            if (sectionCards.Count == 0) return;

            txt.AppendLine($"=== {sectionName} ===");

            foreach (var card in sectionCards)
            {
                if (!jmdictWords.TryGetValue(card.RequireWordId(), out var word)) continue;
                var form = exportForms.GetValueOrDefault((card.RequireWordId(), (short)card.ReadingIndex));
                if (form == null) continue;

                var reading = form.Text;

                if (!exportKanaOnly && WanaKana.IsKana(reading)) continue;

                txt.AppendLine(reading);
            }
        }
    }

    /// <summary>
    /// Get all FSRS cards for the current user with word information.
    /// </summary>
    [HttpGet("vocabulary/cards")]
    public async Task<IResult> GetCards()
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        var cards = await userContext.WordCards
                                     .AsNoTracking()
                                     .Where(c => c.UserId == userId)
                                     .OrderBy(c => c.Due)
                                     .ToListAsync();

        var wordIds = cards.Select(c => c.RequireWordId()).Distinct().ToList();
        var memoryScheduler = await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, CardType.Word, enableFuzzing: false);

        var cardForms = await WordFormHelper.LoadWordForms(jitenContext, wordIds);
        var cardFormFreqs = await frequencySource.LoadFrequencies(jitenContext, wordIds);

        var result = cards.Select(c =>
        {
            var form = cardForms.GetValueOrDefault((c.RequireWordId(), (short)c.ReadingIndex));
            var formFreq = cardFormFreqs.Resolve(c.RequireWordId(), (short)c.ReadingIndex);

            return new FsrsCardWithWordDto
                   {
                       CardId = c.CardId, WordId = c.RequireWordId(), ReadingIndex = c.ReadingIndex, State = c.State, Step = c.Step,
                       Stability = DoubleExtensions.FiniteOrNull(c.Stability != null ? memoryScheduler.GetStabilityDays(c) : null),
                       Difficulty = c.Difficulty.FiniteOrNull(), Due = c.Due,
                       LastReview = c.LastReview, CreatedAt = c.CreatedAt, WordText = form?.Text ?? "",
                       ReadingType = form != null ? (JmDictReadingType)(int)form.FormType : JmDictReadingType.Reading,
                       FrequencyRank = formFreq.Rank,
                       Lapses = c.Lapses,
                   };
        }).ToList();

        logger.LogInformation("User fetched cards view: UserId={UserId}, CardCount={CardCount}",
                              userId, result.Count);

        return Results.Ok(result);
    }

    /// <summary>
    /// Import FSRS cards and review logs from JSON export.
    /// </summary>
    [HttpPost("vocabulary/import")]
    [EnableRateLimiting("import-export")]
    public async Task<IResult> ImportVocabulary([FromBody] FsrsExportDto exportDto, [FromQuery] bool overwrite = false)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();
        var lapseScheduler = await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, CardType.Word, enableFuzzing: false);

        // Sentences and notes are restorable on their own: a backup carrying only them is still worth importing.
        if (exportDto == null
            || (exportDto.Cards is not { Count: > 0 } && exportDto.CustomSentences is not { Count: > 0 }
                && exportDto.CustomMeanings is not { Count: > 0 } && exportDto.KanjiCards is not { Count: > 0 }
                && exportDto.KanjiArchive is not { Count: > 0 } && exportDto.KanjiNotes is not { Count: > 0 }))
            return Results.BadRequest("Invalid export data");

        exportDto.Cards ??= [];
        DropInvalidRatings(exportDto);

        var result = new FsrsImportResultDto
                     {
                         ValidationErrors = [], CardsImported = 0, CardsSkipped = 0, CardsUpdated = 0, ReviewLogsImported = 0
                     };

        var distinctWordIds = exportDto.Cards.Select(c => c.WordId).Distinct().ToList();

        var wordValidationMap = await jitenContext.WordForms
                                                  .AsNoTracking()
                                                  .Where(wf => distinctWordIds.Contains(wf.WordId))
                                                  .GroupBy(wf => wf.WordId)
                                                  .Select(g => new { WordId = g.Key, ReadingCount = g.Count() })
                                                  .ToDictionaryAsync(w => w.WordId);

        var validCards = new List<FsrsCardExportDto>(exportDto.Cards.Count);
        int skippedNew = 0;
        int skippedRedundant = 0;

        foreach (var card in exportDto.Cards)
        {
            if (card.State == FsrsState.New)
            {
                skippedNew++;
                continue;
            }

            if (!wordValidationMap.TryGetValue(card.WordId, out var wordInfo))
            {
                result.ValidationErrors.Add($"WordId {card.WordId} does not exist in JMDict");
                continue;
            }

            if (card.ReadingIndex >= wordInfo.ReadingCount)
            {
                result.ValidationErrors.Add($"WordId {card.WordId} ReadingIndex {card.ReadingIndex} is invalid");
                continue;
            }

            validCards.Add(card);
        }

        var importWordIds = validCards.Select(c => c.WordId).Distinct().ToList();
        var existingUserCardKeys = await userContext.WordCards
            .AsNoTracking()
            .Where(c => c.UserId == userId && importWordIds.Contains(c.WordId!.Value))
            .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex })
            .ToListAsync();

        var allBackupCardKeys = validCards.Select(c => (c.WordId, c.ReadingIndex))
            .Concat(existingUserCardKeys.Select(k => (k.WordId, k.ReadingIndex)))
            .ToHashSet();
        // A file listing one form twice is malformed rather than fatal: the later entry wins, as it would once the
        // import loop reached it.
        var dtoByKey = new Dictionary<(int WordId, byte ReadingIndex), FsrsCardExportDto>();
        foreach (var card in validCards)
            dtoByKey[(card.WordId, card.ReadingIndex)] = card;

        // The gate works on cards, so each entry is offered as the card it would become, minus the logs: the file's
        // history is only unpacked for the forms actually dropped.
        FsrsCard BackupCard(FsrsCardExportDto dto)
        {
            var card = new FsrsCard(userId, dto.WordId, dto.ReadingIndex);
            FsrsExportMapping.ApplySchedule(card, dto);
            return card;
        }

        var liveBackupKeys = existingUserCardKeys.Select(k => (k.WordId, k.ReadingIndex)).ToHashSet();
        var backupCandidates = dtoByKey.Where(kv => !liveBackupKeys.Contains(kv.Key)).Select(kv => BackupCard(kv.Value)).ToList();
        var overwrittenCounts = overwrite
            ? dtoByKey.Where(kv => liveBackupKeys.Contains(kv.Key))
                      .ToDictionary(kv => kv.Key, kv => kv.Value.ReviewLogs.DistinctBy(l => l.ReviewDateTime).Count())
            : null;

        var archiveImported = await ImportArchiveSection(userId, exportDto.Archive);

        int kanjiLogsImported;
        try
        {
            kanjiLogsImported = await ImportKanjiSections(userId, exportDto, overwrite, result);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Kanji import failed");
            return Results.Problem("Import failed: " + ex.Message);
        }

        // After the file's own archive section, which saves, so a form present in both merges into one row.
        var redundantBackup = await WordFormHelper.ArchiveRedundantImportCards(
            userContext, wordFormCache, userId, backupCandidates, allBackupCardKeys,
            card => dtoByKey[card.WordKey()].ReviewLogs
                                                             .DistinctBy(l => l.ReviewDateTime)
                                                             .Select(l => new PackedReview(
                                                                         l.Rating,
                                                                         DateTimeOffset.FromUnixTimeSeconds(l.ReviewDateTime)
                                                                                       .UtcDateTime,
                                                                         l.ReviewDuration, l.State))
                                                             .ToList(),
            liveCountsAfterImport: overwrittenCounts);
        var archivedRedundant = redundantBackup.Archived;
        if (archivedRedundant > 0)
            await userContext.SaveChangesAsync();

        var redundantKeys = redundantBackup.Covering.Keys.Select(c => c.WordKey()).ToHashSet();
        validCards.RemoveAll(c => redundantKeys.Contains((c.WordId, c.ReadingIndex)));
        skippedRedundant = redundantKeys.Count;

        result.CardsSkipped += skippedNew + skippedRedundant;

        // Carried counters win over a rebuild: they were built under the timezone the backup was taken in, and
        // recomputing would silently re-bucket every day. A file without the section falls back to a rebuild.
        var (activityImported, activitySkippedExisting) = await ImportReviewActivitySection(userId, exportDto.ReviewActivity, overwrite);
        var kanjiRollupStale = activityImported
                               && exportDto.ReviewActivity!.All(d => d.KanjiReviewCount == 0)
                               && await HasKanjiHistory(userId);
        var rollupNeedsRebuild = !activityImported || kanjiRollupStale;

        var (sentencesImported, sentencesSkipped) = await ImportCustomSentencesSection(userId, exportDto.CustomSentences);
        result.CustomSentencesImported = sentencesImported;
        result.CustomSentencesSkipped = sentencesSkipped;

        var (meaningsImported, meaningsSkipped) = await ImportCustomMeaningsSection(userId, exportDto.CustomMeanings, overwrite);
        result.CustomMeaningsImported = meaningsImported;
        result.CustomMeaningsSkipped = meaningsSkipped;

        (result.KanjiNotesImported, result.KanjiNotesSkipped) = await ImportKanjiNotesSection(userId, exportDto.KanjiNotes, overwrite);

        if (validCards.Count == 0)
        {
            var mergedHistory = archiveImported > 0 || archivedRedundant > 0 || kanjiLogsImported > 0;
            if ((mergedHistory && (rollupNeedsRebuild || activitySkippedExisting)) || kanjiRollupStale)
                await MarkReviewRollupDirty(userId);
            return Results.Ok(result);
        }

        await using var transaction = await userContext.Database.BeginTransactionAsync();
        try
        {
            IQueryable<FsrsCard> existingQuery = userContext.WordCards
                                                            .Where(c => c.UserId == userId && importWordIds.Contains(c.WordId!.Value));
            if (overwrite)
                existingQuery = existingQuery.Include(c => c.ReviewLogs);
            var existingCardsMap = (await existingQuery.ToListAsync()).ToDictionary(CardKey.Of);

            var batchIds = await ImportBatchesSection(userId, exportDto.Batches);
            var tally = new CardImportTally();
            var writes = await UpsertImportedCards(userId,
                                                   validCards.Select(c => (CardKey.ForWord(c.WordId, c.ReadingIndex), (FsrsCardScheduleExportDto)c)),
                                                   existingCardsMap, overwrite, lapseScheduler, batchIds, tally);
            result.CardsImported += tally.Imported;
            result.CardsUpdated += tally.Updated;
            result.CardsSkipped += tally.Skipped;
            result.ReviewLogsImported += tally.ReviewLogs;
            var cardsToAdd = writes.Added;

            // The file's own logs are already on the card, so the archive only fills whatever gaps they leave.
            var restoredCards = await CardRestoreService.AutoRestoreAsync(userContext, userId, cardsToAdd,
                                                                         restoreSchedule: false);

            if (cardsToAdd.Count > 0)
            {
                await userContext.FsrsCards.AddRangeAsync(cardsToAdd);
            }

            await userContext.SaveChangesAsync();

            var droppedFromArchive = await CardArchiveService.DropReviewsHeldLiveAsync(
                userContext, userId, writes.LiveTimes.Keys.ToList(), card => writes.LiveTimes[card]);
            if (droppedFromArchive > 0)
                await userContext.SaveChangesAsync();

            var pruned = await WordFormHelper.PruneRedundantForms(userContext, wordFormCache, userId, importWordIds);
            if (pruned > 0)
                await userContext.SaveChangesAsync();
            if (writes.RestoreBatch != null)
                await cardBatches.CompleteAsync(writes.RestoreBatch);

            await transaction.CommitAsync();

            await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
            await userContext.SaveChangesAsync();
            backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserCoverage(userId));

            var mergedHistory = result.CardsImported > 0 || result.ReviewLogsImported > 0
                                || archiveImported > 0 || archivedRedundant > 0 || kanjiLogsImported > 0;
            if (rollupNeedsRebuild || (activitySkippedExisting && mergedHistory))
                await MarkReviewRollupDirty(userId);

            logger.LogInformation(
                                  "Import stats: Imported={Imported}, Updated={Updated}, Skipped={Skipped}, SkippedNew={SkippedNew}, SkippedRedundant={SkippedRedundant}, Archived={Archived}, Restored={Restored}, Pruned={Pruned}, Sentences={Sentences}, Meanings={Meanings}",
                                  result.CardsImported, result.CardsUpdated, result.CardsSkipped, skippedNew, skippedRedundant,
                                  archivedRedundant, restoredCards, pruned, result.CustomSentencesImported, result.CustomMeaningsImported);

            return Results.Ok(result);
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync();
            logger.LogError(ex, "Import failed");
            return Results.Problem("Import failed: " + ex.Message);
        }
    }

    #region Accomplishments

    /// <summary>
    /// Manually trigger accomplishment recomputation.
    /// </summary>
    [HttpPost("accomplishments/refresh")]
    public IResult RefreshAccomplishments()
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        backgroundJobs.Enqueue<ComputationJob>(job => job.ComputeUserAccomplishments(userId));

        return Results.Accepted();
    }

    /// <summary>Completed parents, plus completed children of unfinished parents, without the titles hidden from this viewer.</summary>
    private async Task<List<int>> LoadVisibleCompletedDeckIdsAsync(ProfileContext access, MediaType? mediaType)
    {
        var userCompletedDeckIds = await MediaListEntryHelper.CompletedDeckIds(userContext, access.UserId).ToListAsync();
        var allCompletedDecks = await jitenContext.Decks
                                                  .AsNoTracking()
                                                  .Where(d => userCompletedDeckIds.Contains(d.DeckId))
                                                  .Select(d => new { d.DeckId, d.ParentDeckId, d.MediaType })
                                                  .ToListAsync();

        var completedParentIds = allCompletedDecks.Where(d => d.ParentDeckId == null).Select(d => d.DeckId).ToHashSet();
        var effectiveDecks = allCompletedDecks
                             .Where(d => d.ParentDeckId == null || !completedParentIds.Contains(d.ParentDeckId.Value))
                             .Where(d => mediaType == null || d.MediaType == mediaType)
                             .ToList();

        var hidden = await profileAccess.GetHiddenDeckIdsAsync(access, effectiveDecks.Select(d => d.ParentDeckId ?? d.DeckId).Distinct().ToList());
        return effectiveDecks.Where(d => !hidden.Contains(d.ParentDeckId ?? d.DeckId)).Select(d => d.DeckId).ToList();
    }

    #endregion

    #region Profile

    /// <summary>
    /// Get a user's tracked media list (decks with a status) by username, as DeckDtos so the frontend
    /// can render them with the same card/compact/table views as the catalogue. Child decks are collapsed
    /// to their parent (series) for display. Visible to non-owners only when both the profile and the
    /// media list are public. Returns 404 otherwise.
    /// </summary>
    [HttpGet("profile/{username}/media-list")]
    [AllowAnonymous]
    [ProfileAccess(ProfileSection.Library)]
    public async Task<IResult> GetUserMediaListByUsername(string username, [FromServices] SeriesService seriesService)
    {
        var access = RequestedProfile;
        var entries = await BuildMediaListAsync(access);

        var displayIds = entries.Select(e => e.Display.DeckId).ToList();
        var listEntries = access.IsOwner
            ? await MediaListEntryHelper.BuildSummariesAsync(userContext, jitenContext, access.UserId, displayIds,
                                                             entries.Where(e => e.Display.Children.Count > 0).Select(e => e.Display.DeckId).ToList())
            : new Dictionary<int, MediaListEntrySummary>();
        var preferences = await profileAccess.GetPreferencesAsync(access);
        var scores = await profileAccess.GetVisibleScoresAsync(access, displayIds);
        var pinned = access.IsOwner
            ? await userContext.UserPinnedDecks.AsNoTracking().Where(p => p.UserId == access.UserId).Select(p => p.DeckId).ToHashSetAsync()
            : [];
        var viewerId = userService.UserId;
        var viewerStatuses = !access.IsOwner && !string.IsNullOrEmpty(viewerId)
            ? await MediaListStatusHelper.GetDisplayStatusesAsync(userContext, jitenContext, viewerId)
            : null;

        var dtos = entries
                   .Select(e =>
                   {
                       var deckId = e.Display.DeckId;
                       var preference = preferences.GetValueOrDefault(deckId);
                       return new MediaListDeckDto(e.Display)
                              {
                                  Status = e.Status, IsFavourite = access.IsOwner && e.IsFavourite, ListEntry = listEntries.GetValueOrDefault(deckId),
                                  Score = scores.TryGetValue(deckId, out var score) ? UserDeckPreference.ToDisplayScore(score) : null,
                                  Note = access.IsOwner ? preference.Note : null,
                                  IsPrivate = access.IsOwner ? preference.IsPrivate : null,
                                  IsPinned = access.IsOwner ? pinned.Contains(deckId) : null,
                                  ViewerStatus = viewerStatuses?.GetValueOrDefault(deckId).Status
                              };
                   })
                   .OrderBy(d => d.OriginalTitle)
                   .ToList();
        await seriesService.ApplyRefsAsync(dtos);

        // Populate the viewer's coverage so cards render the coverage border, exactly like the catalogue.
        if (!string.IsNullOrEmpty(viewerId) && dtos.Count > 0)
        {
            var coverage = await UserCoverageChunkHelper.GetCoverage(userContext, viewerId, dtos.Select(d => d.DeckId).ToList());
            coverage.ApplyTo(dtos);
        }

        return Results.Ok(dtos);
    }

    /// <summary>
    /// Resolves and merges the vocabulary of every tracked deck in a status category into a single
    /// deduplicated list (occurrences summed), honouring the full set of download filters per deck.
    /// Shared by the download, count and learn endpoints so previews always match the result.
    /// </summary>
    private async Task<(List<(int WordId, byte ReadingIndex, int Occurrences)> Words, List<int> SentenceDeckIds, IResult? Error)>
        ResolveMergedCategoryAsync(ProfileContext access, DeckStatus status, DeckDownloadRequest request)
    {
        var ids = await GetCategoryDisplayDeckIdsAsync(access, status);
        var displays = await jitenContext.Decks.AsNoTracking()
                                         .Where(d => ids.Contains(d.DeckId))
                                         .Select(d => new { d.DeckId, d.WordCount, ChildIds = d.Children.Select(c => c.DeckId).ToList() })
                                         .ToListAsync();

        var merged = new Dictionary<(int WordId, byte ReadingIndex), int>();
        var sentenceDeckIds = new List<int>();
        foreach (var display in displays)
        {
            var (words, error) = await deckWordResolver.ResolveDeckWords(new DeckWordResolveRequest(
                DeckWordSource.ForDeck(display.DeckId, display.WordCount), request.DownloadType, request.Order,
                request.MinFrequency, request.MaxFrequency,
                request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                request.TargetPercentage, request.MinOccurrences, request.MaxOccurrences,
                StartFromKnown: request.StartFromKnown, BandSource: request.FrequencySource,
                OrderSource: DeckWordResolveRequest.OrderFor(request.FrequencySource)));

            if (error != null)
                return (new(), new(), error);
            if (words == null)
                continue;

            foreach (var w in words)
            {
                var key = (w.WordId, w.ReadingIndex);
                merged[key] = merged.GetValueOrDefault(key) + w.Occurrences;
            }

            sentenceDeckIds.AddRange(display.ChildIds.Count != 0 ? display.ChildIds : [display.DeckId]);
        }

        var list = merged
                   .Select(kv => (WordId: kv.Key.WordId, ReadingIndex: kv.Key.ReadingIndex, Occurrences: kv.Value))
                   .ToList();

        if (request.ExcludeKana && list.Count > 0)
        {
            var forms = await WordFormHelper.LoadWordForms(jitenContext, list.Select(x => x.WordId).Distinct().ToList());
            list = list.Where(x =>
            {
                var form = forms.GetValueOrDefault((x.WordId, (short)x.ReadingIndex));
                return form == null || !WanaKana.IsKana(form.Text);
            }).ToList();
        }

        return (list, sentenceDeckIds.Distinct().ToList(), null);
    }

    /// <summary>
    /// Download the combined vocabulary of every tracked deck in a single status category as one merged file.
    /// </summary>
    [HttpPost("profile/{username}/media-list/{status:int}/download")]
    [AllowAnonymous]
    [EnableRateLimiting("download")]
    [ProfileAccess(ProfileSection.Library)]
    [RejectInvalidCredentials]
    public async Task<IResult> DownloadMediaList(string username, int status, [FromBody] DeckDownloadRequest request,
                                                 [FromServices] IDeckAccessBudget deckAccess)
    {
        var access = RequestedProfile;
        var deckStatus = (DeckStatus)status;
        var sourceIds = await GetCategoryDisplayDeckIdsAsync(access, deckStatus);
        if (await deckAccess.ChargeDeckAsync(DeckAccessBudget.EntryFor(sourceIds, $"list:{access.UserId}:{status}"), download: true) is { } refusal)
            return refusal.ToResult(HttpContext);

        var (deckWords, sentenceDeckIds, error) = await ResolveMergedCategoryAsync(access, deckStatus, request);
        if (error != null)
            return error;
        if (deckWords.Count == 0)
            return Results.NotFound(new { message = "No vocabulary to download." });

        var title = $"{access.DisplayName ?? "Jiten"} - {deckStatus}";

        if (request.Format == DeckFormat.Yomitan)
        {
            var yomitanBytes = await YomitanHelper.GenerateYomitanFrequencyDeckFromWords(contextFactory, deckWords, title);
            return Results.File(yomitanBytes, "application/zip", $"freq_{title}.zip");
        }

        var wordIds = deckWords.Select(dw => (long)dw.WordId).Distinct().ToList();
        var bytes = await downloadService.GenerateDownload(request, wordIds, title, deckWords, sentenceDeckIds);
        if (bytes == null)
            return Results.BadRequest();

        logger.LogInformation("User downloaded combined media list: Owner={Owner}, Status={Status}, Words={Words}, Format={Format}",
                              access.UserId, deckStatus, deckWords.Count, request.Format);

        return request.Format switch
        {
            DeckFormat.Anki => Results.File(bytes, "application/x-binary", $"{title}.apkg"),
            DeckFormat.Csv => Results.File(bytes, "text/csv", $"{title}.csv"),
            DeckFormat.Txt or DeckFormat.TxtRepeated => Results.File(bytes, "text/plain", $"{title}.txt"),
            _ => Results.BadRequest()
        };
    }

    /// <summary>
    /// Counts the merged vocabulary of a status category after applying the given download filters.
    /// </summary>
    [HttpPost("profile/{username}/media-list/{status:int}/vocabulary-count")]
    [AllowAnonymous]
    [ProfileAccess(ProfileSection.Library)]
    public async Task<IResult> CountMediaListVocabulary(string username, int status, [FromBody] DeckDownloadRequest request)
    {
        var (deckWords, _, error) = await ResolveMergedCategoryAsync(RequestedProfile, (DeckStatus)status, request);
        if (error != null)
            return error;

        return Results.Ok(deckWords.Count);
    }

    /// <summary>
    /// Counts distinct vocabulary across a status category within a global frequency-rank range.
    /// </summary>
    [HttpGet("profile/{username}/media-list/{status:int}/vocabulary-count-frequency")]
    [AllowAnonymous]
    [ProfileAccess(ProfileSection.Library)]
    public async Task<IResult> CountMediaListFrequency(string username, int status, int minFrequency, int maxFrequency)
    {
        var deckIds = await GetCategoryDisplayDeckIdsAsync(RequestedProfile, (DeckStatus)status);
        if (deckIds.Count == 0)
            return Results.Ok(0);

        var count = await jitenContext.DeckWords.AsNoTracking()
                                      .Where(dw => deckIds.Contains(dw.DeckId) &&
                                                   jitenContext.WordFormFrequencies.Any(wff => wff.WordId == dw.WordId &&
                                                       wff.ReadingIndex == (short)dw.ReadingIndex &&
                                                       wff.FrequencyRank >= minFrequency && wff.FrequencyRank <= maxFrequency))
                                      .Select(dw => new { dw.WordId, dw.ReadingIndex })
                                      .Distinct()
                                      .CountAsync();

        return Results.Ok(count);
    }

    /// <summary>
    /// Counts distinct vocabulary across a status category filtered by per-deck occurrence thresholds.
    /// </summary>
    [HttpGet("profile/{username}/media-list/{status:int}/vocabulary-count-occurrences")]
    [AllowAnonymous]
    [ProfileAccess(ProfileSection.Library)]
    public async Task<IResult> CountMediaListOccurrences(string username, int status, int? minOccurrences = null, int? maxOccurrences = null)
    {
        var deckIds = await GetCategoryDisplayDeckIdsAsync(RequestedProfile, (DeckStatus)status);
        if (deckIds.Count == 0)
            return Results.Ok(0);

        var query = jitenContext.DeckWords.AsNoTracking().Where(dw => deckIds.Contains(dw.DeckId));
        if (minOccurrences.HasValue)
            query = query.Where(dw => dw.Occurrences >= minOccurrences.Value);
        if (maxOccurrences.HasValue)
            query = query.Where(dw => dw.Occurrences <= maxOccurrences.Value);

        var count = await query.Select(dw => new { dw.WordId, dw.ReadingIndex }).Distinct().CountAsync();
        return Results.Ok(count);
    }

    /// <summary>
    /// Marks the combined vocabulary of a status category as mastered or blacklisted in the caller's tracker.
    /// </summary>
    [HttpPost("profile/{username}/media-list/{status:int}/learn")]
    [Authorize]
    [EnableRateLimiting("download")]
    [ProfileAccess(ProfileSection.Library)]
    public async Task<IResult> LearnMediaList(string username, int status, [FromBody] DeckLearnRequest request)
    {
        var state = request.VocabularyState?.ToLowerInvariant();
        if (state is not ("mastered" or "blacklisted"))
            return Results.BadRequest("VocabularyState must be 'mastered' or 'blacklisted'.");

        var (deckWords, _, error) = await ResolveMergedCategoryAsync(RequestedProfile, (DeckStatus)status, request.ToDownloadRequest());
        if (error != null)
            return error;

        var entities = deckWords
                       .Select(x => new DeckWord { WordId = x.WordId, ReadingIndex = x.ReadingIndex, Occurrences = x.Occurrences })
                       .ToList();

        var applied = await cardBatches.LearnDeckWordsAsync(entities, state == "mastered",
                                                            CardBatchDetails.Of(CardBatchKind.MediaList, username) with { ListStatus = (DeckStatus)status },
                                                            request.CountAsNewlyLearned);

        return Results.Ok(new { applied, state });
    }

    /// <summary>
    /// Returns the display deck ids of a user's tracked decks in a single status category.
    /// </summary>
    private async Task<List<int>> GetCategoryDisplayDeckIdsAsync(ProfileContext access, DeckStatus status) =>
        (await profileAccess.GetVisibleDisplayStatusesAsync(access)).Where(kv => kv.Value.Status == status).Select(kv => kv.Key).ToList();

    /// <summary>
    /// Builds a user's media list: one entry per display deck (child decks collapsed to their parent series),
    /// with the most representative status and a favourite flag. Used by both the list and download endpoints.
    /// </summary>
    private async Task<List<(Deck Display, DeckStatus Status, bool IsFavourite)>> BuildMediaListAsync(string userId) =>
        await LoadMediaListDecksAsync(await MediaListStatusHelper.GetDisplayStatusesAsync(userContext, jitenContext, userId));

    /// <summary>Leaves out the titles hidden from this viewer.</summary>
    private async Task<List<(Deck Display, DeckStatus Status, bool IsFavourite)>> BuildMediaListAsync(ProfileContext access) =>
        await LoadMediaListDecksAsync(await profileAccess.GetVisibleDisplayStatusesAsync(access));

    private async Task<List<(Deck Display, DeckStatus Status, bool IsFavourite)>> LoadMediaListDecksAsync(Dictionary<int, DisplayStatus> agg)
    {
        if (agg.Count == 0)
            return new List<(Deck, DeckStatus, bool)>();

        var displayIds = agg.Keys.ToList();
        var displayDecks = await jitenContext.Decks
                                             .AsNoTracking()
                                             .Include(d => d.Children)
                                             .Include(d => d.Links)
                                             .Include(d => d.Titles)
                                             .Include(d => d.DeckGenres)
                                             .Include(d => d.DeckTags)
                                             .ThenInclude(dt => dt.Tag)
                                             .Include(d => d.DeckDifficulty)
                                             .Where(d => displayIds.Contains(d.DeckId))
                                             .ToListAsync();

        return displayDecks
               .Select(d => (Display: d, agg[d.DeckId].Status, agg[d.DeckId].IsFavourite))
               .ToList();
    }

    /// <summary>
    /// Get accomplishments for a user by username. Requires own profile or public profile.
    /// Returns 404 if user doesn't exist or profile is private.
    /// </summary>
    [HttpGet("profile/{username}/accomplishments")]
    [AllowAnonymous]
    [ProfileAccess(ProfileSection.Stats)]
    public async Task<IResult> GetUserAccomplishmentsByUsername(string username)
    {
        var access = RequestedProfile;
        var showCharacters = access.Shows(ProfileField.Characters);
        var accomplishments = await userContext.UserAccomplishments
                                               .AsNoTracking()
                                               .Where(ua => ua.UserId == access.UserId)
                                               .OrderBy(ua => ua.MediaType)
                                               .Select(ua => new UserAccomplishmentDto
                                                             {
                                                                 MediaType = ua.MediaType,
                                                                 CompletedDeckCount = ua.CompletedDeckCount,
                                                                 CompletedUnitCount = ua.CompletedUnitCount,
                                                                 TotalCharacterCount = showCharacters ? ua.TotalCharacterCount : 0,
                                                                 UnfinishedCharacterCount = showCharacters ? ua.UnfinishedCharacterCount : 0,
                                                                 TotalWordCount = ua.TotalWordCount,
                                                                 UniqueWordCount = ua.UniqueWordCount,
                                                                 UniqueWordUsedOnceCount = ua.UniqueWordUsedOnceCount,
                                                                 UniqueKanjiCount = ua.UniqueKanjiCount,
                                                                 LastComputedAt = ua.LastComputedAt
                                                             })
                                               .ToListAsync();

        return Results.Ok(accomplishments);
    }

    /// <summary>
    /// Get aggregated vocabulary across all completed decks by username.
    /// Requires own profile or public profile.
    /// Returns 404 if user doesn't exist or profile is private.
    /// </summary>
    [HttpGet("profile/{username}/accomplishments/vocabulary")]
    [AllowAnonymous]
    [ProfileAccess(ProfileSection.Vocabulary)]
    public async Task<ActionResult<PaginatedResponse<AccomplishmentVocabularyDto>>> GetAccomplishmentVocabularyByUsername(
        string username,
        [FromQuery] Jiten.Core.Data.MediaType? mediaType = null,
        [FromQuery] int offset = 0,
        [FromQuery] int pageSize = 100,
        [FromQuery] string sortBy = "occurrences",
        [FromQuery] bool descending = true,
        [FromQuery] string displayFilter = "all",
        [FromQuery] string? suspended = null,
        [FromQuery] string? redundant = null,
        [FromQuery] string? search = null,
        [FromQuery] string? pos = null,
        [FromQuery] string? excludePos = null,
        [FromQuery] bool hideKanaOnly = false)
    {
        pageSize = Math.Clamp(pageSize, 1, 100);

        var completedDeckIds = await LoadVisibleCompletedDeckIdsAsync(RequestedProfile, mediaType);

        if (completedDeckIds.Count == 0)
        {
            return Ok(new PaginatedResponse<AccomplishmentVocabularyDto>(
                                                                         new AccomplishmentVocabularyDto { Words = [] }, 0, pageSize,
                                                                         offset));
        }

        // Aggregate vocabulary across completed decks
        var aggregatedWordsQuery = jitenContext.DeckWords
                                               .AsNoTracking()
                                               .Where(dw => completedDeckIds.Contains(dw.DeckId))
                                               .GroupBy(dw => new { dw.WordId, dw.ReadingIndex })
                                               .Select(g => new AggregatedWord
                                                            {
                                                                WordId = g.Key.WordId, ReadingIndex = g.Key.ReadingIndex,
                                                                TotalOccurrences = g.Sum(dw => dw.Occurrences)
                                                            });

        // Materialise the aggregated words for filtering and sorting
        var allAggregatedWords = await aggregatedWordsQuery.ToListAsync();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var matchingWordIds = await SearchHelper.ResolveSearchWordIds(jitenContext, search);
            allAggregatedWords = allAggregatedWords.Where(aw => matchingWordIds.Contains(aw.WordId)).ToList();
        }

        var posMatchIds = await VocabularyFilterHelper.GetPosFilteredWordIds(
            jitenContext, pos, allAggregatedWords.Select(aw => aw.WordId));
        if (posMatchIds != null)
            allAggregatedWords = allAggregatedWords.Where(aw => posMatchIds.Contains(aw.WordId)).ToList();

        var posExcludeIds = await VocabularyFilterHelper.GetPosFilteredWordIds(
            jitenContext, excludePos, allAggregatedWords.Select(aw => aw.WordId));
        if (posExcludeIds != null)
            allAggregatedWords = allAggregatedWords.Where(aw => !posExcludeIds.Contains(aw.WordId)).ToList();

        if (hideKanaOnly)
        {
            var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(
                jitenContext, allAggregatedWords.Select(aw => aw.WordId).Distinct());
            if (kanaFormKeys.Count > 0)
                allAggregatedWords = allAggregatedWords
                    .Where(aw => !kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(aw.WordId, aw.ReadingIndex)))
                    .ToList();
        }

        var displayFilterSpec = VocabularyDisplayFilter.Parse(displayFilter, suspended, redundant);

        if (userService.IsAuthenticated && displayFilterSpec.IsActive)
        {
            var wordKeys = allAggregatedWords.Select(aw => (aw.WordId, aw.ReadingIndex)).ToList();
            var filterKnownStates = await userService.GetKnownWordsState(wordKeys);

            allAggregatedWords = allAggregatedWords.Where(aw =>
                displayFilterSpec.Matches(filterKnownStates.GetValueOrDefault((aw.WordId, aw.ReadingIndex), [KnownState.New])))
                                                   .ToList();
        }

        int totalCount = allAggregatedWords.Count;

        // Apply sorting
        IEnumerable<AggregatedWord> sortedWords;
        if (sortBy.Equals("globalFreq", StringComparison.OrdinalIgnoreCase))
        {
            var freqWordIds = allAggregatedWords.Select(aw => aw.WordId).Distinct().ToList();
            var sortFormFreqs = await WordFormHelper.LoadWordFormFrequencies(jitenContext, freqWordIds);

            sortedWords = descending
                ? allAggregatedWords.OrderByDescending(aw =>
                                                           sortFormFreqs.TryGetValue((aw.WordId, (short)aw.ReadingIndex), out var wff)
                                                               ? wff.FrequencyRank
                                                               : 0)
                : allAggregatedWords.OrderBy(aw =>
                                                 sortFormFreqs.TryGetValue((aw.WordId, (short)aw.ReadingIndex), out var wff)
                                                     ? wff.FrequencyRank
                                                     : int.MaxValue);
        }
        else
        {
            // Default to occurrences
            sortedWords = descending
                ? allAggregatedWords.OrderByDescending(w => w.TotalOccurrences)
                : allAggregatedWords.OrderBy(w => w.TotalOccurrences);
        }

        // Apply pagination
        var pagedWords = sortedWords.Skip(offset).Take(pageSize).ToList();

        var wordIds = pagedWords.Select(w => w.WordId).ToList();

        var jmdictWords = await jitenContext.JMDictWords
                                            .AsNoTracking()
                                            .Where(w => wordIds.Contains(w.WordId))
                                            .Include(w => w.Definitions.OrderBy(d => d.SenseIndex))
                                            .ToListAsync();

        var jmdictLookup = jmdictWords.ToDictionary(w => w.WordId);

        var accForms2 = await WordFormHelper.LoadWordForms(jitenContext, wordIds);
        var accFormFreqs2 = await WordFormHelper.LoadWordFormFrequencies(jitenContext, wordIds);

        var wordDtos = new List<WordDto>();
        foreach (var pw in pagedWords)
        {
            if (!jmdictLookup.TryGetValue(pw.WordId, out var jmWord))
                continue;

            var mainForm = accForms2.GetValueOrDefault((pw.WordId, (short)pw.ReadingIndex));
            if (mainForm == null)
                continue;

            var allFormsForWord = accForms2.Where(f => f.Key.Item1 == pw.WordId)
                                           .OrderBy(f => f.Key.Item2)
                                           .Select(f => f.Value)
                                           .ToList();

            var alternativeReadings = allFormsForWord
                                            .Where(f => f.ReadingIndex != pw.ReadingIndex)
                                            .Select(f => WordFormHelper.ToPlainFormDto(f, accFormFreqs2.GetValueOrDefault((f.WordId, f.ReadingIndex))))
                                            .ToList();

            var mainReading = WordFormHelper.ToPlainFormDto(mainForm, accFormFreqs2.GetValueOrDefault((pw.WordId, (short)pw.ReadingIndex)));

            wordDtos.Add(new WordDto
                         {
                             WordId = jmWord.WordId, MainReading = mainReading, AlternativeReadings = alternativeReadings,
                             PartsOfSpeech = jmWord.PartsOfSpeech.ToHumanReadablePartsOfSpeech(),
                             Definitions = jmWord.Definitions.ToDefinitionDtos(), Occurrences = pw.TotalOccurrences,
                             PitchAccents = PitchAccentResolver.For(jmWord, mainForm)
                         });
        }

        var knownStates = await userService.GetKnownWordsState(
                                                               wordDtos.Select(w => (w.WordId, w.MainReading.ReadingIndex)).ToList());
        wordDtos.ApplyKnownWordsState(knownStates);

        var dto = new AccomplishmentVocabularyDto { Words = wordDtos };

        return Ok(new PaginatedResponse<AccomplishmentVocabularyDto>(dto, totalCount, pageSize, offset));
    }

    #endregion

    #region Study Heatmap

    [HttpGet("profile/{username}/study-heatmap")]
    [AllowAnonymous]
    [ProfileAccess(ProfileSection.StudyActivity)]
    [SwaggerOperation(Summary = "Get study activity heatmap and streak for a user profile")]
    public async Task<IResult> GetStudyHeatmapByUsername(string username, [FromQuery] int? year = null, [FromQuery] bool rolling = false) =>
        Results.Ok((await BuildStudyActivityAsync(RequestedProfile.UserId, year, rolling)).Heatmap);

    /// <summary><c>AllReviews</c> counts every day, not only the heatmap's range.</summary>
    private sealed record StudyActivity(StudyHeatmapResponse Heatmap, long AllReviews);

    private async Task<StudyActivity> BuildStudyActivityAsync(string userId, int? year, bool rolling)
    {
        var fsrsSettingsJson = await userContext.UserFsrsSettings.AsNoTracking()
                                               .Where(s => s.UserId == userId)
                                               .Select(s => s.SettingsJson)
                                               .FirstOrDefaultAsync();

        string? timezone = null;
        if (!string.IsNullOrEmpty(fsrsSettingsJson) && fsrsSettingsJson != "{}")
        {
            try { timezone = JsonSerializer.Deserialize<StudySettingsDto>(fsrsSettingsJson)?.Timezone; }
            catch (JsonException) { }
        }

        double offsetHours = 0;
        if (!string.IsNullOrEmpty(timezone))
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(timezone);
                offsetHours = tz.GetUtcOffset(DateTime.UtcNow).TotalHours;
            }
            catch (TimeZoneNotFoundException) { }
        }

        var targetYear = year ?? DateTime.UtcNow.AddHours(offsetHours).Year;
        var rollingStart = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(offsetHours)).AddDays(-370);
        bool InRange(DateOnly date) => rolling ? date >= rollingStart : date.Year == targetYear;

        var allDays = await LoadStudyDaysAsync(userId, timezone);
        var days = allDays.Where(d => InRange(d.Date)).ToList();
        var allReviewDates = allDays.Where(d => d.ReviewCount > 0).Select(d => d.Date.ToDateTime(TimeOnly.MinValue)).OrderByDescending(d => d).ToList();

        var today = DateTime.UtcNow.AddHours(offsetHours).Date;
        var (currentStreak, longestStreak) = ReviewRollupHelper.ComputeStreaks(allReviewDates, today);

        return new StudyActivity(new StudyHeatmapResponse
                                 {
                                     Year = targetYear,
                                     Days = days,
                                     CurrentStreak = currentStreak,
                                     LongestStreak = longestStreak,
                                     TotalReviewDays = allReviewDates.Count,
                                     TotalReviews = days.Sum(d => d.ReviewCount)
                                 },
                                 allDays.Sum(d => (long)d.ReviewCount));
    }

    /// <summary>Every day with reviews, from the review rollup or raw reviews when it has not been built.</summary>
    private async Task<List<HeatmapDayDto>> LoadStudyDaysAsync(string userId, string? timezone)
    {
        var rollup = await ReviewRollupHelper.TryLoadAsync(userContext, userId);
        if (rollup != null)
            return rollup.Select(d => new HeatmapDayDto { Date = d.LocalDate, ReviewCount = d.ReviewCount, CorrectCount = d.CorrectCount }).ToList();

        var tz = FsrsSettingsHelper.ResolveTimeZone(timezone);
        return (await CardArchiveService.LoadAllReviewsAsync(userContext, userId, null))
               .GroupBy(r => ReviewRollupHelper.LocalDateOf(r.ReviewUtc, tz))
               .OrderBy(g => g.Key)
               .Select(g => new HeatmapDayDto
                            {
                                Date = g.Key, ReviewCount = g.Count(), CorrectCount = g.Count(r => r.Rating != FsrsRating.Again)
                            })
               .ToList();
    }

    #endregion

    #region Profile Vocabulary Stats

    /// <summary>
    /// Get aggregate known-word counts for a user profile.
    /// </summary>
    [HttpGet("profile/{username}/vocabulary-stats")]
    [AllowAnonymous]
    [ProfileAccess(ProfileField.WordsKnown)]
    [SwaggerOperation(Summary = "Get aggregate vocabulary knowledge counts for a user profile")]
    public async Task<IResult> GetProfileVocabularyStats(string username)
    {
        var access = RequestedProfile;
        var cache = await profileCache.ReadAsync(access, ProfileCacheKind.Vocabulary);
        return Results.Ok(await GetVocabularyStatsAsync(cache, access.UserId));
    }

    #endregion

    #region Kanji Grid

    /// <summary>
    /// Get kanji grid data for a user profile.
    /// Returns all kanji ordered by frequency with user's scores.
    /// </summary>
    [HttpGet("profile/{username}/kanji-grid")]
    [AllowAnonymous]
    [ProfileAccess(ProfileField.KanjiKnown)]
    public async Task<IResult> GetKanjiGridByUsername(
        string username,
        [FromQuery] bool onlySeen = false)
    {
        var access = RequestedProfile;

        var allKanji = await memoryCache.GetOrCreateAsync(AllKanjiCacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            return await jitenContext.Kanjis
                                     .AsNoTracking()
                                     .OrderBy(k => k.FrequencyRank ?? int.MaxValue)
                                     .Select(k => new CachedKanjiInfo(k.Character, k.FrequencyRank, k.JlptLevel, k.Grade, k.StrokeCount))
                                     .ToListAsync();
        });

        var userGrid = await userContext.UserKanjiGrids
                                        .AsNoTracking()
                                        .FirstOrDefaultAsync(ukg => ukg.UserId == access.UserId);

        var userScores = userGrid?.GetKanjiScoresOnce() ?? new Dictionary<string, KanjiScoreEntry>();

        var kanjiData = allKanji!
                        .Where(k => !onlySeen || userScores.ContainsKey(k.Character))
                        .Select(k =>
                        {
                            userScores.TryGetValue(k.Character, out var entry);
                            var dto = new KanjiGridItemDto
                            {
                                Character = k.Character,
                                FrequencyRank = k.FrequencyRank,
                                JlptLevel = k.JlptLevel,
                                Grade = k.Grade,
                                StrokeCount = k.StrokeCount,
                                Score = entry?.Score ?? 0,
                                WordCount = entry?.WordCount ?? 0
                            };
                            if (entry?.Readings != null)
                            {
                                dto.Readings = entry.Readings
                                    .Select(r => new KanjiGridReadingDto
                                    {
                                        Reading = r.Reading, Known = r.Known,
                                        Required = r.Required, Weight = r.Weight
                                    })
                                    .ToList();
                            }
                            return dto;
                        })
                        .ToList();

        return Results.Ok(new KanjiGridResponseDto
                          {
                              Kanji = kanjiData, TotalKanjiCount = allKanji!.Count,
                              SeenKanjiCount = userScores.Count, LastComputedAt = userGrid?.LastComputedAt
                          });
    }

    /// <summary>In-process rather than Redis: the list is ~1.1 MB of JSON, which every request would otherwise pull and deserialise.</summary>
    private const string AllKanjiCacheKey = "kanji-grid:all-kanji";

    private record CachedKanjiInfo(string Character, int? FrequencyRank, short? JlptLevel, short? Grade, short StrokeCount);

    #endregion

    #region Custom Example Sentences

    private static readonly System.Text.RegularExpressions.Regex MarkerRegex = SentenceMarkers.Marked();

    [HttpGet("example-sentences/{wordId}/{readingIndex}")]
    [EnableRateLimiting("srs")]
    public async Task<IResult> GetCustomExampleSentences(int wordId, byte readingIndex)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        var sentences = await userContext.UserExampleSentences
            .AsNoTracking()
            .Where(e => e.UserId == userId && e.WordId == wordId && e.ReadingIndex == readingIndex)
            .OrderBy(e => e.SortOrder)
            .Select(e => new UserExampleSentenceDto
            {
                UserExampleSentenceId = e.UserExampleSentenceId,
                Text = e.Text,
                Source = e.Source,
                SortOrder = e.SortOrder
            })
            .ToListAsync();

        return Results.Ok(sentences);
    }

    [HttpPost("example-sentences/{wordId}/{readingIndex}")]
    public Task<IResult> AddCustomExampleSentence(int wordId, byte readingIndex, [FromBody] UpsertUserExampleSentenceRequest request)
        => CreateUserExampleSentence(wordId, readingIndex, request.Text, request.Source);

    [HttpPost("example-sentences/{wordId}/{readingIndex}/favourite")]
    public Task<IResult> FavouriteExampleSentence(int wordId, byte readingIndex, [FromBody] FavouriteExampleSentenceRequest request)
        => CreateUserExampleSentence(wordId, readingIndex, request.Text, request.Source);

    private async Task<IResult> CreateUserExampleSentence(int wordId, byte readingIndex, string text, string? source)
    {
        text = text.Trim();
        source = source?.Trim() is { Length: > 0 } trimmedSource ? trimmedSource : null;
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!MarkerRegex.IsMatch(text)) return Results.BadRequest("Text must contain at least one **word** marker.");
        if (text.Length > 150) return Results.BadRequest("Text must be 150 characters or fewer.");
        if (source?.Length > 150) return Results.BadRequest("Source must be 150 characters or fewer.");

        var saved = await userContext.UserExampleSentences
            .Where(e => e.UserId == userId && e.WordId == wordId && e.ReadingIndex == readingIndex)
            .ToListAsync();

        // Clients only track the starred state in memory, so a reload re-offers a sentence that is
        // already saved; saving it again must not spend another slot.
        var sentence = saved.FirstOrDefault(e => e.Text == text);

        if (sentence == null)
        {
            var limits = await userLimits.GetLimitsAsync(userId);
            if (saved.Count >= limits.CustomSentencesPerWord) return Results.BadRequest(LimitMessages.CustomSentencesPerWord(limits));

            sentence = new UserExampleSentence
            {
                UserId = userId,
                WordId = wordId,
                ReadingIndex = readingIndex,
                Text = text,
                Source = source,
                SortOrder = (byte)(saved.Select(e => (int)e.SortOrder).DefaultIfEmpty(-1).Max() + 1)
            };

            userContext.UserExampleSentences.Add(sentence);
            await userContext.SaveChangesAsync();
        }

        return Results.Ok(new UserExampleSentenceDto
        {
            UserExampleSentenceId = sentence.UserExampleSentenceId,
            Text = sentence.Text,
            Source = sentence.Source,
            SortOrder = sentence.SortOrder
        });
    }

    [HttpPut("example-sentences/{id}")]
    public async Task<IResult> UpdateCustomExampleSentence(int id, [FromBody] UpsertUserExampleSentenceRequest request)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();
        var text = request.Text.Trim();
        var source = request.Source?.Trim() is { Length: > 0 } trimmedSource ? trimmedSource : null;
        if (!MarkerRegex.IsMatch(text)) return Results.BadRequest("Text must contain at least one **word** marker.");
        if (text.Length > 150) return Results.BadRequest("Text must be 150 characters or fewer.");
        if (source?.Length > 150) return Results.BadRequest("Source must be 150 characters or fewer.");

        var sentence = await userContext.UserExampleSentences
            .FirstOrDefaultAsync(e => e.UserExampleSentenceId == id && e.UserId == userId);
        if (sentence == null) return Results.NotFound();

        sentence.Text = text;
        sentence.Source = source;
        await userContext.SaveChangesAsync();

        return Results.Ok(new UserExampleSentenceDto
        {
            UserExampleSentenceId = sentence.UserExampleSentenceId,
            Text = sentence.Text,
            Source = sentence.Source,
            SortOrder = sentence.SortOrder
        });
    }

    [HttpDelete("example-sentences/{id}")]
    public async Task<IResult> DeleteCustomExampleSentence(int id)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        var sentence = await userContext.UserExampleSentences
            .FirstOrDefaultAsync(e => e.UserExampleSentenceId == id && e.UserId == userId);
        if (sentence == null) return Results.NotFound();

        var wordId = sentence.WordId;
        var readingIndex = sentence.ReadingIndex;

        userContext.UserExampleSentences.Remove(sentence);
        await userContext.SaveChangesAsync();

        var remaining = await userContext.UserExampleSentences
            .Where(e => e.UserId == userId && e.WordId == wordId && e.ReadingIndex == readingIndex)
            .OrderBy(e => e.SortOrder)
            .ToListAsync();

        for (byte i = 0; i < remaining.Count; i++)
            remaining[i].SortOrder = i;

        await userContext.SaveChangesAsync();

        return Results.Ok(new { deleted = true });
    }

    [HttpPost("example-sentences/batch")]
    [EnableRateLimiting("srs")]
    public async Task<IResult> GetCustomExampleSentencesBatch([FromBody] List<CardExamplesRequest.WordPair> pairs)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (pairs is not { Count: > 0 and <= 20 }) return Results.BadRequest();

        var wordIds = pairs.Select(p => p.WordId).Distinct().ToList();

        var sentences = await userContext.UserExampleSentences
            .AsNoTracking()
            .Where(e => e.UserId == userId && wordIds.Contains(e.WordId))
            .OrderBy(e => e.SortOrder)
            .ToListAsync();

        var result = new Dictionary<string, List<UserExampleSentenceDto>>();
        foreach (var pair in pairs)
        {
            var key = $"{pair.WordId}-{pair.ReadingIndex}";
            var matching = sentences
                .Where(s => s.WordId == pair.WordId && s.ReadingIndex == pair.ReadingIndex)
                .Select(s => new UserExampleSentenceDto
                {
                    UserExampleSentenceId = s.UserExampleSentenceId,
                    Text = s.Text,
                    Source = s.Source,
                    SortOrder = s.SortOrder
                })
                .ToList();
            if (matching.Count > 0)
                result[key] = matching;
        }

        return Results.Ok(result);
    }

    /// <summary>
    /// Bulk-create custom sentences from an external import. Appends into each form's remaining slots;
    /// never replaces, and reports per item rather than failing the request.
    /// </summary>
    [HttpPost("example-sentences/import-batch")]
    [EnableRateLimiting("sentence-import")]
    public async Task<IResult> ImportExampleSentences([FromBody] ImportExampleSentencesRequest? request)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (request?.Items is not { Count: > 0 })
            return Results.BadRequest("No sentences provided.");

        if (request.Items.Count > MaxSentenceImportItems)
            return Results.BadRequest($"Maximum of {MaxSentenceImportItems} sentences per request.");

        // Sentences attach to any resolvable word, not just tracked ones, so nothing else bounds total rows.
        // Skip/Any scans only the caller's own rows, so it costs nothing for a normal account.
        var overCap = await userContext.UserExampleSentences
                                       .Where(e => e.UserId == userId)
                                       .Skip(MaxUserExampleSentences)
                                       .AnyAsync();
        if (overCap) return Results.BadRequest("Custom sentence storage limit reached.");

        var limits = await userLimits.GetLimitsAsync(userId);
        var wordIds = request.Items.Select(i => i.WordId).Distinct().ToList();

        var existing = await userContext.UserExampleSentences
                                        .Where(e => e.UserId == userId && wordIds.Contains(e.WordId))
                                        .ToListAsync();

        var counts = new Dictionary<(int WordId, byte ReadingIndex), int>();
        var nextSortOrders = new Dictionary<(int WordId, byte ReadingIndex), int>();
        var texts = new Dictionary<(int WordId, byte ReadingIndex), HashSet<string>>();

        foreach (var row in existing)
        {
            var key = (row.WordId, row.ReadingIndex);
            counts[key] = counts.GetValueOrDefault(key) + 1;
            nextSortOrders[key] = Math.Max(nextSortOrders.GetValueOrDefault(key, -1), row.SortOrder);
            if (!texts.TryGetValue(key, out var set))
                texts[key] = set = new HashSet<string>();
            set.Add(StripSentenceMarkers(row.Text));
        }

        var results = new List<ImportExampleSentenceResult>(request.Items.Count);
        var pending = new List<(ImportExampleSentenceResult Result, UserExampleSentence Row)>();

        foreach (var item in request.Items)
        {
            var result = new ImportExampleSentenceResult { Index = item.Index, Status = ImportExampleSentenceStatus.Ok };
            results.Add(result);

            var text = item.Text?.Trim() ?? "";
            var source = item.Source?.Trim();

            if (text.Length == 0 || text.Any(char.IsControl) || text.Contains('<') || text.Contains('>')
                || source?.Length > 150)
            {
                result.Status = ImportExampleSentenceStatus.Invalid;
                continue;
            }

            if (text.Length > 150)
            {
                result.Status = ImportExampleSentenceStatus.TooLong;
                continue;
            }

            if (!MarkerRegex.IsMatch(text))
            {
                result.Status = ImportExampleSentenceStatus.NoMarker;
                continue;
            }

            var stripped = StripSentenceMarkers(text);
            if (stripped.Length == 0)
            {
                result.Status = ImportExampleSentenceStatus.Invalid;
                continue;
            }

            var key = (item.WordId, item.ReadingIndex);
            if (!texts.TryGetValue(key, out var seen))
                texts[key] = seen = new HashSet<string>();

            if (!seen.Add(stripped))
            {
                result.Status = ImportExampleSentenceStatus.Duplicate;
                continue;
            }

            var sortOrder = nextSortOrders.GetValueOrDefault(key, -1) + 1;
            if (counts.GetValueOrDefault(key) >= limits.CustomSentencesPerWord || sortOrder > byte.MaxValue)
            {
                seen.Remove(stripped);
                result.Status = ImportExampleSentenceStatus.LimitReached;
                continue;
            }

            var row = new UserExampleSentence
                      {
                          UserId = userId,
                          WordId = item.WordId,
                          ReadingIndex = item.ReadingIndex,
                          Text = text,
                          Source = string.IsNullOrEmpty(source) ? null : source,
                          SortOrder = (byte)sortOrder
                      };

            userContext.UserExampleSentences.Add(row);
            counts[key] = counts.GetValueOrDefault(key) + 1;
            nextSortOrders[key] = sortOrder;
            pending.Add((result, row));
        }

        if (pending.Count > 0)
        {
            await userContext.SaveChangesAsync();
            foreach (var (result, row) in pending)
                result.UserExampleSentenceId = row.UserExampleSentenceId;
        }

        return Results.Ok(new ImportExampleSentencesResponse
                          { Results = results, LimitPerWord = limits.CustomSentencesPerWord });
    }

    private static string StripSentenceMarkers(string text) => SentenceMarkers.Remove(text).Trim();

    #endregion

    #region Custom Meanings

    [HttpGet("custom-meanings/{wordId}")]
    [EnableRateLimiting("srs")]
    public async Task<IResult> GetCustomMeaning(int wordId)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        var meaning = await userContext.UserCustomMeanings
            .AsNoTracking()
            .Where(e => e.UserId == userId && e.WordId == wordId)
            .Select(e => new UserCustomMeaningDto { WordId = e.WordId, Text = e.Text, CardNote = e.CardNote })
            .FirstOrDefaultAsync();

        return Results.Ok(meaning);
    }

    /// <summary>Saves the notes the request carries and leaves the others alone; the row goes away once none is left.</summary>
    [HttpPut("custom-meanings/{wordId}")]
    public async Task<IResult> UpsertCustomMeaning(int wordId, [FromBody] UpsertUserCustomMeaningRequest request)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        var text = request.Text.NullIfBlank();
        var cardNote = request.CardNote.NullIfBlank();
        if (text == null && request.CardNote == null) return Results.BadRequest("Meaning must not be empty.");
        if (text?.Length > UserCustomMeaning.TextMaxLength)
            return Results.BadRequest($"Meaning must be {UserCustomMeaning.TextMaxLength} characters or fewer.");
        if (cardNote?.Length > UserCustomMeaning.CardNoteMaxLength)
            return Results.BadRequest($"Card note must be {UserCustomMeaning.CardNoteMaxLength} characters or fewer.");

        var meaning = await userContext.UserCustomMeanings
            .FirstOrDefaultAsync(e => e.UserId == userId && e.WordId == wordId);

        if (request.Text == null) text = meaning?.Text;
        if (request.CardNote == null) cardNote = meaning?.CardNote;

        if (text == null && cardNote == null)
        {
            if (meaning != null) userContext.UserCustomMeanings.Remove(meaning);
        }
        else if (meaning == null)
        {
            userContext.UserCustomMeanings.Add(new UserCustomMeaning { UserId = userId, WordId = wordId, Text = text, CardNote = cardNote });
        }
        else
        {
            meaning.Text = text;
            meaning.CardNote = cardNote;
            meaning.UpdatedAt = DateTime.UtcNow;
        }

        await userContext.SaveChangesAsync();

        return Results.Ok(new UserCustomMeaningDto { WordId = wordId, Text = text, CardNote = cardNote });
    }

    /// <summary>Deletes the word's custom meaning; a card note on the same word is kept.</summary>
    [HttpDelete("custom-meanings/{wordId}")]
    public async Task<IResult> DeleteCustomMeaning(int wordId)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        var meaning = await userContext.UserCustomMeanings
            .FirstOrDefaultAsync(e => e.UserId == userId && e.WordId == wordId);
        if (meaning?.Text == null) return Results.NotFound();

        if (meaning.CardNote == null)
        {
            userContext.UserCustomMeanings.Remove(meaning);
        }
        else
        {
            meaning.Text = null;
            meaning.UpdatedAt = DateTime.UtcNow;
        }

        await userContext.SaveChangesAsync();

        return Results.Ok(new { deleted = true });
    }

    [HttpPost("custom-meanings/batch")]
    [EnableRateLimiting("srs")]
    public async Task<IResult> GetCustomMeaningsBatch([FromBody] List<int> wordIds)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (wordIds is not { Count: > 0 and <= 50 }) return Results.BadRequest();

        var distinct = wordIds.Distinct().ToList();
        var meanings = await userContext.UserCustomMeanings
            .AsNoTracking()
            .Where(e => e.UserId == userId && e.Text != null && distinct.Contains(e.WordId))
            .ToDictionaryAsync(e => e.WordId, e => e.Text!);

        return Results.Ok(meanings);
    }

    /// <summary>Lists the notes that can move to <paramref name="to"/>: the ones whose word has nothing there yet.</summary>
    [HttpGet("custom-meanings/movable")]
    [EnableRateLimiting("srs")]
    public async Task<IResult> GetMovableWordNotes([FromQuery] WordNoteField to)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!Enum.IsDefined(to)) return Results.BadRequest();

        var notes = await MovableTo(to, userId)
                          .AsNoTracking()
                          .OrderByDescending(e => e.UpdatedAt)
                          .ThenBy(e => e.WordId)
                          .Select(e => new MovableWordNoteDto { WordId = e.WordId, Text = (e.Text ?? e.CardNote)! })
                          .ToListAsync();

        var wordIds = notes.Select(n => n.WordId).ToList();
        var readings = await jitenContext.WordForms
                                         .AsNoTracking()
                                         .Where(f => f.ReadingIndex == 0 && wordIds.Contains(f.WordId))
                                         .Select(f => new { f.WordId, f.RubyText })
                                         .ToDictionaryAsync(f => f.WordId, f => f.RubyText);
        foreach (var note in notes) note.Reading = readings.GetValueOrDefault(note.WordId);

        var bothFilled = await userContext.UserCustomMeanings
                                          .CountAsync(e => e.UserId == userId && e.Text != null && e.CardNote != null);

        return Results.Ok(new MovableWordNotesResponse { Notes = notes, BothFilled = bothFilled });
    }

    /// <summary>Moves the words' notes to the other field and returns the words that moved; a filled target is never overwritten.</summary>
    [HttpPost("custom-meanings/move")]
    [EnableRateLimiting("srs")]
    public async Task<IResult> MoveWordNotes([FromBody] MoveWordNotesRequest request)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!Enum.IsDefined(request.To) || request.WordIds is not { Count: > 0 }) return Results.BadRequest();

        var requested = request.WordIds.Distinct().ToList();
        var moving = MovableTo(request.To, userId).Where(e => requested.Contains(e.WordId));
        var moved = await moving.Select(e => e.WordId).ToListAsync();

        await moving.ExecuteUpdateAsync(s => s.SetProperty(e => e.Text, e => e.CardNote)
                                              .SetProperty(e => e.CardNote, e => e.Text)
                                              .SetProperty(e => e.UpdatedAt, DateTime.UtcNow));

        logger.LogInformation("User moved word notes: UserId={UserId}, To={To}, Count={Count}", userId, request.To, moved.Count);
        return Results.Ok(new { moved });
    }

    private IQueryable<UserCustomMeaning> MovableTo(WordNoteField to, string userId)
    {
        var rows = userContext.UserCustomMeanings.Where(e => e.UserId == userId);
        return to == WordNoteField.CardNote
            ? rows.Where(e => e.Text != null && e.CardNote == null)
            : rows.Where(e => e.CardNote != null && e.Text == null);
    }

    #endregion

    #region Hidden Definitions

    [HttpGet("hidden-definitions/{wordId}")]
    [EnableRateLimiting("srs")]
    public async Task<IResult> GetHiddenDefinitions(int wordId)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        var mask = await userContext.UserHiddenDefinitions
                                    .AsNoTracking()
                                    .Where(e => e.UserId == userId && e.WordId == wordId)
                                    .Select(e => e.HiddenMask)
                                    .FirstOrDefaultAsync();

        return Results.Ok(new UserHiddenDefinitionsDto { WordId = wordId, HiddenIndices = UserHiddenDefinition.ToIndices(mask) });
    }

    [HttpPut("hidden-definitions/{wordId}")]
    public async Task<IResult> UpdateHiddenDefinitions(int wordId, [FromBody] UpdateUserHiddenDefinitionsRequest request)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        var mask = UserHiddenDefinition.ToMask(request.HiddenIndices);

        var entry = await userContext.UserHiddenDefinitions
                                     .FirstOrDefaultAsync(e => e.UserId == userId && e.WordId == wordId);

        if (mask == 0)
        {
            if (entry != null) userContext.UserHiddenDefinitions.Remove(entry);
        }
        else if (entry == null)
        {
            userContext.UserHiddenDefinitions.Add(new UserHiddenDefinition { UserId = userId, WordId = wordId, HiddenMask = mask });
        }
        else
        {
            entry.HiddenMask = mask;
        }

        try
        {
            await userContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (entry == null && ex.IsUniqueViolation())
        {
            // A concurrent toggle inserted the row first; last write wins.
            userContext.ChangeTracker.Clear();
            await userContext.UserHiddenDefinitions
                             .Where(e => e.UserId == userId && e.WordId == wordId)
                             .ExecuteUpdateAsync(s => s.SetProperty(e => e.HiddenMask, mask));
        }

        return Results.Ok(new UserHiddenDefinitionsDto { WordId = wordId, HiddenIndices = UserHiddenDefinition.ToIndices(mask) });
    }

    [HttpPost("hidden-definitions/batch")]
    [EnableRateLimiting("srs")]
    public async Task<IResult> GetHiddenDefinitionsBatch([FromBody] List<int> wordIds)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (wordIds is not { Count: > 0 and <= 200 }) return Results.BadRequest();

        var distinct = wordIds.Distinct().ToList();
        var entries = await userContext.UserHiddenDefinitions
                                       .AsNoTracking()
                                       .Where(e => e.UserId == userId && distinct.Contains(e.WordId))
                                       .Select(e => new { e.WordId, e.HiddenMask })
                                       .ToListAsync();

        return Results.Ok(entries.ToDictionary(e => e.WordId, e => UserHiddenDefinition.ToIndices(e.HiddenMask)));
    }

    #endregion
}

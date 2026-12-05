using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

public record CardRestoreOutcome(
    int WordId,
    byte ReadingIndex,
    bool Restored,
    int ReviewsRestored,
    bool HistoryTruncated,
    string? Error);

public record KanjiRestoreOutcome(
    string Character,
    bool Restored,
    int ReviewsRestored,
    bool HistoryTruncated,
    string? Error);

/// <summary>
/// Puts archived cards and their history back into the collection
/// </summary>
public static class CardRestoreService
{
    /// <summary>
    /// Restores the archived forms the caller lists
    /// </summary>
    public static async Task<List<CardRestoreOutcome>> RestoreAsync(
        UserDbContext userCtx, JitenDbContext jitenCtx, string userId,
        IReadOnlyList<(int WordId, byte ReadingIndex)> keys)
    {
        if (keys.Count == 0)
            return [];

        var wordIds = keys.Select(k => k.WordId).Distinct().ToList();
        var readingCounts = await jitenCtx.WordForms
                                          .AsNoTracking()
                                          .Where(wf => wordIds.Contains(wf.WordId))
                                          .GroupBy(wf => wf.WordId)
                                          .Select(g => new { WordId = g.Key, ReadingCount = g.Count() })
                                          .ToDictionaryAsync(w => w.WordId, w => w.ReadingCount);

        var results = await RestoreCardsAsync(userCtx, userId, CardType.Word, keys.Select(k => CardKey.ForWord(k.WordId, k.ReadingIndex)).ToList(),
                                              key => !readingCounts.TryGetValue(key.WordId, out var readingCount)
                                                  ? "This word no longer exists in JMdict"
                                                  : key.ReadingIndex >= readingCount
                                                      ? "This form no longer exists in JMdict"
                                                      : null);
        return results.Select(r => new CardRestoreOutcome(r.Key.WordId, r.Key.ReadingIndex, r.Restored, r.ReviewsRestored, r.HistoryTruncated, r.Error))
                      .ToList();
    }

    /// <summary>Replays under the kanji FSRS parameters.</summary>
    public static async Task<List<KanjiRestoreOutcome>> RestoreKanjiAsync(
        UserDbContext userCtx, IKanjiDeckResolver kanjiCatalog, string userId, IReadOnlyList<string> characters)
    {
        if (characters.Count == 0)
            return [];

        var known = await kanjiCatalog.Describe(characters);
        var results = await RestoreCardsAsync(userCtx, userId, CardType.Kanji, characters.Select(CardKey.ForKanji).ToList(),
                                              key => known.ContainsKey(key.KanjiCharacter) ? null : "This kanji no longer exists");
        return results.Select(r => new KanjiRestoreOutcome(r.Key.KanjiCharacter, r.Restored, r.ReviewsRestored, r.HistoryTruncated, r.Error))
                      .ToList();
    }

    private readonly record struct RestoreResult(CardKey Key, bool Restored, int ReviewsRestored, bool HistoryTruncated, string? Error);

    /// <param name="goneReason">Why a key can no longer hold a card, or null when it still can.</param>
    private static async Task<List<RestoreResult>> RestoreCardsAsync(UserDbContext ctx, string userId, CardType cardType,
                                                                     IReadOnlyList<CardKey> keys, Func<CardKey, string?> goneReason)
    {
        var distinct = keys.Distinct().ToList();
        var rows = await CardArchiveService.LoadExistingAsync(ctx, userId, distinct);
        var liveCards = await LoadLiveCardsAsync(ctx, userId, cardType, distinct);

        var settings = await FsrsSettingsHelper.LoadAsync(ctx, userId);
        var parameterBlock = await FsrsSettingsHelper.ParameterBlockFor(ctx, userId, cardType, settings);
        var scheduler = FsrsSettingsHelper.CreateScheduler(settings, parameterBlock, enableFuzzing: true);
        var replayScheduler = FsrsSettingsHelper.CreateScheduler(settings, parameterBlock, enableFuzzing: false);

        var results = new List<RestoreResult>(distinct.Count);
        foreach (var key in distinct)
        {
            if (!rows.TryGetValue(key, out var row))
            {
                results.Add(new RestoreResult(key, false, 0, false, "Not in the archive"));
                continue;
            }

            if (goneReason(key) is { } gone)
            {
                results.Add(new RestoreResult(key, false, 0, false, gone));
                continue;
            }

            var (reviews, corrupt) = CardArchiveService.ReadReviews(row);
            if (corrupt)
            {
                results.Add(new RestoreResult(key, false, 0, true, "The stored history could not be read"));
                continue;
            }

            var restoredCount = liveCards.TryGetValue(key, out var liveCard)
                ? RestoreOntoLiveCard(ctx, liveCard, reviews, scheduler, replayScheduler)
                : RestoreAsNewCard(ctx, userId, row, reviews, scheduler, replayScheduler);

            ctx.FsrsCardArchives.Remove(row);
            results.Add(new RestoreResult(key, true, restoredCount, row.HistoryTruncated, null));
        }

        return results;
    }

    private static async Task<Dictionary<CardKey, FsrsCard>> LoadLiveCardsAsync(UserDbContext ctx, string userId, CardType cardType,
                                                                                IReadOnlyCollection<CardKey> keys)
    {
        var keySet = keys.ToHashSet();
        var query = ctx.CardsOfType(cardType).Include(c => c.ReviewLogs).Where(c => c.UserId == userId);
        if (cardType == CardType.Kanji)
        {
            var characters = keySet.Select(k => k.KanjiCharacter).Distinct().ToList();
            query = query.Where(c => characters.Contains(c.KanjiCharacter!));
        }
        else
        {
            var wordIds = keySet.Select(k => k.WordId).Distinct().ToList();
            query = query.Where(c => wordIds.Contains(c.WordId!.Value));
        }

        return (await query.ToListAsync()).Where(c => keySet.Contains(CardKey.Of(c))).ToDictionary(CardKey.Of);
    }

    /// <summary>Puts the history of auto-restorable removals back onto word cards the caller is about to insert; kanji cards have no system removals.</summary>
    public static async Task<int> AutoRestoreAsync(UserDbContext ctx, string userId, IReadOnlyList<FsrsCard> newCards,
                                                   bool restoreSchedule = true,
                                                   Func<FsrsCard, IEnumerable<DateTime>>? pendingReviewTimes = null)
    {
        if (newCards.Count == 0)
            return 0;

        var keySet = newCards.Select(c => c.WordKey()).ToHashSet();
        var wordIds = keySet.Select(k => k.WordId).Distinct().ToList();

        var rows = (await ctx.WordCardArchives
                             .Where(a => a.UserId == userId && wordIds.Contains(a.WordId!.Value)
                                         && (a.Reason == CardArchiveReason.KanaRedundancy
                                             || a.Reason == CardArchiveReason.FormPrune))
                             .ToListAsync())
                   .Where(a => keySet.Contains(a.WordKey()))
                   .ToDictionary(a => a.WordKey());

        if (rows.Count == 0)
            return 0;

        var restored = 0;

        foreach (var card in newCards)
        {
            if (!rows.TryGetValue(card.WordKey(), out var row))
                continue;

            var (reviews, corrupt) = CardArchiveService.ReadReviews(row);
            if (corrupt)
                continue;

            if (restoreSchedule)
            {
                card.Stability = row.Stability;
                card.Difficulty = row.Difficulty;
                card.StabilityFast = row.StabilityFast;
                card.Lapses = row.Lapses;
            }

            card.CreatedAt = row.CardCreatedAt;

            var known = card.ReviewLogs.Select(l => CardArchiveService.TruncateToSecond(l.ReviewDateTime))
                            .Concat((pendingReviewTimes?.Invoke(card) ?? []).Select(CardArchiveService.TruncateToSecond))
                            .ToHashSet();

            foreach (var review in CardArchiveService.DistinctBySecond(reviews, known))
                card.ReviewLogs.Add(new FsrsReviewLog
                                    {
                                        Rating = review.Rating,
                                        ReviewDateTime = review.ReviewDateTime,
                                        ReviewDuration = review.ReviewDuration,
                                        State = review.State
                                    });

            ctx.FsrsCardArchives.Remove(row);
            restored++;
        }

        return restored;
    }

    private static int RestoreAsNewCard(UserDbContext ctx, string userId, FsrsCardArchive row, List<PackedReview> reviews,
                                        FsrsScheduler scheduler, FsrsScheduler replayScheduler)
    {
        var card = FsrsCard.For(userId, CardKey.Of(row), row.State);
        if (card.State == row.State)
            card.Step = row.Step;

        card.Stability = row.Stability;
        card.Difficulty = row.Difficulty;
        card.StabilityFast = row.StabilityFast;
        card.Due = row.Due;
        card.LastReview = row.LastReview;
        card.Lapses = row.Lapses;
        card.CreatedAt = row.CardCreatedAt;
        card.Source = row.Source;

        foreach (var review in CardArchiveService.DistinctBySecond(reviews))
            card.ReviewLogs.Add(new FsrsReviewLog
                                {
                                    Rating = review.Rating,
                                    ReviewDateTime = review.ReviewDateTime,
                                    ReviewDuration = review.ReviewDuration,
                                    State = review.State
                                });

        if (row.HistoryMerged)
            FsrsReplay.Recompute(card, card.ReviewLogs.ToList(), scheduler, replayScheduler);
        else
            FsrsReplay.AdoptMemoryModel(card, card.ReviewLogs.ToList(), replayScheduler);

        ctx.FsrsCards.Add(card);
        return card.ReviewLogs.Count;
    }

    /// <summary>
    /// Merges archived history into a card the user has since re-created
    /// </summary>
    private static int RestoreOntoLiveCard(
        UserDbContext ctx, FsrsCard card, List<PackedReview> reviews,
        FsrsScheduler scheduler, FsrsScheduler replayScheduler)
    {
        var known = card.ReviewLogs.Select(l => CardArchiveService.TruncateToSecond(l.ReviewDateTime)).ToHashSet();
        var added = new List<FsrsReviewLog>();

        foreach (var review in CardArchiveService.DistinctBySecond(reviews, known))
        {
            var log = new FsrsReviewLog
                      {
                          CardId = card.CardId,
                          Rating = review.Rating,
                          ReviewDateTime = review.ReviewDateTime,
                          ReviewDuration = review.ReviewDuration,
                          State = review.State
                      };
            added.Add(log);
            card.ReviewLogs.Add(log);
        }

        if (added.Count > 0)
        {
            ctx.FsrsReviewLogs.AddRange(added);
            FsrsReplay.Recompute(card, card.ReviewLogs.ToList(), scheduler, replayScheduler);
        }

        return added.Count;
    }
}

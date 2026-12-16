using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Controllers;

public partial class StudyController
{
    private readonly record struct BatchEntry(CardKey Key, long CardId, bool IsNew, int State)
    {
        public static BatchEntry Review(FsrsCard card) => new(CardKey.Of(card), card.CardId, false, (int)card.State);

        public static BatchEntry NewWord(int wordId, byte readingIndex) => new(CardKey.ForWord(wordId, readingIndex), 0, true, (int)FsrsState.New);

        public static BatchEntry NewKanji(string character) => new(CardKey.ForKanji(character), 0, true, (int)FsrsState.New);

        public long WordKey => WordFormHelper.EncodeWordKey(Key.WordId, Key.ReadingIndex);
    }

    private readonly record struct CardLimits(int NewCardsPerDay, int MaxReviewsPerDay);

    private static CardLimits LimitsFor(StudySettingsDto settings, CardType cardType) => cardType switch
    {
        CardType.Word => new CardLimits(settings.NewCardsPerDay, settings.MaxReviewsPerDay),
        CardType.Kanji => new CardLimits(settings.KanjiNewCardsPerDay, settings.KanjiMaxReviewsPerDay),
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
    };

    /// <param name="NewCardsRemaining">Left under the daily new-card limit; extra new cards asked for do not raise it.</param>
    private readonly record struct StudyBudget(int NewCardBudget, int ReviewBudget, int NewCardsToday, int ReviewsToday, int NewCardsRemaining,
                                               int ReviewBudgetLeft, bool NewCardsPaused = false);

    /// <param name="studyMore">Ahead and recent-mistakes sessions serve no new cards and have no review cap.</param>
    private static StudyBudget BudgetFor(StudySettingsDto settings, CardType cardType, TodayReviewStats today, int? extraNewCards = null,
                                         int? extraReviews = null, bool studyMore = false)
    {
        var limits = LimitsFor(settings, cardType);
        var reviewsToday = settings.CountFailedReviews ? today.ReviewsToday : today.UniqueCardsToday;
        var newCardsRemaining = Math.Max(0, limits.NewCardsPerDay - today.NewCardsToday);
        var reviewBudgetLeft = Math.Max(0, limits.MaxReviewsPerDay - reviewsToday);
        return new StudyBudget(studyMore ? 0 : extraNewCards ?? newCardsRemaining,
                               studyMore ? int.MaxValue : extraReviews ?? reviewBudgetLeft,
                               today.NewCardsToday, reviewsToday, newCardsRemaining, reviewBudgetLeft);
    }

    /// <summary>Takes the new cards out of the budget while more reviews wait than today's limit still allows, when the user turned that on. Cards already reviewed today are left out on both sides, so learning steps and lapses cannot start the pause mid-session.</summary>
    private async Task<StudyBudget> PauseNewCardsOverReviewLimit(StudyBudget budget, string userId, CardType cardType, StudySettingsDto settings,
                                                                 TodayReviewStats today, DateTime todayStart, DateTime dueCutoff,
                                                                 List<UserStudyDeck>? activeStudyDecks = null, HashSet<long>? baseKeys = null)
    {
        if (settings.PauseNewCardsOverReviewLimit != true || budget.NewCardBudget <= 0)
            return budget;

        var waiting = ReviewableCards(userId, cardType)
            .Where(c => c.State != FsrsState.New && c.Due <= dueCutoff && (!c.LastReview.HasValue || c.LastReview < todayStart));
        var waitingCount = (await CountInReviewScope(userId, cardType, settings, waiting, activeStudyDecks, baseKeys)).Count;
        var limitLeft = Math.Max(0, LimitsFor(settings, cardType).MaxReviewsPerDay - today.UniqueCardsToday);
        return waitingCount > limitLeft ? budget with { NewCardBudget = 0, NewCardsRemaining = 0, NewCardsPaused = true } : budget;
    }

    private IQueryable<FsrsCard> ReviewableCards(string userId, CardType cardType)
        => userContext.CardsOfType(cardType)
                      .AsNoTracking()
                      .Where(c => c.UserId == userId
                                  && c.State != FsrsState.Blacklisted
                                  && c.State != FsrsState.Mastered
                                  && c.State != FsrsState.Suspended);

    private IQueryable<FsrsCard> DueQuery(string userId, CardType cardType, DateTime now, DateTime todayStart, DateTime dueCutoff,
                                          DateTime learnAheadCutoff)
        => ReviewableCards(userId, cardType)
           .Where(c => c.Due <= dueCutoff
                       || ((c.State == FsrsState.Learning || c.State == FsrsState.Relearning) && c.Due <= learnAheadCutoff))
           .Where(ReviewNotServedEarlySameDay(now, todayStart));

    /// <summary>Overdue before learn-ahead, then learning before reviews, then by due date: which due cards a review budget keeps.</summary>
    private static IQueryable<FsrsCard> InDueTierOrder(IQueryable<FsrsCard> cards, DateTime dueCutoff)
        => cards.OrderBy(c => c.Due <= dueCutoff ? 0 : 1)
                .ThenBy(c => c.State == FsrsState.Learning || c.State == FsrsState.Relearning ? 0 : 1)
                .ThenBy(c => c.Due);

    /// <summary>The in-memory sort key of <see cref="InDueTierOrder"/>.</summary>
    private static (int Overdue, int Learning, DateTime Due) DueTier(DateTime due, FsrsState state, DateTime dueCutoff)
        => (due <= dueCutoff ? 0 : 1, state is FsrsState.Learning or FsrsState.Relearning ? 0 : 1, due);

    private Task<List<long>> RecentMistakeCardIds(string userId, CardType cardType, DateTime cutoff)
        => userContext.ReviewLogsOf(cardType)
                      .AsNoTracking()
                      .Where(l => l.Card.UserId == userId
                                  && l.Rating == FsrsRating.Again
                                  && l.ReviewDateTime >= cutoff)
                      .Select(l => l.CardId)
                      .Distinct()
                      .ToListAsync();

    /// <summary>Cards rated Again since <paramref name="cutoff"/> that have since graduated to Review and are not due yet; null when there are none.</summary>
    private async Task<IQueryable<FsrsCard>?> RecentMistakeQuery(string userId, CardType cardType, DateTime now, DateTime cutoff)
    {
        var mistakeCardIds = await RecentMistakeCardIds(userId, cardType, cutoff);
        return mistakeCardIds.Count == 0
            ? null
            : userContext.CardsOfType(cardType)
                         .AsNoTracking()
                         .Where(c => mistakeCardIds.Contains(c.CardId) && c.State == FsrsState.Review && c.Due > now);
    }

    /// <returns>The filter applied, or null when reviews are not limited.</returns>
    private async Task<(int Count, ReviewScopeFilter? Filter)> CountInReviewScope(string userId, CardType cardType, StudySettingsDto settings,
                                                                              IQueryable<FsrsCard> cards, List<UserStudyDeck>? activeStudyDecks = null,
                                                                              HashSet<long>? baseKeys = null)
    {
        if (!StudyDeckReviewScope.ReviewsLimitedToStudyDecks(settings))
            return (await cards.CountAsync(), null);

        var keys = await cards.Select(c => new { c.WordId, c.ReadingIndex, c.KanjiCharacter }).ToListAsync();
        var filter = await BuildReviewFilter(userId, cardType, settings, keys.Select(c => (c.WordId, c.ReadingIndex)), activeStudyDecks, baseKeys);
        return (keys.Count(k => filter.Contains(k.WordId, k.ReadingIndex, k.KanjiCharacter)), filter);
    }

    /// <summary>The due cards a review budget keeps, in due-tier order, and how many were due in all; recent mistakes when <paramref name="mistakeDays"/> is set. <see cref="MergeCardTypes"/> applies the review sort order.</summary>
    private async Task<(int TotalDue, List<FsrsCard> Cards)> SelectReviews(string userId, CardType cardType, StudySettingsDto settings, int reviewBudget,
                                                                          int? mistakeDays, DateTimeOffset? reviewedBefore, DateTime now, DateTime todayStart,
                                                                          DateTime dueCutoff, DateTime learnAheadCutoff,
                                                                          List<UserStudyDeck>? activeStudyDecks)
    {
        if (reviewBudget <= 0)
            return (0, []);

        if (mistakeDays is { } days)
        {
            var mistakeQuery = await RecentMistakeQuery(userId, cardType, now, now.AddDays(-days));
            if (mistakeQuery == null)
                return (0, []);
            if (reviewedBefore is { } before)
            {
                var sessionStart = before.UtcDateTime;
                mistakeQuery = mistakeQuery.Where(c => !c.LastReview.HasValue || c.LastReview < sessionStart);
            }

            var mistakes = await mistakeQuery.OrderBy(c => c.Due).Take(reviewBudget).ToListAsync();
            return (mistakes.Count, mistakes);
        }

        var dueQuery = DueQuery(userId, cardType, now, todayStart, dueCutoff, learnAheadCutoff);
        if (!StudyDeckReviewScope.ReviewsLimitedToStudyDecks(settings))
            return (await dueQuery.CountAsync(), await InDueTierOrder(dueQuery, dueCutoff).Take(reviewBudget).ToListAsync());

        var allDue = await dueQuery.Select(c => new { c.CardId, c.WordId, c.ReadingIndex, c.KanjiCharacter, c.Due, c.State }).ToListAsync();
        var filter = await BuildReviewFilter(userId, cardType, settings, allDue.Select(c => (c.WordId, c.ReadingIndex)), activeStudyDecks);
        var inScope = allDue.Where(c => filter.Contains(c.WordId, c.ReadingIndex, c.KanjiCharacter)).ToList();
        var keptIds = inScope.OrderBy(c => DueTier(c.Due, c.State, dueCutoff)).Take(reviewBudget).Select(c => c.CardId).ToList();

        var kept = await userContext.FsrsCards.AsNoTracking().Where(c => keptIds.Contains(c.CardId)).ToDictionaryAsync(c => c.CardId);
        return (inScope.Count, keptIds.Where(kept.ContainsKey).Select(id => kept[id]).ToList());
    }

    /// <summary>Sorts the reviews of every included type together, the only review sort a batch gets; new cards alternate word and kanji so the batch limit never cuts off one type.</summary>
    private async Task<List<BatchEntry>> MergeCardTypes(
        List<FsrsCard> dueCards, List<BatchEntry> newWords,
        IReadOnlyList<KanjiCandidate> newKanji, StudySettingsDto settings, FsrsScheduler wordScheduler, FsrsScheduler? kanjiScheduler, DateTime now,
        DateTime dueCutoff, bool recentMistakes)
    {
        var sorted = recentMistakes && settings.ReviewSortOrder == StudyReviewSortOrder.RetrievabilityAscending
            ? dueCards.OrderBy(c => c.Due).ToList()
            : await OrderDueReviews(dueCards, settings.ReviewSortOrder, wordScheduler, now, dueCutoff, kanjiScheduler);

        var merged = sorted.Select(BatchEntry.Review).ToList();
        for (var i = 0; i < Math.Max(newWords.Count, newKanji.Count); i++)
        {
            if (i < newWords.Count) merged.Add(newWords[i]);
            if (i < newKanji.Count) merged.Add(BatchEntry.NewKanji(newKanji[i].Character));
        }

        return merged;
    }
}

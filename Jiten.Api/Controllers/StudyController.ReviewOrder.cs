using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Core.Data.FSRS;

namespace Jiten.Api.Controllers;

public partial class StudyController
{
    private readonly record struct ReviewSortKey(FsrsCard Card, int Tier, bool HasMemory, double Retrievability, double DaysOverdue, int Rank)
    {
        /// <summary>Cards without a memory state have no retrievability, so they count as the most forgotten, ranked by days overdue.</summary>
        public double ForgottenFirstKey => HasMemory ? Retrievability : -DaysOverdue;
    }

    /// <summary>Overdue before early, then learning before reviews; the sort order only ranks inside each tier, and frequency orders rank kanji with the unranked words.</summary>
    /// <param name="kanjiScheduler">Reads the retrievability of kanji cards, which follow their own parameters; defaults to <paramref name="scheduler"/>.</param>
    private async Task<List<FsrsCard>> OrderDueReviews(List<FsrsCard> cards, StudyReviewSortOrder order,
                                                       FsrsScheduler scheduler, DateTime now, DateTime dueCutoff,
                                                       FsrsScheduler? kanjiScheduler = null)
    {
        if (cards.Count <= 1) return cards;

        ScopedFormFrequencies? frequencies = order is StudyReviewSortOrder.FrequencyRankAscending or StudyReviewSortOrder.FrequencyRankDescending
            ? await frequencySource.LoadFrequencies(context, cards.Where(c => c.CardType == CardType.Word).Select(c => c.RequireWordId()).Distinct().ToList())
            : null;

        var keyed = cards.Select(c =>
        {
            var (cardScheduler, rank) = c.CardType switch
            {
                CardType.Word => (scheduler, frequencies?.Resolve(c.RequireWordId(), c.ReadingIndex).Rank ?? 0),
                CardType.Kanji => (kanjiScheduler ?? scheduler, 0),
                _ => throw new ArgumentOutOfRangeException(nameof(cards), c.CardType, "Unknown card type.")
            };
            var hasMemory = c is { Stability: > 0, LastReview: not null };
            var retrievability = hasMemory ? cardScheduler.GetCardRetrievability(c, now) : 0;
            var tier = (c.Due <= dueCutoff ? 0 : 2) + (c.State is FsrsState.Learning or FsrsState.Relearning ? 0 : 1);

            return new ReviewSortKey(c, tier, hasMemory, retrievability, (now - c.Due).TotalDays, rank);
        }).ToList();

        var tiered = keyed.OrderBy(k => k.Tier);
        var ordered = order switch
        {
            StudyReviewSortOrder.RetrievabilityDescending => tiered
                .ThenByDescending(k => k.HasMemory)
                .ThenByDescending(k => k.ForgottenFirstKey),
            StudyReviewSortOrder.DifficultyDescending => tiered
                .ThenBy(k => k.Card.Difficulty is null)
                .ThenByDescending(k => k.Card.Difficulty)
                .ThenBy(k => k.HasMemory)
                .ThenBy(k => k.ForgottenFirstKey),
            StudyReviewSortOrder.DifficultyAscending => tiered
                .ThenBy(k => k.Card.Difficulty is null)
                .ThenBy(k => k.Card.Difficulty)
                .ThenBy(k => k.HasMemory)
                .ThenBy(k => k.ForgottenFirstKey),
            StudyReviewSortOrder.FrequencyRankAscending => tiered
                .ThenBy(k => k.Rank <= 0)
                .ThenBy(k => k.Rank)
                .ThenBy(k => k.HasMemory)
                .ThenBy(k => k.ForgottenFirstKey),
            StudyReviewSortOrder.FrequencyRankDescending => tiered
                .ThenBy(k => k.Rank <= 0)
                .ThenByDescending(k => k.Rank)
                .ThenBy(k => k.HasMemory)
                .ThenBy(k => k.ForgottenFirstKey),
            StudyReviewSortOrder.Random => tiered.ThenBy(_ => Random.Shared.Next()),
            _ => tiered
                .ThenBy(k => k.HasMemory)
                .ThenBy(k => k.ForgottenFirstKey)
        };

        return ordered.Select(k => k.Card).ToList();
    }
}

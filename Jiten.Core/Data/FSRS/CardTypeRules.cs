using System.Linq.Expressions;

namespace Jiten.Core.Data.FSRS;

/// <summary>Per-card-type facts of the daily review rollup, which keeps every review in ReviewCount and kanji reviews again in KanjiReviewCount.</summary>
public static class CardTypeRules
{
    public static Expression<Func<UserReviewDaily, int>> ReviewCountOf(CardType cardType) => cardType switch
    {
        CardType.Word => d => d.ReviewCount - d.KanjiReviewCount,
        CardType.Kanji => d => d.KanjiReviewCount,
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
    };

    public static Expression<Func<UserReviewDaily, bool>> HasReviewsOf(CardType cardType) => cardType switch
    {
        CardType.Word => d => d.ReviewCount - d.KanjiReviewCount > 0,
        CardType.Kanji => d => d.KanjiReviewCount > 0,
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
    };

    public static int KanjiReviewDelta(CardType cardType, int reviewDelta) => cardType switch
    {
        CardType.Word => 0,
        CardType.Kanji => reviewDelta,
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
    };
}

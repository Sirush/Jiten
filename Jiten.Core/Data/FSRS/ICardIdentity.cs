namespace Jiten.Core.Data.FSRS;

/// <summary>The identity columns a live card and its archive share.</summary>
public interface ICardIdentity
{
    CardType CardType { get; }
    int? WordId { get; }
    byte ReadingIndex { get; }
    string? KanjiCharacter { get; }

    /// <summary>Names the row in exception messages.</summary>
    string RowLabel { get; }
}

public static class CardIdentityQueries
{
    /// <summary>Filters on WordId alone: CK_FsrsCard_CardKey makes it equivalent to CardType = Word, and unlike CardType it has planner statistics and sits in the key index.</summary>
    public static IQueryable<T> WhereWordCards<T>(this IQueryable<T> source) where T : class, ICardIdentity
        => source.Where(c => c.WordId != null);

    public static IQueryable<T> WhereKanjiCards<T>(this IQueryable<T> source) where T : class, ICardIdentity
        => source.Where(c => c.CardType == CardType.Kanji && c.KanjiCharacter != null);

    public static IQueryable<T> WhereCardType<T>(this IQueryable<T> source, CardType cardType) where T : class, ICardIdentity => cardType switch
    {
        CardType.Word => source.WhereWordCards(),
        CardType.Kanji => source.WhereKanjiCards(),
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, null)
    };
}

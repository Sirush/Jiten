namespace Jiten.Core.Data.FSRS;

/// <summary>In-memory only: EF cannot translate these, so inside a query write <c>c.WordId!.Value</c>.</summary>
public static class WordCardKeys
{
    public static int RequireWordId(this ICardIdentity card)
        => card.WordId ?? throw new InvalidOperationException($"{card.RowLabel} is a {card.CardType} card and has no word.");

    public static (int WordId, byte ReadingIndex) WordKey(this ICardIdentity card)
        => (card.RequireWordId(), card.ReadingIndex);
}

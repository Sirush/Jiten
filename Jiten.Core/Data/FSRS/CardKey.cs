namespace Jiten.Core.Data.FSRS;

/// <summary>A card's identity within one user: a word form for word cards, a character for kanji cards.</summary>
public readonly record struct CardKey(CardType Type, int WordId, byte ReadingIndex, string KanjiCharacter)
{
    public static CardKey ForWord(int wordId, byte readingIndex) => new(CardType.Word, wordId, readingIndex, "");

    public static CardKey ForKanji(string character) => new(CardType.Kanji, 0, 0, character);

    public static CardKey Of(ICardIdentity card) => card.CardType switch
    {
        CardType.Word => ForWord(card.RequireWordId(), card.ReadingIndex),
        CardType.Kanji => ForKanji(card.KanjiCharacter ?? throw new InvalidOperationException($"{card.RowLabel} is a kanji card with no character.")),
        _ => throw new ArgumentOutOfRangeException(nameof(card), card.CardType, "Unknown card type.")
    };

    /// <summary>Key in the shared new-card cursor hint store: the <see cref="WordFormKey"/> for words, the negated codepoint for kanji, so the two never collide.</summary>
    public long CursorHint => Type switch
    {
        CardType.Word => WordFormKey.Encode(WordId, ReadingIndex),
        CardType.Kanji => -char.ConvertToUtf32(KanjiCharacter, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(Type), Type, "Unknown card type.")
    };
}

namespace Jiten.Core.Data.FSRS;

/// <summary>
/// Represents a spaced repetition card with scheduling information
/// </summary>
public class FsrsCard : ICardIdentity
{
    /// <summary>
    /// Unique identifier for the card
    /// </summary>
    public long CardId { get; set; }

    public string UserId { get; set; } = default!;
    public CardType CardType { get; set; }
    /// <summary>Null on kanji cards.</summary>
    public int? WordId { get; set; }
    /// <summary>0 on kanji cards.</summary>
    public byte ReadingIndex { get; set; }
    /// <summary>Null on word cards.</summary>
    public string? KanjiCharacter { get; set; }

    /// <summary>
    /// Current learning state of the card
    /// </summary>
    public FsrsState State { get; set; }

    /// <summary>
    /// Current step in learning/relearning sequence (null for review state)
    /// </summary>
    public int? Step { get; set; }

    /// <summary>
    /// Memory stability in days - how long the card can be remembered
    /// </summary>
    public double? Stability { get; set; }

    /// <summary>
    /// Card difficulty on a scale of 1-10
    /// </summary>
    public double? Difficulty { get; set; }

    /// <summary>FSRS-7 fast-trace stability; null under FSRS-6. Derived from the review log, so a replay rebuilds it.</summary>
    public double? StabilityFast { get; set; }

    /// <summary>
    /// When the card is next due for review
    /// </summary>
    public DateTime Due { get; set; }

    /// <summary>
    /// When the card was last reviewed (null for new cards)
    /// </summary>
    public DateTime? LastReview { get; set; }

    public int Lapses { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>Set once at insert; later activity never rewrites it, so the first origin wins.</summary>
    public CardSource Source { get; set; }

    /// <summary>The <see cref="CardBatch"/> that inserted the card; null for cards created one at a time.</summary>
    public Guid? SourceBatchId { get; set; }

    /// <summary>
    /// Review history for this card
    /// </summary>
    public ICollection<FsrsReviewLog> ReviewLogs { get; set; } = new List<FsrsReviewLog>();

    string ICardIdentity.RowLabel => $"Card {CardId}";

    public FsrsCard()
    {
    }

    public FsrsCard(
        string userId,
        int wordId,
        byte readingIndex,
        long? cardId = null,
        FsrsState state = FsrsState.Learning,
        int? step = null,
        double? stability = null,
        double? difficulty = null,
        DateTime? due = null,
        DateTime? lastReview = null)
        : this(userId, CardType.Word, wordId, readingIndex, null, cardId, state, step, stability, difficulty, due, lastReview)
    {
    }

    private FsrsCard(
        string userId,
        CardType cardType,
        int? wordId,
        byte readingIndex,
        string? kanjiCharacter,
        long? cardId,
        FsrsState state,
        int? step,
        double? stability,
        double? difficulty,
        DateTime? due,
        DateTime? lastReview)
    {
        CardId = cardId ?? 0;
        UserId = userId;
        CardType = cardType;
        WordId = wordId;
        ReadingIndex = readingIndex;
        KanjiCharacter = kanjiCharacter;
        State = state;
        Step = state == FsrsState.Learning && step == null ? 0 : step;
        Stability = stability;
        Difficulty = difficulty;
        Due = due ?? DateTime.UtcNow;
        LastReview = lastReview;
        CreatedAt = DateTime.UtcNow;
    }

    public static FsrsCard ForKanji(
        string userId,
        string kanjiCharacter,
        FsrsState state = FsrsState.Learning,
        DateTime? due = null,
        DateTime? lastReview = null)
        => new(userId, CardType.Kanji, null, 0, kanjiCharacter, null, state, null, null, null, due, lastReview);

    /// <summary>A kanji card is never stored in state New, which only legacy word cards still carry; a New kanji starts in Learning.</summary>
    public static FsrsCard For(string userId, CardKey key, FsrsState state = FsrsState.Learning)
        => key.Type switch
        {
            CardType.Word => new FsrsCard(userId, key.WordId, key.ReadingIndex, state: state),
            CardType.Kanji => ForKanji(userId, key.KanjiCharacter, state == FsrsState.New ? FsrsState.Learning : state),
            _ => throw new ArgumentOutOfRangeException(nameof(key), key.Type, "Unknown card type.")
        };

    /// <summary>A card with the same identity and a fresh schedule, as the starting point of a replay.</summary>
    public FsrsCard CloneUnreviewed()
        => new(UserId, CardType, WordId, ReadingIndex, KanjiCharacter, null, FsrsState.Learning, null, null, null, null, null);

    /// <summary>
    /// Creates a deep copy of the card
    /// </summary>
    public FsrsCard Clone()
    {
        return new FsrsCard(UserId, CardType, WordId, ReadingIndex, KanjiCharacter, CardId, State, Step, Stability, Difficulty, Due, LastReview)
        {
            Lapses = Lapses,
            CreatedAt = CreatedAt,
            StabilityFast = StabilityFast,
            Source = Source,
            SourceBatchId = SourceBatchId
        };
    }
}
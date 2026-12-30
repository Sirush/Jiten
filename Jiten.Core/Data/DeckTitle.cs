namespace Jiten.Core.Data;

public class DeckTitle
{
        /// <summary>Shared by the deck's own title columns, which a database trigger copies into this table</summary>
        public const int MaxLength = 500;

        public int DeckTitleId { get; set; }
        public int DeckId { get; set; }

        public string Title { get; set; } = null!;
        public DeckTitleType TitleType { get; set; }

        /// <summary>
        /// Generated column - Title with spaces removed for flexible search matching.
        /// This is computed by the database (GENERATED ALWAYS AS).
        /// </summary>
        public string? TitleNoSpaces { get; set; }

        public Deck Deck { get; set; } = null!;
}
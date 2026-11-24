using Jiten.Core.Data.FSRS;

namespace Jiten.Core.Data.User;

/// <summary>A user's study settings plus the word-card parameter block.</summary>
public class UserFsrsSettings : FsrsParameterBlock
{
    public override CardType CardType => CardType.Word;

    public string SettingsJson { get; set; } = "{}";

    /// <summary>Study deck that supplies the next new card under round-robin gathering; null or a vanished deck restarts at the top.</summary>
    public int? NewCardCursorStudyDeckId { get; set; }

    /// <summary>The same cursor over the isolated-card kanji decks, which fill their own new-card budget.</summary>
    public int? KanjiNewCardCursorStudyDeckId { get; set; }
}

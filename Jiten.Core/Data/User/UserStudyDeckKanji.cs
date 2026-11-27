namespace Jiten.Core.Data.User;

public class UserStudyDeckKanji
{
    public int UserStudyDeckId { get; set; }
    public string KanjiCharacter { get; set; } = "";
    public int SortOrder { get; set; }

    public UserStudyDeck StudyDeck { get; set; } = default!;
}

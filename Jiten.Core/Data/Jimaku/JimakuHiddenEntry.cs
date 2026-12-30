namespace Jiten.Core.Data.Jimaku;

/// <summary>
/// A Jimaku entry an admin dismissed from the untracked uploads. It stays dismissed when new files arrive.
/// </summary>
public class JimakuHiddenEntry
{
    public int JimakuEntryId { get; set; }

    public DateTimeOffset HiddenAt { get; set; }
}

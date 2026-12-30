namespace Jiten.Parser;

public enum WordChoiceKind
{
    /// <summary>First-pass form scoring, with nothing overriding it.</summary>
    Scored,
    Pinned,

    /// <summary>Scored among the candidates a stage allowed.</summary>
    Constrained,
    DiscoveredName,
    DeckName,

    /// <summary>Neighbouring words changed the first-pass pick.</summary>
    Context
}

/// <summary>Which mechanism chose a token's word. Only parser changes should alter a label, never the state of a cache.</summary>
public readonly record struct WordChoice(WordChoiceKind Kind, string Source = "")
{
    public override string ToString() => Kind switch
    {
        WordChoiceKind.Pinned => $"pin:{Source}",
        WordChoiceKind.Constrained => $"candidates:{Source}",
        WordChoiceKind.DiscoveredName => "discovered-name",
        WordChoiceKind.DeckName => "deck-name",
        WordChoiceKind.Context => $"context:{Source}",
        _ => "scored"
    };
}

namespace Jiten.Parser;

[Flags]
public enum PinGuards
{
    None = 0,

    /// <summary>Compounds must not absorb the token (ordinal 目); unguarded pins stay absorbable by attested spans (そうした).</summary>
    Compounds = 1,

    /// <summary>Misparse gates must not overrule it (え|っつった); compound matches pin without this guard.</summary>
    MisparseGates = 2,

    /// <summary>Expressions must not absorb the token either (間|も|なく after a verb is not 間もなく "soon").</summary>
    Expressions = 4
}

/// <summary>A word choice made before scoring. Immutable, because copies of a token share it.</summary>
public sealed class WordPin
{
    /// <summary>Null when only <see cref="CandidateWordIds"/> constrains the choice.</summary>
    public int? WordId { get; init; }
    public byte? ReadingIndex { get; init; }

    /// <summary>A pinned word skips deconjugation, so its conjugation chain travels with the pin.</summary>
    public IReadOnlyList<string>? Conjugations { get; init; }

    /// <summary>When set, the token goes through the full scorer, limited to these words.</summary>
    public IReadOnlyList<int>? CandidateWordIds { get; init; }
    public PinGuards Guards { get; init; }

    /// <summary>The stage or rewrite rule that made the choice.</summary>
    public string Source { get; init; } = string.Empty;
}

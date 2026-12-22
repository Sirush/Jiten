namespace Jiten.Core.Services;

/// <summary>Shares a plan between a reader's separate tastes in proportion to how much of each they read. Never touches a reader with one taste.</summary>
/// <param name="readPerGroup">Titles read per group of <see cref="RoadmapTaste.Groups"/>.</param>
public sealed class RoadmapTasteBalance(IReadOnlyList<int> readPerGroup, double lean)
{
    /// <summary>Setting from which picks follow the shares in full; below it they follow less closely, so the slightest lean does not reorder a whole plan.</summary>
    private const double FullShareLean = 1.5;

    private readonly int[] _picked = new int[readPerGroup.Count];

    public void Pick(int group)
    {
        if (!Shares(group))
            return;
        _picked[group]++;
    }

    /// <summary>1 for the taste most due a pick, less the further another one is ahead of its share.</summary>
    public double Weight(int group)
    {
        if (lean <= 0 || !Shares(group))
            return 1.0;

        return Math.Pow(Claim(group) / Enumerable.Range(0, readPerGroup.Count).Max(Claim), Math.Min(1, lean / FullShareLean));
    }

    private bool Shares(int group) => group >= 0 && readPerGroup.Count > 1;

    private double Claim(int group) => readPerGroup[group] / (2.0 * _picked[group] + 1);
}

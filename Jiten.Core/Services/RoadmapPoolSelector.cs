using Jiten.Core.Data;
using Jiten.Core.Data.Billing;

namespace Jiten.Core.Services;

/// <summary>A title that passed the plan's filters, reduced to what choosing the pool needs.</summary>
/// <param name="Hours">Length as scoring sees it, 0 when unknown.</param>
public readonly record struct RoadmapPoolDeck(int DeckId, MediaType MediaType, DifficultyFamily Family, double Difficulty, double Hours = 0);

public sealed class RoadmapPoolInput
{
    public required RoadmapDefinition Settings { get; init; }

    /// <summary>Titles that match the filters and that the user can still be offered, without the goal.</summary>
    public required IReadOnlyList<RoadmapPoolDeck> Available { get; init; }

    public IReadOnlySet<int> Planning { get; init; } = new HashSet<int>();

    /// <summary>Deck id to <see cref="RoadmapTaste.Score"/>; empty without history.</summary>
    public IReadOnlyDictionary<int, double> Taste { get; init; } = new Dictionary<int, double>();

    /// <summary>Deck id to cosine against the goal; empty outside goal mode.</summary>
    public IReadOnlyDictionary<int, float> GoalSimilarity { get; init; } = new Dictionary<int, float>();

    /// <summary>Deck id to the occurrences of the goal's text it would teach. Slow to load, and only read when the scope exceeds the cap; null otherwise.</summary>
    public IReadOnlyDictionary<int, long>? GoalYield { get; set; }

    /// <summary>Stored coverage of a deck, 0-1. Null when the user's coverage was never computed, which is not the same as 0.</summary>
    public Func<int, double>? Coverage { get; init; }

    public required int Cap { get; init; }
}

/// <summary>Decides which titles a run loads. The cap is a memory budget, so what it cuts must be what the search needs least.</summary>
public static class RoadmapPoolSelector
{
    /// <summary>Stored coverage lags the live known set, so titles this close under the floor still count as readable.</summary>
    public const double StaleCoverageMargin = 0.05;

    /// <summary>Share of the cap kept for titles below the floor: earlier steps unlock some of them, and the drill needs one.</summary>
    public const double LockedShare = 0.2;

    /// <summary>Goal mode: share of the cap guaranteed to titles readable today. A route starts on those, but most of what
    /// carries it to a hard goal only unlocks on the way, so the rest is open to any title.</summary>
    public const double GoalReadableShare = 0.5;

    /// <summary>How much of the filtered catalogue counts as similar to the user's list.</summary>
    public const double SimilarShare = 0.2;

    /// <summary>Fewest titles that count as similar, so narrow filters still leave a choice.</summary>
    public const int MinSimilar = 150;

    /// <summary>Whether <see cref="Scope"/> reads <see cref="RoadmapPoolInput.Taste"/>. Leaning away from the user's taste needs the titles that "similar" would leave out.</summary>
    public static bool ScopeFollowsTaste(RoadmapDefinition settings) =>
        settings is { CandidateMode: RoadmapCandidateMode.Seeded, ContentSimilarity: >= 0 };

    /// <summary>Every title the plan's source setting admits, before the cap.</summary>
    public static List<RoadmapPoolDeck> Scope(RoadmapPoolInput input)
    {
        var settings = input.Settings;

        if (settings.CandidateMode == RoadmapCandidateMode.ListOnly)
            return input.Available.Where(d => input.Planning.Contains(d.DeckId)).ToList();

        if (!ScopeFollowsTaste(settings))
            return input.Available.ToList();

        var similarCount = Math.Max(MinSimilar, (int)(input.Available.Count * SimilarShare));
        var admitted = BestFitFirst(input, input.Available.Where(d => input.Taste.ContainsKey(d.DeckId) && !input.Planning.Contains(d.DeckId)))
                       .Take(similarCount)
                       .Select(d => d.DeckId)
                       .ToHashSet();
        admitted.UnionWith(input.Planning);

        var scope = input.Available.Where(d => admitted.Contains(d.DeckId)).ToList();
        if (scope.Count == 0)
            return input.Available.ToList();

        var nearGoal = input.Available.Where(d => input.GoalSimilarity.ContainsKey(d.DeckId))
                       .OrderByDescending(d => input.GoalSimilarity[d.DeckId])
                       .ThenBy(d => d.DeckId)
                       .Take(Math.Min(input.Cap, similarCount))
                       .Where(d => !admitted.Contains(d.DeckId));
        scope.AddRange(nearGoal);
        return scope;
    }

    /// <summary>The titles to load, at most <see cref="RoadmapPoolInput.Cap"/> of them.</summary>
    public static List<int> Select(RoadmapPoolInput input)
    {
        var scope = Scope(input);
        if (scope.Count <= input.Cap)
            return scope.Select(d => d.DeckId).ToList();

        if (input.GoalYield is { } yield)
            return SelectForGoal(input, scope, yield);

        if (input.Coverage is not { } coverage)
            return PickReadable(input, scope, input.Cap);

        var threshold = input.Settings.ComprehensionFloor - StaleCoverageMargin;
        var readable = scope.Where(d => coverage(d.DeckId) >= threshold).ToList();
        var locked = scope.Where(d => coverage(d.DeckId) < threshold)
                          .OrderByDescending(d => coverage(d.DeckId))
                          .ThenBy(d => d.Difficulty)
                          .ThenBy(d => d.DeckId)
                          .ToList();

        var reserved = Math.Min(locked.Count, (int)(input.Cap * LockedShare));
        var picked = PickReadable(input, readable, input.Cap - reserved);
        picked.AddRange(locked.Take(input.Cap - picked.Count).Select(d => d.DeckId));
        return picked;
    }

    private static List<int> SelectForGoal(RoadmapPoolInput input, List<RoadmapPoolDeck> scope, IReadOnlyDictionary<int, long> yield)
    {
        var teaching = scope.Where(d => yield.ContainsKey(d.DeckId)).ToList();
        if (teaching.Count == 0)
            return PickReadable(input, scope, input.Cap);

        double Value(RoadmapPoolDeck deck) => yield[deck.DeckId] * RoadmapTaste.Weight(TasteOf(input, deck.DeckId), input.Settings.ContentSimilarity);
        var byRate = teaching.OrderByDescending(d => Value(d) / RoadmapEngine.EffortCost(d.Hours, input.Settings.Preference))
                             .ThenBy(d => d.DeckId);
        var byTotal = teaching.OrderByDescending(Value).ThenBy(d => d.DeckId);

        // Rate alone fills the pool with short titles, whose words overlap so much that a full plan of them stalls early.
        var ranked = byRate.Zip(byTotal).SelectMany(pair => new[] { pair.First.DeckId, pair.Second.DeckId }).Distinct().ToList();

        var floor = input.Settings.ComprehensionFloor - StaleCoverageMargin;
        var picked = input.Coverage is { } coverage
            ? ranked.Where(id => coverage(id) >= floor).Take((int)(input.Cap * GoalReadableShare)).ToHashSet()
            : [];

        foreach (var id in ranked)
        {
            if (picked.Count >= input.Cap)
                break;
            picked.Add(id);
        }

        return picked.ToList();
    }

    private static List<int> PickReadable(RoadmapPoolInput input, List<RoadmapPoolDeck> decks, int slots)
    {
        if (decks.Count <= slots)
            return decks.Select(d => d.DeckId).ToList();

        var picked = new List<int>(slots);

        if (input.Settings.CandidateMode != RoadmapCandidateMode.CatalogWide)
            picked.AddRange(decks.Where(d => input.Planning.Contains(d.DeckId)).Take(slots).Select(d => d.DeckId));

        var already = picked.ToHashSet();
        var rest = decks.Where(d => !already.Contains(d.DeckId)).ToList();
        picked.AddRange(PickByTaste(input, rest, slots - picked.Count));
        return picked;
    }

    private static IEnumerable<int> PickByTaste(RoadmapPoolInput input, List<RoadmapPoolDeck> decks, int slots)
    {
        var lean = input.Settings.ContentSimilarity;
        var nearest = BestFitFirst(input, decks).Select(d => d.DeckId);

        if (input.Taste.Count == 0)
            return SpreadByDifficulty(decks, input.Settings, slots);
        if (input.Settings.CandidateMode == RoadmapCandidateMode.Seeded && lean >= 0)
            return nearest.Take(slots);
        if (lean == 0)
            return SpreadByDifficulty(decks, input.Settings, slots);

        return LeaningSample(lean > 0 ? nearest.ToList() : nearest.Reverse().ToList(), slots, Math.Abs(lean));
    }

    /// <summary>A planned title is one the user asked for, whatever it resembles, unless the plan leans away from their taste or draws on nothing else.</summary>
    public static double TasteOf(RoadmapPoolInput input, int deckId) =>
        input.Settings is { ContentSimilarity: >= 0, CandidateMode: not RoadmapCandidateMode.ListOnly } && input.Planning.Contains(deckId)
            ? RoadmapTaste.Planned
            : input.Taste.GetValueOrDefault(deckId, RoadmapTaste.Neutral);

    private static IEnumerable<RoadmapPoolDeck> BestFitFirst(RoadmapPoolInput input, IEnumerable<RoadmapPoolDeck> decks) =>
        decks.OrderByDescending(d => TasteOf(input, d.DeckId)).ThenBy(d => d.DeckId);

    /// <summary>Samples the whole list but ever more densely towards its head as <paramref name="lean"/> grows; taking only
    /// the head would fill a "different" pool with nothing but the catalogue's outliers.</summary>
    public static List<int> LeaningSample(IReadOnlyList<int> ordered, int take, double lean)
    {
        if (ordered.Count <= take)
            return ordered.ToList();

        var picked = new List<int>(take);
        var previous = -1;
        for (var i = 0; i < take; i++)
        {
            var index = Math.Max(previous + 1, (int)(ordered.Count * Math.Pow((double)i / take, 1 + lean)));
            picked.Add(ordered[index]);
            previous = index;
        }

        return picked;
    }

    private static List<int> SpreadByDifficulty(List<RoadmapPoolDeck> decks, RoadmapDefinition settings, int slots)
    {
        if (decks.Count <= slots)
            return decks.Select(d => d.DeckId).ToList();

        var shows = decks.Where(d => d.Family == DifficultyFamily.Shows).ToList();
        var novels = decks.Where(d => d.Family == DifficultyFamily.Novels).ToList();

        // Slots split proportionally so the trim cannot erase the smaller family outright.
        var showsTake = (int)Math.Round((double)slots * shows.Count / decks.Count);
        showsTake = Math.Clamp(showsTake, Math.Max(0, slots - novels.Count), Math.Min(shows.Count, slots));

        var picked = PickWithinFamily(shows, Midpoint(settings.ShowsDifficultyMin, settings.ShowsDifficultyMax), showsTake);
        picked.AddRange(PickWithinFamily(novels, Midpoint(settings.NovelsDifficultyMin, settings.NovelsDifficultyMax), slots - showsTake));
        return picked;
    }

    /// <summary>Keeps the decks nearest the band centre; with no band, an even spread, since a fixed centre would trim away the easy titles beginners need.</summary>
    private static List<int> PickWithinFamily(List<RoadmapPoolDeck> decks, double? centre, int take)
    {
        if (take <= 0)
            return [];
        if (decks.Count <= take)
            return decks.Select(d => d.DeckId).ToList();

        if (centre.HasValue)
            return decks.OrderBy(d => Math.Abs(d.Difficulty - centre.Value)).ThenBy(d => d.DeckId).Take(take).Select(d => d.DeckId).ToList();

        var sorted = decks.OrderBy(d => d.Difficulty).ThenBy(d => d.DeckId).ToList();
        return Enumerable.Range(0, take).Select(i => sorted[(int)((long)i * sorted.Count / take)].DeckId).ToList();
    }

    private static double? Midpoint(double? min, double? max)
    {
        if (min.HasValue && max.HasValue) return (min.Value + max.Value) / 2;
        return min ?? max;
    }
}

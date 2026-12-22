using Jiten.Core.Data;

namespace Jiten.Core.Services;

/// <summary>How well a title fits a reader, and which of their tastes it fits.</summary>
public readonly record struct RoadmapFit(double Taste, int Group);

/// <param name="Labels">Genre and tag keys, from <see cref="RoadmapTaste.GenreKey"/> and <see cref="RoadmapTaste.TagKey"/>.</param>
public readonly record struct RoadmapTasteTitle(int DeckId, MediaType MediaType, IReadOnlyCollection<int> Labels);

/// <summary>How well a title fits what the user reads: vocabulary, genres and tags, and media type together predict it better than any one of them.</summary>
public static class RoadmapTaste
{
    /// <summary>Taste of a title nothing is known about, as good a fit as the average title.</summary>
    public const double Neutral = 0.5;

    /// <summary>Taste of a title the user put on their own list; stops short of 1 so the odds stay finite.</summary>
    public const double Planned = 0.99;

    /// <summary>What a full rank in genres and tags is worth against one in vocabulary.</summary>
    private const double LabelWeight = 1.5;

    /// <summary>What the most read media type is worth against a full rank in vocabulary.</summary>
    private const double MediaTypeWeight = 0.5;

    /// <summary>Titles compared on genres and tags: the closest share of those read. An average of all of them suits none of a reader's separate tastes.</summary>
    private const double ClosestShare = 0.15;

    /// <summary>Two groups of read titles are separate tastes when they are less alike than this share of how alike the looser one is within itself.</summary>
    private const double SeparateBelow = 0.55;

    /// <summary>Read titles compared pair by pair when looking for separate tastes; the rest join the group they are closest to.</summary>
    private const int MaxGrouped = 200;

    /// <summary>Fewest titles a comparison rests on.</summary>
    private const int MinCompared = 3;

    /// <summary>Exponent on the odds per point of the style setting.</summary>
    private const double OddsExponent = 0.4;

    public static int GenreKey(int genre) => -1 - genre;

    public static int TagKey(int tagId) => tagId;

    /// <summary>What a pick's value is multiplied by: 1 for an average fit, above it for the user's kind of title when <paramref name="lean"/> is positive.</summary>
    public static double Weight(double taste, double lean)
    {
        var fit = Math.Clamp(taste, 1 - Planned, Planned);
        return Math.Pow(fit / (1 - fit), lean * OddsExponent);
    }

    /// <summary>Deck id to its rank from 0 (least like what the user reads) to 1 among <paramref name="titles"/>. Empty without a title to compare with.</summary>
    /// <param name="vocabularySimilarity">Similarity of every title to a set of read ones; titles it knows nothing about are absent.</param>
    public static Dictionary<int, double> Score(IReadOnlyList<RoadmapTasteTitle> titles, IReadOnlyList<RoadmapTasteTitle> read,
                                                Func<IReadOnlyCollection<int>, IReadOnlyDictionary<int, float>> vocabularySimilarity)
    {
        if (read.Count == 0 || titles.Count == 0)
            return [];

        var readByType = read.GroupBy(t => t.MediaType).ToDictionary(g => g.Key, g => g.Select(t => t.DeckId).ToList());
        var mostRead = readByType.Values.Max(ids => ids.Count);

        var byAllVocabulary = Ranks(titles, vocabularySimilarity(read.Select(t => t.DeckId).ToList()));
        var byTypeVocabulary = readByType.Where(t => t.Value.Count >= MinCompared)
                                         .ToDictionary(t => t.Key, t => Ranks(titles, vocabularySimilarity(t.Value)));
        var byLabels = Ranks(titles, LabelSimilarity(titles, read));

        var combined = titles.ToDictionary(
            t => t.DeckId,
            t => (float)(byTypeVocabulary.GetValueOrDefault(t.MediaType, byAllVocabulary).GetValueOrDefault(t.DeckId, Neutral)
                         + LabelWeight * byLabels.GetValueOrDefault(t.DeckId, Neutral)
                         + MediaTypeWeight * (readByType.GetValueOrDefault(t.MediaType)?.Count ?? 0) / mostRead));

        return Ranks(titles, combined);
    }

    /// <summary>Scores titles against each taste as if it were a reader of its own; a title takes its best fit.</summary>
    public static Dictionary<int, RoadmapFit> Fit(IReadOnlyList<RoadmapTasteTitle> titles, IReadOnlyList<IReadOnlyList<RoadmapTasteTitle>> tastes,
                                                    Func<IReadOnlyCollection<int>, IReadOnlyDictionary<int, float>> vocabularySimilarity)
    {
        var fits = new Dictionary<int, RoadmapFit>();
        for (var group = 0; group < tastes.Count; group++)
        {
            foreach (var (deckId, taste) in Score(titles, tastes[group], vocabularySimilarity))
            {
                if (!fits.TryGetValue(deckId, out var best) || taste > best.Taste)
                    fits[deckId] = new RoadmapFit(taste, group);
            }
        }

        return fits;
    }

    /// <summary>Splits what a user read into separate tastes, largest first; one group unless they are clearly apart.</summary>
    /// <param name="catalogue">What the rarity of a label is judged on. Must not depend on a plan's filters, or a reader's tastes would change with them.</param>
    /// <param name="vocabularySimilarity">Cosine of two read titles by deck id, 0 when unknown.</param>
    public static List<IReadOnlyList<RoadmapTasteTitle>> Groups(IReadOnlyList<RoadmapTasteTitle> read, IReadOnlyList<RoadmapTasteTitle> catalogue,
                                                                Func<int, int, double> vocabularySimilarity)
    {
        if (read.Count == 0)
            return [];

        var step = Math.Max(1, (int)Math.Ceiling((double)read.Count / MaxGrouped));
        var sampled = read.Where((_, i) => i % step == 0).ToList();
        var labels = new LabelIndex(catalogue, sampled);
        double[] Similarities(RoadmapTasteTitle title)
        {
            var labelCosines = new double[sampled.Count];
            labels.AddCosines(title, labelCosines);
            return sampled.Select((other, i) =>
            {
                var vocabulary = vocabularySimilarity(title.DeckId, other.DeckId);
                var content = title.Labels.Count > 0 && other.Labels.Count > 0 ? (vocabulary + 3 * labelCosines[i]) / 4 : 0.6 * vocabulary;
                return content + (other.MediaType == title.MediaType ? 0.05 : 0);
            }).ToArray();
        }

        var groups = MergeAlike(sampled.Select(Similarities).ToArray())
                     .Select(g => (Sampled: g, Titles: g.Select(i => sampled[i]).ToList()))
                     .ToList();

        foreach (var title in read.Where((_, i) => i % step != 0))
        {
            var similarities = Similarities(title);
            groups.MaxBy(g => g.Sampled.Average(i => similarities[i])).Titles.Add(title);
        }

        return groups.Select(g => g.Titles).OrderByDescending(g => g.Count).ToList<IReadOnlyList<RoadmapTasteTitle>>();
    }

    /// <summary>Joins the most alike groups first, and stops at pairs that are separate tastes. Groups under <see cref="MinCompared"/> always join another.</summary>
    private static List<List<int>> MergeAlike(double[][] similarity)
    {
        var groups = Enumerable.Range(0, similarity.Length).Select(i => new List<int> { i }).ToList();
        var between = similarity.Select(row => row.ToArray()).ToArray();
        var within = new double[similarity.Length];

        double Within(int g) => within[g] / (groups[g].Count * (groups[g].Count - 1) / 2.0);

        while (true)
        {
            var best = (Similarity: double.NegativeInfinity, A: -1, B: -1);
            for (var a = 0; a < groups.Count; a++)
            {
                for (var b = a + 1; b < groups.Count; b++)
                {
                    if (groups[a].Count == 0 || groups[b].Count == 0)
                        continue;
                    var mean = between[a][b] / (groups[a].Count * groups[b].Count);
                    if (mean <= best.Similarity)
                        continue;
                    if (Math.Min(groups[a].Count, groups[b].Count) >= MinCompared && mean < SeparateBelow * Math.Min(Within(a), Within(b)))
                        continue;
                    best = (mean, a, b);
                }
            }

            if (best.A < 0)
                return groups.Where(g => g.Count > 0).ToList();

            within[best.A] += within[best.B] + between[best.A][best.B];
            groups[best.A].AddRange(groups[best.B]);
            groups[best.B].Clear();
            for (var other = 0; other < groups.Count; other++)
            {
                between[best.A][other] += between[best.B][other];
                between[other][best.A] = between[best.A][other];
            }
        }
    }

    private static int Compared(int read) => Math.Min(read, Math.Max(MinCompared, (int)Math.Ceiling(read * ClosestShare)));

    /// <summary>Average cosine to the closest titles read, rare labels counting more. Titles without labels are absent.</summary>
    private static Dictionary<int, float> LabelSimilarity(IReadOnlyList<RoadmapTasteTitle> titles, IReadOnlyList<RoadmapTasteTitle> read)
    {
        var similarity = new Dictionary<int, float>();
        var labelled = read.Where(t => t.Labels.Count > 0).ToList();
        if (labelled.Count == 0)
            return similarity;

        var labels = new LabelIndex(titles, labelled);
        var compared = Compared(labelled.Count);
        var cosines = new double[labelled.Count];

        foreach (var title in titles)
        {
            Array.Clear(cosines);
            if (!labels.AddCosines(title, cosines))
                continue;

            Array.Sort(cosines);
            similarity[title.DeckId] = (float)cosines.AsSpan(cosines.Length - compared).ToArray().Average();
        }

        return similarity;
    }

    private sealed class LabelIndex
    {
        private readonly Dictionary<int, double> _rarity;
        private readonly double _unseenRarity;
        private readonly Dictionary<int, List<(int Position, double Weight)>> _readByLabel = [];

        public LabelIndex(IReadOnlyList<RoadmapTasteTitle> titles, IReadOnlyList<RoadmapTasteTitle> read)
        {
            _unseenRarity = Math.Log(1.0 + titles.Count);
            _rarity = titles.SelectMany(t => t.Labels).CountBy(l => l).ToDictionary(l => l.Key, l => Math.Log((1.0 + titles.Count) / (1.0 + l.Value)));

            for (var i = 0; i < read.Count; i++)
            {
                var norm = Norm(read[i]);
                if (norm <= 0)
                    continue;
                foreach (var label in read[i].Labels)
                {
                    if (!_readByLabel.TryGetValue(label, out var entries))
                        _readByLabel[label] = entries = [];
                    entries.Add((i, Rarity(label) / norm));
                }
            }
        }

        /// <summary>False when the title has no label to compare on.</summary>
        public bool AddCosines(RoadmapTasteTitle title, double[] cosines)
        {
            var norm = Norm(title);
            if (norm <= 0)
                return false;

            foreach (var label in title.Labels)
            {
                if (!_readByLabel.TryGetValue(label, out var entries))
                    continue;
                var weight = Rarity(label) / norm;
                foreach (var entry in entries)
                    cosines[entry.Position] += weight * entry.Weight;
            }

            return true;
        }

        private double Rarity(int label) => _rarity.GetValueOrDefault(label, _unseenRarity);

        private double Norm(RoadmapTasteTitle title) => Math.Sqrt(title.Labels.Sum(l => Rarity(l) * Rarity(l)));
    }

    /// <summary>Rank of each scored title from 0 to 1; equal scores share their middle rank.</summary>
    private static Dictionary<int, double> Ranks(IReadOnlyList<RoadmapTasteTitle> titles, IReadOnlyDictionary<int, float> scores)
    {
        var sorted = titles.Where(t => scores.ContainsKey(t.DeckId))
                           .Select(t => (t.DeckId, Score: scores[t.DeckId]))
                           .OrderBy(t => t.Score)
                           .ToList();
        var ranks = new Dictionary<int, double>(sorted.Count);

        for (var start = 0; start < sorted.Count;)
        {
            var end = start;
            while (end + 1 < sorted.Count && sorted[end + 1].Score.Equals(sorted[start].Score))
                end++;

            var rank = sorted.Count == 1 ? Neutral : (start + end) / 2.0 / (sorted.Count - 1);
            for (var i = start; i <= end; i++)
                ranks[sorted[i].DeckId] = rank;
            start = end + 1;
        }

        return ranks;
    }
}

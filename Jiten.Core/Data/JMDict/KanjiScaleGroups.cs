using System.Collections.Frozen;
using System.Text;

namespace Jiten.Core.Data.JMDict;

public sealed record KanjiScaleGroup(string Name, IReadOnlyList<string> Characters);

/// <summary>The kanji scale lists of the kanji pages and the practice page (Jiten.Web/app/data), copied by scripts/kanji_scales; groups and characters keep the page's order.</summary>
public static class KanjiScaleGroups
{
    public const string FileName = "kanji_scale_groups.tsv";

    public const string Jlpt = "jlpt";
    public const string Kanken = "kanken";
    public const string WaniKani = "wanikani";
    public const string Rtk = "rtk";
    public const string Klc = "klc";
    public const string Tmw = "tmw";

    private static readonly Lazy<FrozenDictionary<string, IReadOnlyList<KanjiScaleGroup>>> Scales = new(Load);

    public static FrozenDictionary<string, IReadOnlyList<KanjiScaleGroup>> All => Scales.Value;

    public static IReadOnlyList<KanjiScaleGroup> Of(string scale) => All.TryGetValue(scale, out var groups) ? groups : [];

    /// <summary>The level a JLPT group names: 5 for N5.</summary>
    public static short JlptLevelOf(KanjiScaleGroup group) => short.Parse(group.Name.AsSpan(1));

    /// <summary>Modern JLPT levels (5 = N5) by kanji; the first group wins, as on the kanji pages.</summary>
    public static Dictionary<string, short> JlptLevels()
    {
        var levels = new Dictionary<string, short>(StringComparer.Ordinal);
        foreach (var group in Of(Jlpt))
        {
            var level = JlptLevelOf(group);
            foreach (var character in group.Characters)
                levels.TryAdd(character, level);
        }

        return levels;
    }

    /// <summary>Position of each kanji's group on a scale, 0 for the first group; the first group wins, as on the kanji pages.</summary>
    public static Dictionary<string, int> GroupIndexes(string scale)
    {
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        var groups = Of(scale);
        for (var i = 0; i < groups.Count; i++)
        {
            foreach (var character in groups[i].Characters)
                indexes.TryAdd(character, i);
        }

        return indexes;
    }

    private static FrozenDictionary<string, IReadOnlyList<KanjiScaleGroup>> Load()
    {
        var path = SharedResources.Resolve(FileName)
                   ?? throw new FileNotFoundException($"{FileName} was not found next to the application or in Shared/resources.");

        var scales = new Dictionary<string, List<KanjiScaleGroup>>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(path, Encoding.UTF8).Skip(1))
        {
            var fields = line.Split('\t');
            if (fields.Length != 3) continue;

            var characters = fields[2].EnumerateRunes().Select(r => r.ToString()).ToList();
            if (!scales.TryGetValue(fields[0], out var groups))
                scales[fields[0]] = groups = [];
            groups.Add(new KanjiScaleGroup(fields[1], characters));
        }

        return scales.ToFrozenDictionary(s => s.Key, s => (IReadOnlyList<KanjiScaleGroup>)s.Value, StringComparer.Ordinal);
    }
}

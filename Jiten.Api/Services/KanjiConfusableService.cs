using System.Collections.Frozen;
using Jiten.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services;

public interface IKanjiConfusableService
{
    /// <summary>Kanji a careless drawing of the given one could turn into, closest first. All of them have stroke data.</summary>
    Task<IReadOnlyList<string>> GetConfusables(string character);

    void Invalidate();
}

public class KanjiConfusableService(IDbContextFactory<JitenDbContext> contextFactory, IMemoryCache memoryCache) : IKanjiConfusableService
{
    public const int MaxConfusables = 4;
    private const int MaxStrokeDifference = 2;
    private const string CacheKey = "kanji-confusables:index";
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);

    /// <summary>Look-alikes whose difference is a stroke length or position, which the component tree cannot show.</summary>
    private static readonly string[][] CuratedGroups =
    [
        ["土", "士"], ["未", "末"], ["千", "干"], ["人", "入"], ["己", "已", "巳"], ["刀", "力"], ["午", "牛"], ["天", "夫"], ["失", "矢"],
        ["日", "曰"], ["玉", "王"]
    ];

    private sealed record KanjiShape(int StrokeCount, int? FrequencyRank, string[] Parts);

    private sealed record ShapeIndex(
        FrozenDictionary<string, KanjiShape> Shapes,
        FrozenDictionary<string, string[]> BySignature,
        FrozenDictionary<string, string[]> ByPart);

    public async Task<IReadOnlyList<string>> GetConfusables(string character)
    {
        var index = await GetIndex();
        if (!index.Shapes.TryGetValue(character, out var target))
            return [];

        var picked = new List<string>();
        foreach (var group in CuratedGroups.Where(g => g.Contains(character)))
            picked.AddRange(group.Where(c => c != character && index.Shapes.ContainsKey(c)));

        var derived = new HashSet<string>();
        if (target.Parts.Length > 0 && index.BySignature.TryGetValue(Signature(target.Parts), out var sameParts))
            derived.UnionWith(sameParts.Where(c => Math.Abs(index.Shapes[c].StrokeCount - target.StrokeCount) <= MaxStrokeDifference));

        if (index.ByPart.TryGetValue(character, out var containing))
            derived.UnionWith(containing.Where(c => IsFewStrokesMore(index.Shapes[c], target)));

        derived.UnionWith(target.Parts.Where(part => index.Shapes.TryGetValue(part, out var shape) && IsFewStrokesMore(target, shape)));

        derived.Remove(character);
        derived.ExceptWith(picked);

        picked.AddRange(derived.Where(c => index.Shapes[c].FrequencyRank != null)
                               .OrderBy(c => Math.Abs(index.Shapes[c].StrokeCount - target.StrokeCount))
                               .ThenBy(c => index.Shapes[c].FrequencyRank)
                               .ThenBy(c => c, StringComparer.Ordinal));

        return picked.Take(MaxConfusables).ToList();
    }

    public void Invalidate() => memoryCache.Remove(CacheKey);

    private static bool IsFewStrokesMore(KanjiShape larger, KanjiShape smaller)
    {
        var difference = larger.StrokeCount - smaller.StrokeCount;
        return difference is >= 1 and <= MaxStrokeDifference;
    }

    private static string Signature(IEnumerable<string> parts) => string.Join('|', parts.Order(StringComparer.Ordinal));

    private async Task<ShapeIndex> GetIndex()
    {
        if (memoryCache.TryGetValue(CacheKey, out ShapeIndex? cached) && cached != null)
            return cached;

        await using var context = await contextFactory.CreateDbContextAsync();

        var kanji = await context.Kanjis.AsNoTracking()
                                 .Where(k => context.KanjiStrokes.Any(s => s.Character == k.Character))
                                 .Select(k => new { k.Character, k.StrokeCount, k.FrequencyRank })
                                 .ToListAsync();

        var topLevel = (await context.KanjiComponents.AsNoTracking()
                                     .Where(c => c.ParentIndex == null)
                                     .OrderBy(c => c.KanjiCharacter).ThenBy(c => c.NodeIndex)
                                     .Select(c => new { c.KanjiCharacter, c.Component, c.Original })
                                     .ToListAsync())
            .ToLookup(c => c.KanjiCharacter);

        var shapes = kanji.ToDictionary(k => k.Character,
                                        k => new KanjiShape(k.StrokeCount, k.FrequencyRank,
                                                            topLevel[k.Character].Select(c => c.Original ?? c.Component).ToArray()));

        var bySignature = shapes.Where(s => s.Value.Parts.Length > 0)
                                .GroupBy(s => Signature(s.Value.Parts), s => s.Key)
                                .Where(g => g.Count() > 1)
                                .ToDictionary(g => g.Key, g => g.ToArray());

        var byPart = shapes.SelectMany(s => s.Value.Parts.Distinct().Select(part => (Part: part, Character: s.Key)))
                           .GroupBy(x => x.Part, x => x.Character)
                           .ToDictionary(g => g.Key, g => g.ToArray());

        var index = new ShapeIndex(shapes.ToFrozenDictionary(), bySignature.ToFrozenDictionary(), byPart.ToFrozenDictionary());
        memoryCache.Set(CacheKey, index, Lifetime);
        return index;
    }
}

using Microsoft.EntityFrameworkCore;

namespace Jiten.Core.Data.JMDict;

public static class KanjiOrderCalculator
{
    /// <summary>Grade, frequency, then strokes; a component is pulled in front of its first user, so a rare one never holds a common kanji back.</summary>
    public static Dictionary<string, int> Compute(IReadOnlyCollection<Kanji> kanji, IEnumerable<KanjiComponent> components)
    {
        var byCharacter = kanji.ToDictionary(k => k.Character);
        var prerequisites = new Dictionary<string, HashSet<string>>();
        foreach (var component in components)
        {
            if (!byCharacter.ContainsKey(component.KanjiCharacter))
                continue;

            foreach (var part in new[] { component.Component, component.Original })
            {
                if (part == null || part == component.KanjiCharacter || !byCharacter.ContainsKey(part))
                    continue;

                if (!prerequisites.TryGetValue(component.KanjiCharacter, out var set))
                    prerequisites[component.KanjiCharacter] = set = [];
                set.Add(part);
            }
        }

        var comparer = Comparer<Kanji>.Create(CompareByDifficulty);
        var order = new Dictionary<string, int>(kanji.Count);
        var visiting = new HashSet<string>();

        foreach (var root in kanji.Order(comparer))
        {
            if (order.ContainsKey(root.Character))
                continue;

            var stack = new Stack<(Kanji Kanji, IEnumerator<Kanji> Pending)>();
            Push(root);
            while (stack.Count > 0)
            {
                var (current, pending) = stack.Peek();
                if (pending.MoveNext())
                {
                    var next = pending.Current;
                    if (!order.ContainsKey(next.Character) && !visiting.Contains(next.Character))
                        Push(next);
                    continue;
                }

                stack.Pop();
                visiting.Remove(current.Character);
                order[current.Character] = order.Count + 1;
            }

            void Push(Kanji k)
            {
                visiting.Add(k.Character);
                var parts = prerequisites.TryGetValue(k.Character, out var set)
                    ? set.Select(c => byCharacter[c]).Order(comparer)
                    : Enumerable.Empty<Kanji>();
                stack.Push((k, parts.GetEnumerator()));
            }
        }

        return order;
    }

    private static int CompareByDifficulty(Kanji a, Kanji b)
    {
        var result = (a.Grade ?? short.MaxValue).CompareTo(b.Grade ?? short.MaxValue);
        if (result == 0)
            result = Rank(a).CompareTo(Rank(b));
        if (result == 0)
            result = a.StrokeCount.CompareTo(b.StrokeCount);
        return result != 0 ? result : string.CompareOrdinal(a.Character, b.Character);

        static int Rank(Kanji k) => k.FrequencyRank is > 0 ? k.FrequencyRank.Value : int.MaxValue;
    }

    public static async Task<int> Run(IDbContextFactory<JitenDbContext> contextFactory)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        var kanji = await context.Kanjis.ToListAsync();
        var components = await context.KanjiComponents.AsNoTracking().ToListAsync();
        var order = Compute(kanji, components);

        foreach (var k in kanji)
            k.ComponentOrder = order[k.Character];

        await context.SaveChangesAsync();
        Console.WriteLine($"Ranked {kanji.Count} kanji by component order.");
        return kanji.Count;
    }
}

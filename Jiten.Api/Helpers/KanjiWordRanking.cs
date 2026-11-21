using Jiten.Core;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Helpers;

public class RankedKanjiWord
{
    public string KanjiCharacter { get; set; } = "";
    public int WordId { get; set; }
    public short ReadingIndex { get; set; }
    public int FrequencyRank { get; set; }
}

public static class KanjiWordRanking
{
    /// <summary>One row per ranked word form that holds one of the kanji; unranked forms (rank 0) are left out.</summary>
    public static IQueryable<RankedKanjiWord> RankedWords(JitenDbContext context, IReadOnlyCollection<string> characters) =>
        context.WordKanjis.AsNoTracking()
               .Where(wk => characters.Contains(wk.KanjiCharacter))
               .Select(wk => new { wk.KanjiCharacter, wk.WordId, wk.ReadingIndex })
               .Distinct()
               .Join(context.WordFormFrequencies.AsNoTracking(),
                     wk => new { wk.WordId, wk.ReadingIndex },
                     wff => new { wff.WordId, wff.ReadingIndex },
                     (wk, wff) => new RankedKanjiWord
                                  {
                                      KanjiCharacter = wk.KanjiCharacter, WordId = wk.WordId, ReadingIndex = wk.ReadingIndex,
                                      FrequencyRank = wff.FrequencyRank
                                  })
               .Where(x => x.FrequencyRank > 0);

    /// <summary>The most frequent word form of each kanji; kanji without a ranked word are absent.</summary>
    public static async Task<Dictionary<string, (int WordId, short ReadingIndex)>> TopWords(JitenDbContext context,
                                                                                             IReadOnlyCollection<string> characters)
    {
        if (characters.Count == 0)
            return [];

        var ranked = RankedWords(context, characters);
        var best = ranked.GroupBy(x => x.KanjiCharacter).Select(g => new { KanjiCharacter = g.Key, FrequencyRank = g.Min(x => x.FrequencyRank) });
        var tops = await ranked.Join(best,
                                     x => new { x.KanjiCharacter, x.FrequencyRank },
                                     b => new { b.KanjiCharacter, b.FrequencyRank },
                                     (x, _) => new { x.KanjiCharacter, x.WordId, x.ReadingIndex })
                               .ToListAsync();

        return tops.GroupBy(t => t.KanjiCharacter)
                   .ToDictionary(g => g.Key, g => g.OrderBy(t => t.WordId).ThenBy(t => t.ReadingIndex).Select(t => (t.WordId, t.ReadingIndex)).First());
    }
}

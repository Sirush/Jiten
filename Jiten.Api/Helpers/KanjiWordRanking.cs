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

public sealed record KanjiCompound(int WordId, short ReadingIndex, string Text, string RubyText);

/// <summary>A frequency rank of 0 means unranked.</summary>
public readonly record struct RankedForm(int WordId, short ReadingIndex, int FrequencyRank);

/// <summary><see cref="TotalWords"/> counts every form of the reading, including those past the kept <see cref="Words"/>.</summary>
public sealed record ReadingWordGroup(string Reading, int TotalWords, RankedForm[] Words);

public static class KanjiWordRanking
{
    private const int MaxCompoundRank = 15_000;

    /// <summary>A rarer word is not worth showing just to cover another reading.</summary>
    private const int MaxReadingSpreadRank = 20_000;

    /// <summary>Past this rank the ranked forms are mostly names and archaisms.</summary>
    private const int MaxCommonWordRank = 50_000;

    private static readonly HashSet<string> UnsuitablePartsOfSpeech =
    [
        "exp", "uk", "arch", "obs", "rare", "vulg", "derog", "X", "unclass", "surname", "place", "given", "name-fem", "name-masc", "person",
        "company", "organization", "product", "work", "char", "fict", "station"
    ];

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

    /// <summary>The word each kanji is taught through: its anchor word, or its most frequent word when it has none.</summary>
    public static async Task<Dictionary<string, (int WordId, short ReadingIndex)>> AnchorOrTopWords(
        JitenDbContext context, IReadOnlyDictionary<string, (int WordId, byte ReadingIndex)> anchors, IReadOnlyCollection<string> characters)
    {
        var tops = await TopWords(context, characters.Where(c => !anchors.ContainsKey(c)).Distinct().ToList());
        return AnchorOrTopWords(anchors, characters, c => tops.TryGetValue(c, out var top) ? top : null);
    }

    /// <inheritdoc cref="AnchorOrTopWords(JitenDbContext, IReadOnlyDictionary{string, ValueTuple{int, byte}}, IReadOnlyCollection{string})"/>
    public static Dictionary<string, (int WordId, short ReadingIndex)> AnchorOrTopWords(
        IReadOnlyDictionary<string, (int WordId, byte ReadingIndex)> anchors, IEnumerable<string> characters,
        Func<string, (int WordId, short ReadingIndex)?> topWord)
    {
        var picks = new Dictionary<string, (int WordId, short ReadingIndex)>();
        foreach (var character in characters)
        {
            if (anchors.TryGetValue(character, out var anchor))
                picks[character] = (anchor.WordId, anchor.ReadingIndex);
            else if (topWord(character) is { } top)
                picks[character] = top;
        }

        return picks;
    }

    /// <summary>Up to <paramref name="count"/> words: the lead, then one frequent word per reading, then the most frequent of the rest.</summary>
    public static List<RankedForm> CommonWords((int WordId, short ReadingIndex)? lead, IReadOnlyList<ReadingWordGroup> groups,
                                               Func<int, bool> isExcluded, int count)
    {
        var picks = new List<RankedForm>(count);
        var taken = new HashSet<int>();

        if (lead is { } first && !isExcluded(first.WordId))
        {
            var rank = groups.SelectMany(g => g.Words).FirstOrDefault(w => w.WordId == first.WordId && w.ReadingIndex == first.ReadingIndex).FrequencyRank;
            picks.Add(new RankedForm(first.WordId, first.ReadingIndex, rank));
            taken.Add(first.WordId);
        }

        bool IsCandidate(RankedForm w, int maxRank) => w.FrequencyRank > 0 && w.FrequencyRank <= maxRank && !isExcluded(w.WordId) && !taken.Contains(w.WordId);

        foreach (var group in groups)
        {
            if (picks.Count >= count)
                break;
            if (group.Words.Where(w => IsCandidate(w, MaxReadingSpreadRank)).Select(w => (RankedForm?)w).FirstOrDefault() is not { } word)
                continue;

            picks.Add(word);
            taken.Add(word.WordId);
        }

        foreach (var word in groups.SelectMany(g => g.Words).OrderBy(w => w.FrequencyRank).ThenBy(w => w.WordId))
        {
            if (picks.Count >= count)
                break;
            if (!IsCandidate(word, MaxCommonWordRank))
                continue;

            picks.Add(word);
            taken.Add(word.WordId);
        }

        return picks;
    }

    /// <summary>お邪魔 and 邪魔 share a key, so a card lists one of them.</summary>
    public static string WithoutHonorificPrefix(string text) => text.Length > 1 && text[0] is 'お' or 'ご' or '御' ? text[1..] : text;

    /// <summary>Each kanji's words grouped by its reading in them, largest group first, in frequency order with unranked last; <paramref name="perReading"/> caps the words kept.</summary>
    public static async Task<Dictionary<string, List<ReadingWordGroup>>> WordsByReading(JitenDbContext context, IReadOnlyCollection<string> characters,
                                                                                       bool includeUnranked, int? perReading = null)
    {
        if (characters.Count == 0)
            return [];

        var query = from r in context.KanjiReadingWords.AsNoTracking()
                    where characters.Contains(r.KanjiCharacter)
                    join f in context.WordFormFrequencies.AsNoTracking()
                        on new { r.WordId, r.ReadingIndex } equals new { f.WordId, f.ReadingIndex } into ranks
                    from f in ranks.DefaultIfEmpty()
                    select new { r.KanjiCharacter, r.Reading, r.WordId, r.ReadingIndex, FrequencyRank = f == null ? 0 : f.FrequencyRank };
        if (!includeUnranked)
            query = query.Where(r => r.FrequencyRank > 0);
        var rows = await query.ToListAsync();

        return rows.GroupBy(r => r.KanjiCharacter)
                   .ToDictionary(g => g.Key,
                                 g => g.GroupBy(r => r.Reading)
                                       .Select(r =>
                                       {
                                           var ordered = r.Select(w => new RankedForm(w.WordId, w.ReadingIndex, w.FrequencyRank))
                                                          .OrderBy(w => w.FrequencyRank > 0 ? w.FrequencyRank : int.MaxValue)
                                                          .ThenBy(w => w.WordId)
                                                          .ThenBy(w => w.ReadingIndex);
                                           return new ReadingWordGroup(r.Key, r.Count(),
                                                                       (perReading is { } cap ? ordered.Take(cap) : ordered).ToArray());
                                       })
                                       .OrderByDescending(r => r.TotalWords)
                                       .ThenBy(r => r.Reading, StringComparer.Ordinal)
                                       .ToList());
    }

    /// <summary>Folds groups whose reading is a sound change of another (いっ into いち, ばたら into はたら) into the base reading's group, in frequency order with unranked last.</summary>
    public static List<ReadingWordGroup> MergeSoundChanges(IReadOnlyList<ReadingWordGroup> groups, IReadOnlyDictionary<string, string> readingBases) =>
        groups.GroupBy(g => readingBases.GetValueOrDefault(g.Reading, g.Reading))
              .Select(g => g.Count() == 1 && g.Key == g.First().Reading
                          ? g.First()
                          : new ReadingWordGroup(g.Key, g.Sum(r => r.TotalWords),
                                                 g.SelectMany(r => r.Words)
                                                  .OrderBy(w => w.FrequencyRank > 0 ? w.FrequencyRank : int.MaxValue)
                                                  .ThenBy(w => w.WordId)
                                                  .ThenBy(w => w.ReadingIndex)
                                                  .ToArray()))
              .OrderByDescending(r => r.TotalWords)
              .ThenBy(r => r.Reading, StringComparer.Ordinal)
              .ToList();

    /// <summary>The most frequent common word holding each kanji next to another kanji, with a reading of its own in it; kanji without one are absent.</summary>
    public static async Task<Dictionary<string, KanjiCompound>> CommonCompounds(JitenDbContext context, IReadOnlyCollection<string> characters)
    {
        if (characters.Count == 0)
            return [];

        var ranked = await RankedWords(context, characters)
                           .Where(r => r.FrequencyRank <= MaxCompoundRank)
                           .Join(context.WordForms.AsNoTracking(),
                                 r => new { r.WordId, r.ReadingIndex },
                                 f => new { f.WordId, f.ReadingIndex },
                                 (r, f) => new { r.KanjiCharacter, r.WordId, r.ReadingIndex, r.FrequencyRank, f.Text, f.RubyText })
                           .ToListAsync();
        var candidates = ranked.Where(c => IsCompound(c.Text, c.KanjiCharacter) && HasOwnReading(c.RubyText, c.KanjiCharacter)).ToList();
        if (candidates.Count == 0)
            return [];

        var wordIds = candidates.Select(c => c.WordId).Distinct().ToList();
        var partsOfSpeech = await context.JMDictWords.AsNoTracking()
                                         .Where(w => wordIds.Contains(w.WordId))
                                         .Select(w => new { w.WordId, w.PartsOfSpeech })
                                         .ToDictionaryAsync(w => w.WordId, w => w.PartsOfSpeech);

        return candidates.Where(c => partsOfSpeech.TryGetValue(c.WordId, out var pos) && !pos.Any(UnsuitablePartsOfSpeech.Contains))
                         .GroupBy(c => c.KanjiCharacter)
                         .ToDictionary(g => g.Key,
                                       g => g.OrderBy(c => c.FrequencyRank).ThenBy(c => c.WordId).ThenBy(c => c.ReadingIndex)
                                             .Select(c => new KanjiCompound(c.WordId, c.ReadingIndex, c.Text, c.RubyText)).First());
    }

    private static bool IsCompound(string text, string character) =>
        text.EnumerateRunes().Any(r => JapaneseTextHelper.IsKanji(r) && r.ToString() != character);

    /// <summary>False for a reading shared with the kanji before it, such as 今日[きょう].</summary>
    private static bool HasOwnReading(string? rubyText, string character)
    {
        var at = rubyText?.IndexOf(character + "[", StringComparison.Ordinal) ?? -1;
        return at == 0 || (at > 0 && !rubyText![..at].EnumerateRunes().TakeLast(1).Any(JapaneseTextHelper.IsKanji));
    }
}

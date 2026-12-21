using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using WanaKanaShaapu;

namespace Jiten.Api.Services;

/// <summary>Everything that decides a kanji deck's kanji; a list deck's characters come from its rows, never from the cache.</summary>
public sealed record KanjiDeckSpec(
    KanjiDeckSource Source,
    KanjiDeckOrder Order,
    short? RangeFrom,
    short? RangeTo,
    bool IncludeRare,
    bool IncludeComponents,
    int MinOccurrences,
    IReadOnlyList<int> MediaDeckIds,
    IReadOnlyList<string> ListCharacters)
{
    public static KanjiDeckSpec Of(UserStudyDeck deck, IReadOnlyList<int> mediaDeckIds, IReadOnlyList<string> listCharacters)
    {
        var source = deck.KanjiSource ?? KanjiDeckSource.All;
        return new KanjiDeckSpec(source, deck.KanjiOrder ?? KanjiDeckResolver.DefaultOrder(source), deck.KanjiRangeFrom, deck.KanjiRangeTo,
                                 deck.KanjiIncludeRare, deck.KanjiIncludeComponents, Math.Max(1, deck.MinOccurrences ?? 1), mediaDeckIds,
                                 listCharacters);
    }

    /// <summary>Every kanji of one media deck's vocabulary, most used first.</summary>
    public static KanjiDeckSpec OfMediaDeck(int deckId)
        => new(KanjiDeckSource.Media, KanjiDeckOrder.Occurrences, RangeFrom: null, RangeTo: null, IncludeRare: false, IncludeComponents: false,
               MinOccurrences: 1, MediaDeckIds: [deckId], ListCharacters: []);
}

/// <param name="Kanji">In teaching order, each added component just before the first kanji that needs it.</param>
/// <param name="ComponentOf">For a kanji from outside the deck's source, the deck kanji it was added for.</param>
public sealed record KanjiCandidates(List<string> Kanji, IReadOnlyDictionary<string, string> ComponentOf);

/// <summary>The list-row fields of one kanji, its meanings without KANJIDIC notes.</summary>
public sealed record KanjiSummary(string Character, IReadOnlyList<string> Meanings, short? Grade, short? JlptLevel, int? FrequencyRank)
{
    private const int MaxRowMeanings = 4;

    public IReadOnlyList<string> RowMeanings => Meanings.Count > MaxRowMeanings ? Meanings.Take(MaxRowMeanings).ToList() : Meanings;

    /// <summary>KANJIDIC grades 1 to 6 are the school years and 8 is secondary school; 9 and 10 are jinmeiyou.</summary>
    public bool IsJouyou => Grade is >= 1 and <= 8;
}

public interface IKanjiDeckResolver
{
    /// <summary>Summaries of those characters that are in the dictionary; a missing key means the character is not a known kanji.</summary>
    Task<Dictionary<string, KanjiSummary>> Describe(IEnumerable<string> characters);

    Task<KanjiDeckSpec> SpecOf(UserStudyDeck deck);

    /// <summary>Specs by study deck id, loading the list rows of all the decks at once.</summary>
    Task<Dictionary<int, KanjiDeckSpec>> SpecsOf(IReadOnlyCollection<UserStudyDeck> decks);

    /// <summary>The deck's kanji in teaching order, the same for every user.</summary>
    Task<IReadOnlyList<string>> GetDeckKanji(KanjiDeckSpec spec);

    Task<IReadOnlyList<string>> GetDeckKanji(UserStudyDeck deck);

    /// <summary>How often each kanji appears in the deck's media; null for every source but media.</summary>
    Task<IReadOnlyDictionary<string, long>?> GetOccurrences(KanjiDeckSpec spec);

    /// <summary>
    /// Kanji the deck still has to teach: those without a kanji card, whatever vocabulary the user knows them through.
    /// A deck that includes components adds them per user: a kanji with a card brings none and is never added as one.
    /// </summary>
    Task<KanjiCandidates> ResolveKanjiCandidates(KanjiDeckSpec spec, IReadOnlySet<string> trackedKanji);

    /// <summary>Every kanji of the deck with the components it teaches or taught: a kanji with a card keeps only its parts that have one too.</summary>
    Task<KanjiCandidates> ResolveKanjiList(KanjiDeckSpec spec, IReadOnlySet<string> trackedKanji);

    /// <summary>Those of <paramref name="characters"/> with a meaning containing the text or, for Japanese text, an on or kun reading containing it as hiragana, okurigana dots ignored.</summary>
    /// <summary>Matches readings or meanings, and the keywords of <paramref name="userId"/> when one is given.</summary>
    Task<List<string>> MatchText(IEnumerable<string> characters, string text, string? userId = null);
}

public class KanjiDeckResolver(JitenDbContext context, UserDbContext userContext, IMemoryCache memoryCache)
    : IKanjiDeckResolver
{
    public const short FirstGrade = 1;
    public const short LastGrade = 6;

    private const string CatalogCacheKey = "kanji-deck:catalog";
    private const string PartsCacheKey = "kanji-deck:parts";
    private static readonly TimeSpan CatalogLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan MediaLifetime = TimeSpan.FromHours(1);

    private sealed record KanjiRow(string Character, int? ComponentOrder, short? Grade, int? FrequencyRank, short? JlptLevel,
                                   short StrokeCount, List<string> Meanings, string[] Readings, bool IsRare, KanjiSummary Summary);

    /// <summary>List rows by study deck id, read once per request: a batch and a due summary each ask for the same specs several times.</summary>
    private readonly Dictionary<int, List<string>> _listCharacters = [];

    public static KanjiDeckOrder DefaultOrder(KanjiDeckSource source)
        => source == KanjiDeckSource.List ? KanjiDeckOrder.ListOrder : KanjiDeckOrder.ComponentOrder;

    public static string? ScaleOf(KanjiDeckSource source) => source switch
    {
        KanjiDeckSource.Jlpt => KanjiScaleGroups.Jlpt,
        KanjiDeckSource.Kanken => KanjiScaleGroups.Kanken,
        KanjiDeckSource.WaniKani => KanjiScaleGroups.WaniKani,
        KanjiDeckSource.Rtk => KanjiScaleGroups.Rtk,
        KanjiDeckSource.Klc => KanjiScaleGroups.Klc,
        KanjiDeckSource.Tmw => KanjiScaleGroups.Tmw,
        _ => null
    };

    public static bool IsRanged(KanjiDeckSource source) => source == KanjiDeckSource.Grade || ScaleOf(source) != null;

    /// <summary>What a range bound names for each group, in the practice page's group order: JLPT levels 5 to 1 (N5 first), grades 1 to 6, and for the other scales the group's position, 1 for the first.</summary>
    public static List<short> GroupValues(KanjiDeckSource source)
    {
        if (source == KanjiDeckSource.Grade)
            return Enumerable.Range(FirstGrade, LastGrade - FirstGrade + 1).Select(g => (short)g).ToList();
        if (source == KanjiDeckSource.Jlpt)
            return KanjiScaleGroups.Of(KanjiScaleGroups.Jlpt).Select(KanjiScaleGroups.JlptLevelOf).ToList();
        return ScaleOf(source) is { } scale
            ? Enumerable.Range(1, KanjiScaleGroups.Of(scale).Count).Select(i => (short)i).ToList()
            : [];
    }

    /// <summary>Indexes of the groups a range covers, as the practice page reads it: from <paramref name="from"/> to <paramref name="to"/>, or <paramref name="from"/> alone when <paramref name="to"/> comes before it.</summary>
    public static List<int> SelectedGroups(KanjiDeckSource source, short? from, short? to)
    {
        var values = GroupValues(source);
        var start = from is { } first ? values.IndexOf(first) : -1;
        if (start < 0)
            return [];
        var end = to is { } last && values.IndexOf(last) is var index && index > start ? index : start;
        return Enumerable.Range(start, end - start + 1).ToList();
    }

    public async Task<KanjiDeckSpec> SpecOf(UserStudyDeck deck) => (await SpecsOf([deck]))[deck.UserStudyDeckId];

    public async Task<Dictionary<int, KanjiDeckSpec>> SpecsOf(IReadOnlyCollection<UserStudyDeck> decks)
    {
        var listIds = decks.Where(d => d.KanjiSource == KanjiDeckSource.List && !_listCharacters.ContainsKey(d.UserStudyDeckId))
                           .Select(d => d.UserStudyDeckId)
                           .ToList();
        if (listIds.Count > 0)
        {
            var rows = (await userContext.UserStudyDeckKanji.AsNoTracking()
                                         .Where(k => listIds.Contains(k.UserStudyDeckId))
                                         .OrderBy(k => k.SortOrder)
                                         .Select(k => new { k.UserStudyDeckId, k.KanjiCharacter })
                                         .ToListAsync())
                       .ToLookup(k => k.UserStudyDeckId, k => k.KanjiCharacter);
            foreach (var id in listIds)
                _listCharacters[id] = rows[id].ToList();
        }

        var specs = new Dictionary<int, KanjiDeckSpec>();
        foreach (var deck in decks)
        {
            specs[deck.UserStudyDeckId] = KanjiDeckSpec.Of(deck,
                                                           deck.KanjiSource == KanjiDeckSource.Media
                                                               ? StudyDeckGroupFilter.ParseIds(deck.KanjiSourceDeckIds) ?? []
                                                               : [],
                                                           deck.KanjiSource == KanjiDeckSource.List
                                                               ? _listCharacters[deck.UserStudyDeckId]
                                                               : []);
        }

        return specs;
    }

    public async Task<IReadOnlyList<string>> GetDeckKanji(UserStudyDeck deck) => await GetDeckKanji(await SpecOf(deck));

    public async Task<IReadOnlyList<string>> GetDeckKanji(KanjiDeckSpec spec)
    {
        if (spec.Source == KanjiDeckSource.List)
            return await Ordered(spec);

        var key = $"kanji-deck:set:{(int)spec.Source}:{(int)spec.Order}:{spec.RangeFrom}:{spec.RangeTo}:{spec.IncludeRare}:{spec.MinOccurrences}:"
                  + string.Join(',', spec.MediaDeckIds.Distinct().Order());
        if (memoryCache.TryGetValue(key, out IReadOnlyList<string>? cached) && cached != null)
            return cached;

        var result = await Ordered(spec);
        memoryCache.Set(key, result, spec.Source == KanjiDeckSource.Media ? MediaLifetime : CatalogLifetime);
        return result;
    }

    public async Task<IReadOnlyDictionary<string, long>?> GetOccurrences(KanjiDeckSpec spec)
        => spec.Source == KanjiDeckSource.Media ? await MediaOccurrences(spec.MediaDeckIds) : null;

    public async Task<KanjiCandidates> ResolveKanjiCandidates(KanjiDeckSpec spec, IReadOnlySet<string> trackedKanji)
    {
        var deckKanji = await GetDeckKanji(spec);
        if (!spec.IncludeComponents)
            return new KanjiCandidates(deckKanji.Where(k => !trackedKanji.Contains(k)).ToList(), new Dictionary<string, string>());

        return await WithComponents(deckKanji, trackedKanji, keepTracked: false);
    }

    public async Task<KanjiCandidates> ResolveKanjiList(KanjiDeckSpec spec, IReadOnlySet<string> trackedKanji)
    {
        var deckKanji = await GetDeckKanji(spec);
        if (!spec.IncludeComponents)
            return new KanjiCandidates(deckKanji.ToList(), new Dictionary<string, string>());

        return await WithComponents(deckKanji, trackedKanji, keepTracked: true);
    }

    private async Task<KanjiCandidates> WithComponents(IReadOnlyList<string> deckKanji, IReadOnlySet<string> trackedKanji, bool keepTracked)
    {
        var catalog = await GetCatalog();
        var parts = await GetParts();
        var inDeck = deckKanji.ToHashSet(StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var walkedThrough = new HashSet<string>(StringComparer.Ordinal);
        var walkedThroughForTracked = new HashSet<string>(StringComparer.Ordinal);
        var kanji = new List<string>(deckKanji.Count);
        var componentOf = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var character in deckKanji)
        {
            if (keepTracked || !trackedKanji.Contains(character))
                Place(character, character);
        }

        return new KanjiCandidates(kanji, componentOf);

        void Place(string character, string neededBy)
        {
            if (!placed.Add(character))
                return;

            PlaceParts(character, neededBy, trackedOnly: trackedKanji.Contains(character));

            kanji.Add(character);
            if (!inDeck.Contains(character))
                componentOf[character] = neededBy;
        }

        void PlaceParts(string character, string neededBy, bool trackedOnly)
        {
            if (!parts.TryGetValue(character, out var direct))
                return;

            foreach (var part in direct)
            {
                var hasCard = trackedKanji.Contains(part);
                if (hasCard && !keepTracked)
                    continue;

                if (inDeck.Contains(part) || IsTaughtAsComponent(catalog[part]))
                {
                    if (hasCard || !trackedOnly)
                        Place(part, neededBy);
                }
                else if ((trackedOnly ? walkedThroughForTracked : walkedThrough).Add(part))
                    PlaceParts(part, neededBy, trackedOnly);
            }
        }
    }

    public async Task<List<string>> MatchText(IEnumerable<string> characters, string text, string? userId = null)
    {
        var catalog = await GetCatalog();
        var japanese = WanaKana.IsJapanese(text);
        var hiragana = japanese ? JapaneseTextHelper.ToHiraganaKeepingSmallKana(text) : text;

        var lowered = text.ToLower();
        HashSet<string> keyworded = userId == null
            ? []
            : (await userContext.UserKanjiNotes.AsNoTracking()
                                .Where(n => n.UserId == userId && n.Keyword != null && n.Keyword.ToLower().Contains(lowered))
                                .Select(n => n.KanjiCharacter)
                                .ToListAsync()).ToHashSet();

        return characters.Where(character => keyworded.Contains(character)
                                             || catalog.TryGetValue(character, out var row)
                                             && (japanese
                                                     ? row.Readings.Any(r => r.Contains(hiragana, StringComparison.Ordinal))
                                                     : row.Meanings.Any(m => m.Contains(text, StringComparison.OrdinalIgnoreCase))))
                         .ToList();
    }

    private async Task<IReadOnlyList<string>> Ordered(KanjiDeckSpec spec)
    {
        var catalog = await GetCatalog();
        Dictionary<string, long>? occurrences = null;
        Dictionary<string, int>? listPosition = null;
        Dictionary<string, int>? sequence = null;
        IEnumerable<KanjiRow> rows;

        switch (spec.Source)
        {
            case KanjiDeckSource.Jouyou:
                rows = catalog.Values.Where(k => k.Summary.IsJouyou);
                break;
            case KanjiDeckSource.Grade:
            {
                var values = GroupValues(spec.Source);
                var grades = SelectedGroups(spec.Source, spec.RangeFrom, spec.RangeTo).Select(i => values[i]).ToHashSet();
                rows = catalog.Values.Where(k => k.Grade is { } grade && grades.Contains(grade));
                break;
            }
            case var source when ScaleOf(source) is { } scale:
            {
                var groups = KanjiScaleGroups.Of(scale);
                sequence = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var index in SelectedGroups(source, spec.RangeFrom, spec.RangeTo))
                foreach (var character in groups[index].Characters)
                    sequence.TryAdd(character, sequence.Count);
                rows = sequence.Keys.Where(catalog.ContainsKey).Select(k => catalog[k]);
                break;
            }
            case KanjiDeckSource.Media:
                occurrences = await MediaOccurrences(spec.MediaDeckIds);
                rows = occurrences.Where(o => o.Value >= spec.MinOccurrences && catalog.ContainsKey(o.Key)).Select(o => catalog[o.Key]);
                break;
            case KanjiDeckSource.List:
                listPosition = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var character in spec.ListCharacters)
                    listPosition.TryAdd(character, listPosition.Count);
                rows = listPosition.Keys.Where(catalog.ContainsKey).Select(k => catalog[k]);
                break;
            default:
                rows = spec.IncludeRare ? catalog.Values : catalog.Values.Where(k => !k.IsRare);
                break;
        }

        var ordered = spec.Order switch
        {
            KanjiDeckOrder.Grade => rows.OrderBy(k => k.Grade ?? short.MaxValue),
            KanjiDeckOrder.FrequencyRank => rows.OrderBy(k => k.FrequencyRank ?? int.MaxValue),
            KanjiDeckOrder.Jlpt => rows.OrderByDescending(k => k.JlptLevel ?? 0),
            KanjiDeckOrder.ListOrder when listPosition != null => rows.OrderBy(k => listPosition[k.Character]),
            KanjiDeckOrder.Occurrences when occurrences != null => rows.OrderByDescending(k => occurrences[k.Character]),
            KanjiDeckOrder.Curriculum when sequence != null => rows.OrderBy(k => sequence[k.Character]),
            KanjiDeckOrder.StrokeCount => rows.OrderBy(k => k.StrokeCount > 0 ? k.StrokeCount : short.MaxValue),
            _ => rows.OrderBy(_ => 0)
        };

        return ordered.ThenBy(k => k.ComponentOrder ?? int.MaxValue)
                      .ThenBy(k => k.Character, StringComparer.Ordinal)
                      .Select(k => k.Character)
                      .ToList();
    }

    public async Task<Dictionary<string, KanjiSummary>> Describe(IEnumerable<string> characters)
    {
        var catalog = await GetCatalog();
        var summaries = new Dictionary<string, KanjiSummary>(StringComparer.Ordinal);
        foreach (var character in characters)
        {
            if (catalog.TryGetValue(character, out var row))
                summaries.TryAdd(character, row.Summary);
        }

        return summaries;
    }

    private async Task<Dictionary<string, KanjiRow>> GetCatalog()
    {
        if (memoryCache.TryGetValue(CatalogCacheKey, out Dictionary<string, KanjiRow>? cached) && cached != null)
            return cached;

        var rows = await context.Kanjis.AsNoTracking()
                                .Select(k => new
                                             {
                                                 k.Character, k.ComponentOrder, k.Grade, k.FrequencyRank, k.JlptLevel, k.StrokeCount, k.Meanings,
                                                 k.OnReadings, k.KunReadings, InWord = context.WordKanjis.Any(w => w.KanjiCharacter == k.Character)
                                             })
                                .ToListAsync();
        var listed = KanjiScaleGroups.All.Values.SelectMany(groups => groups).SelectMany(g => g.Characters).ToHashSet(StringComparer.Ordinal);
        var catalog = rows.ToDictionary(k => k.Character,
                                        k => new KanjiRow(k.Character, k.ComponentOrder, k.Grade, k.FrequencyRank, k.JlptLevel, k.StrokeCount,
                                                          k.Meanings, k.OnReadings.Concat(k.KunReadings).Select(SearchableReading).ToArray(),
                                                          IsRare(k.Grade, k.JlptLevel, k.FrequencyRank, k.InWord || listed.Contains(k.Character)),
                                                          new KanjiSummary(k.Character, KanjiMeanings.WithoutNotes(k.Meanings), k.Grade, k.JlptLevel,
                                                                           k.FrequencyRank is > 0 ? k.FrequencyRank : null)),
                                        StringComparer.Ordinal);
        memoryCache.Set(CatalogCacheKey, catalog, CatalogLifetime);
        return catalog;
    }

    /// <summary>A frequency rank alone is not enough: Chinese text quoted in media ranks characters that no Japanese word or study list uses.</summary>
    private static bool IsRare(short? grade, short? jlptLevel, int? frequencyRank, bool inWordOrList)
        => grade == null && jlptLevel == null && (frequencyRank == null || !inWordOrList);

    /// <summary>A grade or a JLPT level marks a kanji in real use; radical shapes and obscure phonetic parts have neither.</summary>
    private static bool IsTaughtAsComponent(KanjiRow part) => part.Grade != null || part.JlptLevel != null;

    /// <summary>Direct parts of each kanji that are kanji themselves, a variant shape resolved to its full form (亻 to 人), easiest first.</summary>
    private async Task<Dictionary<string, string[]>> GetParts()
    {
        if (memoryCache.TryGetValue(PartsCacheKey, out Dictionary<string, string[]>? cached) && cached != null)
            return cached;

        var catalog = await GetCatalog();
        var rows = await context.KanjiComponents.AsNoTracking()
                                .Where(c => c.ParentIndex == null)
                                .Select(c => new { c.KanjiCharacter, c.Component, c.Original })
                                .ToListAsync();

        var parts = rows.Where(r => catalog.ContainsKey(r.KanjiCharacter))
                        .Select(r => (r.KanjiCharacter,
                                      Part: r.Original != null && catalog.ContainsKey(r.Original) ? r.Original
                                          : catalog.ContainsKey(r.Component) ? r.Component
                                          : null))
                        .Where(r => r.Part != null && r.Part != r.KanjiCharacter)
                        .GroupBy(r => r.KanjiCharacter, r => r.Part!, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key,
                                      g => g.Distinct(StringComparer.Ordinal)
                                            .OrderBy(p => catalog[p].ComponentOrder ?? int.MaxValue)
                                            .ThenBy(p => p, StringComparer.Ordinal)
                                            .ToArray(),
                                      StringComparer.Ordinal);
        memoryCache.Set(PartsCacheKey, parts, CatalogLifetime);
        return parts;
    }

    private static string SearchableReading(string reading) => JapaneseTextHelper.ToHiraganaKeepingSmallKana(reading.Replace(".", "").Replace("-", ""));

    private async Task<Dictionary<string, long>> MediaOccurrences(IReadOnlyList<int> deckIds)
    {
        var ids = deckIds.Distinct().Order().ToList();
        var key = "kanji-deck:media:" + string.Join(',', ids);
        if (memoryCache.TryGetValue(key, out Dictionary<string, long>? cached) && cached != null)
            return cached;

        var words = from dw in context.DeckWords.AsNoTracking()
                    where ids.Contains(dw.DeckId)
                    group dw.Occurrences by new { dw.WordId, dw.ReadingIndex }
                    into g
                    select new { g.Key.WordId, g.Key.ReadingIndex, Occurrences = g.Sum(o => (long)o) };
        var wordKanji = (from w in words
                         join wk in context.WordKanjis.AsNoTracking()
                             on new { w.WordId, ReadingIndex = (short)w.ReadingIndex } equals new { wk.WordId, wk.ReadingIndex }
                         select new { w.WordId, w.ReadingIndex, wk.KanjiCharacter, w.Occurrences }).Distinct();
        var rows = await (from wk in wordKanji
                          group wk.Occurrences by wk.KanjiCharacter
                          into g
                          select new { Character = g.Key, Occurrences = g.Sum() })
                         .ToListAsync();

        var result = rows.ToDictionary(r => r.Character, r => r.Occurrences, StringComparer.Ordinal);
        memoryCache.Set(key, result, MediaLifetime);
        return result;
    }
}

using System.Collections.Frozen;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services;

[Flags]
public enum KanjiCardSections
{
    None = 0,
    Components = 1,

    /// <summary>The known words, and the anchor word that stands in for them when none is known.</summary>
    KnownWords = 2,
    All = Components | KnownWords
}

public interface IKanjiCardContentService
{
    /// <summary>The back of a kanji card for the current user. Characters missing from the kanji dictionary are left out; a section outside <paramref name="sections"/> comes back empty.</summary>
    Task<Dictionary<string, KanjiCardContentDto>> GetContent(IReadOnlyCollection<string> characters,
                                                             KanjiCardSections sections = KanjiCardSections.All);
}

public class KanjiCardContentService(
    JitenDbContext context,
    IKanjiKnowledgeService kanjiKnowledge,
    IKanjiDeckResolver kanjiDeckResolver,
    ICurrentUserService currentUser,
    IMemoryCache memoryCache)
    : IKanjiCardContentService
{
    public const int MaxKnownWordsPerReading = 5;
    public const int MaxCommonWords = 3;

    /// <summary>Headroom for the words dropped as an honorific twin of one already listed.</summary>
    private const int DuplicateHeadroom = 2;

    private static readonly TimeSpan EntryLifetime = TimeSpan.FromHours(6);

    private static string EntryCacheKey(string character) => $"kanji-card-content:{character}";

    public static KanjiCardSections SectionsFor(KanjiCardLayoutDto? layout) =>
        layout == null
            ? KanjiCardSections.All
            : (layout.ShowComponents ? KanjiCardSections.Components : KanjiCardSections.None) |
              (layout.ShowKnownWords ? KanjiCardSections.KnownWords : KanjiCardSections.None);

    /// <summary>Every reading group keeps all its words: the card counts and picks the known ones per user.</summary>
    private sealed record KanjiEntry(
        string Character,
        List<string> Meanings,
        List<string> OnReadings,
        List<string> KunReadings,
        short StrokeCount,
        short? Grade,
        short? JlptLevel,
        List<KanjiComponentDto> Components,
        KanjiNestedRadicalDto? NestedRadical,
        List<ReadingWordGroup> ReadingWords,
        (int WordId, short ReadingIndex)? TopWord);

    public async Task<Dictionary<string, KanjiCardContentDto>> GetContent(IReadOnlyCollection<string> characters,
                                                                          KanjiCardSections sections = KanjiCardSections.All)
    {
        var entries = await GetEntries(characters.Distinct().ToList());
        if (entries.Count == 0)
            return [];

        var userId = currentUser.UserId;
        var withComponents = sections.HasFlag(KanjiCardSections.Components);
        var known = withComponents && userId != null ? await kanjiKnowledge.GetKnownKanji(userId) : FrozenSet<string>.Empty;
        var (knownWords, commonWords) = sections.HasFlag(KanjiCardSections.KnownWords) ? await LoadWords(userId, entries) : NoWords();

        return entries.ToDictionary(e => e.Character, e => new KanjiCardContentDto
                                                         {
                                                             Character = e.Character, Meanings = [..e.Meanings], OnReadings = [..e.OnReadings],
                                                             KunReadings = [..e.KunReadings], StrokeCount = e.StrokeCount, Grade = e.Grade,
                                                             JlptLevel = e.JlptLevel,
                                                             Components = withComponents
                                                                 ? e.Components.Select(p => new KanjiCardComponentDto
                                                                                            {
                                                                                                Character = p.Character, Original = p.Original,
                                                                                                LinkCharacter = p.LinkCharacter, Meaning = p.Meaning,
                                                                                                IsRadical = p.IsRadical, IsPhonetic = p.IsPhonetic,
                                                                                                Known = p.LinkCharacter != null && known.Contains(p.LinkCharacter)
                                                                                            })
                                                                            .ToList()
                                                                 : [],
                                                             NestedRadical = withComponents ? e.NestedRadical : null,
                                                             KnownWords = knownWords.GetValueOrDefault(e.Character) ?? [],
                                                             CommonWords = commonWords.GetValueOrDefault(e.Character) ?? []
                                                         });
    }

    private async Task<List<KanjiEntry>> GetEntries(List<string> characters)
    {
        var entries = new List<KanjiEntry>(characters.Count);
        var missing = new List<string>();
        foreach (var character in characters)
        {
            if (memoryCache.TryGetValue(EntryCacheKey(character), out KanjiEntry? cached) && cached != null)
                entries.Add(cached);
            else
                missing.Add(character);
        }

        if (missing.Count == 0)
            return entries;

        var kanji = await context.Kanjis.AsNoTracking()
                                 .Where(k => missing.Contains(k.Character))
                                 .Select(k => new { k.Character, k.Meanings, k.OnReadings, k.KunReadings, k.StrokeCount, k.Grade, k.JlptLevel })
                                 .ToListAsync();
        if (kanji.Count == 0)
            return entries;

        var found = kanji.Select(k => k.Character).ToList();
        var components = await KanjiComponentLoader.LoadAsync(context, kanjiDeckResolver, found);
        var readingWords = await KanjiWordRanking.WordsByReading(context, found, includeUnranked: true);
        var topWords = await KanjiWordRanking.TopWords(context, found);

        foreach (var k in kanji)
        {
            var (parts, nestedRadical) = components.TryGetValue(k.Character, out var loaded) ? loaded : ([], null);
            var groups = KanjiWordRanking.MergeSoundChanges(readingWords.GetValueOrDefault(k.Character) ?? [],
                                                            KanjiReadingDecomposer.ReadingBases(k.OnReadings, k.KunReadings));
            var entry = new KanjiEntry(k.Character, KanjiMeanings.WithoutNotes(k.Meanings), k.OnReadings, k.KunReadings, k.StrokeCount, k.Grade,
                                       k.JlptLevel, parts, nestedRadical, groups,
                                       topWords.TryGetValue(k.Character, out var top) ? top : null);
            memoryCache.Set(EntryCacheKey(k.Character), entry, EntryLifetime);
            entries.Add(entry);
        }

        return entries;
    }

    private async Task<(Dictionary<string, List<KanjiReadingWordsDto>> Known, Dictionary<string, List<WordSummaryDto>> Common)> LoadWords(
        string? userId, List<KanjiEntry> entries)
    {
        HashSet<(int WordId, byte ReadingIndex)> learned = userId == null ? [] : await LearnedForms(entries);
        var learnedWordIds = learned.Select(f => f.WordId).ToHashSet();

        var knownGroups = new Dictionary<string, List<(string Reading, int Total, List<RankedForm> Kept)>>();
        foreach (var entry in entries)
        {
            var groups = entry.ReadingWords
                              .Select(r =>
                              {
                                  var hits = r.Words.Where(w => learned.Contains((w.WordId, (byte)w.ReadingIndex)))
                                              .DistinctBy(w => w.WordId)
                                              .ToList();
                                  return (r.Reading, Total: hits.Count, Kept: hits.Take(MaxKnownWordsPerReading * DuplicateHeadroom).ToList());
                              })
                              .Where(g => g.Total > 0)
                              .OrderByDescending(g => g.Total)
                              .ThenBy(g => g.Reading, StringComparer.Ordinal)
                              .ToList();
            if (groups.Count > 0)
                knownGroups[entry.Character] = groups;
        }

        var anchors = await kanjiKnowledge.GetAnchorWordsByKanji();
        var commonPicks = entries.ToDictionary(e => e.Character, e =>
        {
            (int WordId, short ReadingIndex)? lead = anchors.TryGetValue(e.Character, out var anchor) ? (anchor.WordId, anchor.ReadingIndex) : e.TopWord;
            return KanjiWordRanking.CommonWords(lead, e.ReadingWords, learnedWordIds.Contains, MaxCommonWords * DuplicateHeadroom);
        });

        var wordIds = knownGroups.Values.SelectMany(g => g).SelectMany(g => g.Kept).Select(w => w.WordId)
                                 .Concat(commonPicks.Values.SelectMany(p => p).Select(w => w.WordId))
                                 .Distinct()
                                 .ToList();
        if (wordIds.Count == 0)
            return NoWords();

        var forms = await WordFormHelper.LoadWordForms(context, wordIds);
        var glosses = await WordFormHelper.LoadFirstGlosses(context, wordIds);

        var known = new Dictionary<string, List<KanjiReadingWordsDto>>();
        var common = new Dictionary<string, List<WordSummaryDto>>();
        foreach (var entry in entries)
        {
            var listed = new HashSet<string>();
            bool IsFirstListing(RankedForm w) =>
                listed.Add(forms.TryGetValue((w.WordId, w.ReadingIndex), out var form) ? KanjiWordRanking.WithoutHonorificPrefix(form.Text) : $"#{w.WordId}");

            if (knownGroups.TryGetValue(entry.Character, out var groups))
                known[entry.Character] = groups.Select(r => new KanjiReadingWordsDto
                                                            {
                                                                Reading = r.Reading, TotalWords = r.Total,
                                                                Words = r.Kept.Where(IsFirstListing).Take(MaxKnownWordsPerReading)
                                                                         .Select(w => ToSummary((w.WordId, w.ReadingIndex), w.FrequencyRank, forms, glosses))
                                                                         .ToList()
                                                            })
                                               .ToList();

            var words = commonPicks[entry.Character].Where(w => forms.ContainsKey((w.WordId, w.ReadingIndex))).Where(IsFirstListing).Take(MaxCommonWords)
                                                    .Select(w => ToSummary((w.WordId, w.ReadingIndex), w.FrequencyRank, forms, glosses))
                                                    .ToList();
            if (words.Count > 0)
                common[entry.Character] = words;
        }

        return (known, common);
    }

    private async Task<HashSet<(int WordId, byte ReadingIndex)>> LearnedForms(List<KanjiEntry> entries)
    {
        var forms = entries.SelectMany(e => e.ReadingWords).SelectMany(r => r.Words).Select(w => (w.WordId, (byte)w.ReadingIndex));
        var states = await currentUser.GetKnownWordsState(forms);
        return states.Where(s => s.Value.Any(KnownWordRules.IsLearned)).Select(s => s.Key).ToHashSet();
    }

    private static (Dictionary<string, List<KanjiReadingWordsDto>> Known, Dictionary<string, List<WordSummaryDto>> Common) NoWords() => (new(), new());

    private static WordSummaryDto ToSummary((int WordId, short ReadingIndex) key, int frequencyRank,
                                            IReadOnlyDictionary<(int, short), JmDictWordForm> forms,
                                            IReadOnlyDictionary<int, string?> glosses)
    {
        var form = forms.GetValueOrDefault(key);
        return new WordSummaryDto
               {
                   WordId = key.WordId, ReadingIndex = (byte)key.ReadingIndex, Reading = form?.Text ?? "", ReadingFurigana = form?.RubyText ?? "",
                   MainDefinition = glosses.GetValueOrDefault(key.WordId), FrequencyRank = frequencyRank > 0 ? frequencyRank : null
               };
    }
}

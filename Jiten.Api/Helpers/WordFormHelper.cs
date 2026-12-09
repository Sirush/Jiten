using System.Text.Json;
using Jiten.Api.Dtos;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Helpers;

/// <summary>A card that a Mastered sibling covers, paired with the sibling that covers it.</summary>
public record RedundantFormPair(byte ReadingIndex, byte CoveringReadingIndex);

/// <summary>
/// The candidates an import must not insert, each mapped to the form covering it, and how many of them carried
/// history worth archiving.
/// </summary>
public record RedundantImportResult(Dictionary<FsrsCard, byte> Covering, int Archived)
{
    public int Count => Covering.Count;

    public bool Contains(FsrsCard card) => Covering.ContainsKey(card);
}

public static class FrequencyRankSources
{
    public const string Global = "global";
    public const string MediaType = "mediaType";
    public const string List = "list";
}

/// <summary>One form's frequency inside the caller's chosen source.</summary>
public readonly record struct ScopedFrequency(JmDictWordFormFrequency? Frequency, int Rank, string? Source, bool IsFallback);

public sealed class ScopedFormFrequencies
{
    public ScopedFormFrequencies(FrequencyScope scope,
                                 Dictionary<(int, short), JmDictWordFormFrequency> global,
                                 Dictionary<(int, short), JmDictWordFormFrequency>? byType,
                                 IReadOnlyDictionary<long, int>? listRanks)
    {
        Scope = scope;
        Global = global;
        _byType = byType;
        _listRanks = listRanks;
    }

    private readonly Dictionary<(int, short), JmDictWordFormFrequency>? _byType;
    private readonly IReadOnlyDictionary<long, int>? _listRanks;

    public FrequencyScope Scope { get; }

    public Dictionary<(int, short), JmDictWordFormFrequency> Global { get; }

    /// <summary>A media-type scope falls back to the global rank and flags it; a list scope does not, and words outside the list rank 0.</summary>
    public ScopedFrequency Resolve(int wordId, short readingIndex)
    {
        var global = Global.GetValueOrDefault((wordId, readingIndex));

        if (_byType != null)
        {
            var scoped = _byType.GetValueOrDefault((wordId, readingIndex));
            return scoped != null
                ? new ScopedFrequency(scoped, scoped.FrequencyRank, FrequencyRankSources.MediaType, false)
                : new ScopedFrequency(global, global?.FrequencyRank ?? 0, FrequencyRankSources.Global, true);
        }

        if (_listRanks != null)
        {
            _listRanks.TryGetValue(WordFormHelper.EncodeWordKey(wordId, readingIndex), out var rank);
            return new ScopedFrequency(global, rank, FrequencyRankSources.List, false);
        }

        return new ScopedFrequency(global, global?.FrequencyRank ?? 0, null, false);
    }

    public int Rank(int wordId, short readingIndex) => Resolve(wordId, readingIndex).Rank;
}

/// <summary>Everything needed to render a (WordId, ReadingIndex) pair in a list.</summary>
public record WordPresentation(
    Dictionary<(int, short), JmDictWordForm> Forms,
    Dictionary<(int, short), JmDictWordFormFrequency> Frequencies,
    Dictionary<int, string?> Definitions,
    ScopedFormFrequencies? Scoped = null)
{
    public string FormText(int wordId, byte readingIndex)
    {
        var form = Forms.GetValueOrDefault((wordId, (short)readingIndex));
        return form?.RubyText ?? form?.Text ?? "";
    }

    public string? Definition(int wordId) => Definitions.GetValueOrDefault(wordId);

    public int FrequencyRank(int wordId, byte readingIndex)
        => Scoped != null
            ? Scoped.Rank(wordId, (short)readingIndex)
            : Frequencies.GetValueOrDefault((wordId, (short)readingIndex))?.FrequencyRank ?? 0;
}

public static class WordFormHelper
{
    /// <summary>
    /// The one redundancy gate every importer goes through. Picks the cards a sibling form in the same collection
    /// dominates (a kanji form the card is a kana-degradation of, or a script variant), archives the history the
    /// file carried for them so skipping them does not destroy it, and returns them paired with the covering form
    /// so the caller can drop them from its own lists. Does not save.
    /// </summary>
    /// <param name="candidates">Only the cards the import would insert: a form that is already live is never gated.</param>
    /// <param name="liveCountsAfterImport">Review count each live card will hold once the import has written to it, for the cards it rewrites; the others are counted from their stored logs.</param>
    public static async Task<RedundantImportResult> ArchiveRedundantImportCards(
        UserDbContext userContext, IWordFormSiblingCache cache, string userId,
        IReadOnlyList<FsrsCard> candidates, HashSet<(int WordId, byte ReadingIndex)> collectionKeys,
        Func<FsrsCard, IReadOnlyList<PackedReview>> historyOf, FsrsScheduler? scheduler = null,
        IReadOnlyDictionary<(int WordId, byte ReadingIndex), int>? liveCountsAfterImport = null)
    {
        var historyCounts = await LoadCollectionHistoryCounts(userContext, userId, candidates, historyOf, liveCountsAfterImport);
        var redundant = FindRedundantImportCards(cache, candidates, GroupCardKeysByWord(collectionKeys), historyCounts);
        if (redundant.Count == 0)
            return new RedundantImportResult(redundant, 0);

        var entries = new List<(FsrsCard Card, IReadOnlyList<PackedReview> Reviews)>();
        var replay = scheduler ?? await FsrsSettingsHelper.CreateSchedulerAsync(userContext, userId, CardType.Word, enableFuzzing: false);
        foreach (var card in redundant.Keys)
        {
            var reviews = historyOf(card);
            if (reviews.Count == 0)
                continue;

            var logs = ToLogs(reviews);

            if (card.LastReview == null)
                FsrsReplay.Recompute(card, logs, replay, replay);
            else
                card.Lapses = FsrsReplay.CountLapses(logs, replay);

            entries.Add((card, reviews));
        }

        var archived = await CardArchiveService.ArchiveUninsertedCardsAsync(
            userContext, userId, entries, CardArchiveReason.KanaRedundancy,
            c => redundant.TryGetValue(c, out var ri) ? ri : null);

        return new RedundantImportResult(redundant, archived);
    }

    private static List<FsrsReviewLog> ToLogs(IReadOnlyList<PackedReview> reviews)
        => reviews.Select(r => new FsrsReviewLog
                               {
                                   Rating = r.Rating, ReviewDateTime = r.ReviewDateTime, ReviewDuration = r.ReviewDuration
                               })
                  .ToList();

    /// <summary>
    /// Review count of every form in the import's collection: incoming history for candidates, and for the
    /// caller's live cards on the same words the count the import leaves them with.
    /// </summary>
    private static async Task<Dictionary<(int WordId, byte ReadingIndex), int>> LoadCollectionHistoryCounts(
        UserDbContext userContext, string userId, IReadOnlyList<FsrsCard> candidates,
        Func<FsrsCard, IReadOnlyList<PackedReview>> historyOf,
        IReadOnlyDictionary<(int WordId, byte ReadingIndex), int>? liveCountsAfterImport)
    {
        var counts = new Dictionary<(int WordId, byte ReadingIndex), int>();
        if (candidates.Count == 0)
            return counts;

        var wordIds = candidates.Select(c => c.RequireWordId()).Distinct().ToList();
        var live = await userContext.WordCards
                                    .AsNoTracking()
                                    .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value))
                                    .Select(c => new { c.CardId, WordId = c.WordId!.Value, c.ReadingIndex })
                                    .ToListAsync();
        var liveCounts = await LoadReviewCounts(userContext, live.Select(c => c.CardId).ToList());
        foreach (var c in live)
            counts[(c.WordId, c.ReadingIndex)] = liveCountsAfterImport != null
                                                 && liveCountsAfterImport.TryGetValue((c.WordId, c.ReadingIndex), out var afterImport)
                ? afterImport
                : liveCounts.GetValueOrDefault(c.CardId);

        foreach (var card in candidates)
        {
            var key = card.WordKey();
            counts[key] = Math.Max(counts.GetValueOrDefault(key), historyOf(card).Count);
        }

        return counts;
    }

    /// <summary>
    /// The dominating sibling present in <paramref name="cardKeysByWord"/> that makes this form redundant, or
    /// null if none is. A sibling with fewer reviews than the form never covers it: the studied form wins.
    /// </summary>
    private static byte? FindCoveringIndex(
        IWordFormSiblingCache cache, int wordId, byte readingIndex,
        Dictionary<int, List<byte>> cardKeysByWord,
        Dictionary<(int WordId, byte ReadingIndex), int> historyCounts,
        HashSet<(int WordId, byte ReadingIndex)>? excluded = null)
    {
        var dominators = cache.GetKanjiIndexesForKana(wordId, readingIndex);
        if (dominators == null)
            return null;
        if (!cardKeysByWord.TryGetValue(wordId, out var siblings))
            return null;

        var ownHistory = historyCounts.GetValueOrDefault((wordId, readingIndex));

        byte? covering = null;
        foreach (var ri in siblings)
        {
            if (!dominators.Contains(ri) || excluded?.Contains((wordId, ri)) == true)
                continue;
            if (historyCounts.GetValueOrDefault((wordId, ri)) < ownHistory)
                continue;
            if (covering == null || ri < covering)
                covering = ri;
        }

        return covering;
    }

    /// <summary>
    /// The cards an import must not insert because a sibling form in the same collection dominates them, each
    /// paired with that sibling
    /// </summary>
    private static Dictionary<FsrsCard, byte> FindRedundantImportCards(
        IWordFormSiblingCache cache, IEnumerable<FsrsCard> cards, Dictionary<int, List<byte>> cardKeysByWord,
        Dictionary<(int WordId, byte ReadingIndex), int> historyCounts)
    {
        var redundant = new Dictionary<FsrsCard, byte>();
        var dropped = new HashSet<(int WordId, byte ReadingIndex)>();

        foreach (var card in cards.OrderBy(c => c.WordId).ThenBy(c => c.ReadingIndex))
        {
            var covering = FindCoveringIndex(cache, card.RequireWordId(), card.ReadingIndex, cardKeysByWord, historyCounts, dropped);
            if (covering == null)
                continue;

            redundant[card] = covering.Value;
            dropped.Add(card.WordKey());
        }

        return redundant;
    }

    private static Dictionary<int, List<byte>> GroupCardKeysByWord(
        HashSet<(int WordId, byte ReadingIndex)> allCardKeys)
    {
        var result = new Dictionary<int, List<byte>>();
        foreach (var (wordId, readingIndex) in allCardKeys)
        {
            if (!result.TryGetValue(wordId, out var list))
            {
                list = new List<byte>();
                result[wordId] = list;
            }
            list.Add(readingIndex);
        }
        return result;
    }

    public static List<RedundantFormPair> FindRedundantForms(
        IWordFormSiblingCache cache, int wordId, IReadOnlyList<FsrsCard> cards,
        IReadOnlyDictionary<long, int>? reviewCountsByCardId = null)
    {
        if (cards.Count < 2)
            return [];
        var info = cache.GetWordFormInfo(wordId);
        if (info == null)
            return [];

        var present = cards.Select(c => c.ReadingIndex).ToHashSet();

        int Dominated(byte ri) => info.RedundantBySource.TryGetValue(ri, out var targets)
            ? targets.Count(present.Contains)
            : 0;

        var ordered = cards
            .OrderByDescending(c => Dominated(c.ReadingIndex))
            .ThenByDescending(c => c.State == FsrsState.Mastered)
            .ThenByDescending(c => reviewCountsByCardId?.GetValueOrDefault(c.CardId) ?? 0)
            .ThenBy(c => c.ReadingIndex)
            .ToList();

        var kept = new List<FsrsCard>();
        var redundant = new List<RedundantFormPair>();

        foreach (var card in ordered)
        {
            if (card.State == FsrsState.Blacklisted)
            {
                kept.Add(card);
                continue;
            }

            var dominators = cache.GetKanjiIndexesForKana(wordId, card.ReadingIndex);
            var covering = dominators == null
                ? null
                : kept.FirstOrDefault(k => k.State == FsrsState.Mastered && dominators.Contains(k.ReadingIndex));

            if (covering != null)
                redundant.Add(new RedundantFormPair(card.ReadingIndex, covering.ReadingIndex));
            else
                kept.Add(card);
        }

        return redundant;
    }

    /// <summary>
    /// Deletes the caller's cards that a Mastered sibling form covers, restricted to <paramref name="wordIds"/>.
    /// </summary>
    public static async Task<int> PruneRedundantForms(
        UserDbContext userContext, IWordFormSiblingCache cache, string userId, List<int> wordIds)
    {
        if (wordIds.Count == 0)
            return 0;

        var candidateWordIds = await userContext.WordCards
                                                .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value))
                                                .GroupBy(c => c.WordId!.Value)
                                                .Where(g => g.Count() > 1 && g.Any(c => c.State == FsrsState.Mastered))
                                                .Select(g => g.Key)
                                                .ToListAsync();

        if (candidateWordIds.Count == 0)
            return 0;

        var cards = await userContext.WordCards
                                     .Where(c => c.UserId == userId && candidateWordIds.Contains(c.WordId!.Value))
                                     .ToListAsync();

        var reviewCounts = await LoadReviewCounts(userContext, cards.Select(c => c.CardId).ToList());

        var toRemove = new List<FsrsCard>();
        var coveringByCardId = new Dictionary<long, byte>();
        foreach (var group in cards.GroupBy(c => c.RequireWordId()))
        {
            var byIndex = group.ToDictionary(c => c.ReadingIndex);
            foreach (var pair in FindRedundantForms(cache, group.Key, group.ToList(), reviewCounts))
                if (byIndex.TryGetValue(pair.ReadingIndex, out var card))
                {
                    toRemove.Add(card);
                    coveringByCardId[card.CardId] = pair.CoveringReadingIndex;
                }
        }

        if (toRemove.Count > 0)
        {
            var withHistory = toRemove.Where(c => reviewCounts.GetValueOrDefault(c.CardId) > 0).ToList();
            await CardArchiveService.ArchiveCardsAsync(userContext, userId, withHistory, CardArchiveReason.FormPrune,
                                                       c => CoveringOf(coveringByCardId, c));
            userContext.FsrsCards.RemoveRange(toRemove);
        }

        return toRemove.Count;
    }

    public static Task<int> RemoveRedundantKanaSrsCards(
        UserDbContext userContext, IWordFormSiblingCache cache,
        string userId, int wordId, byte readingIndex)
        => RemoveRedundantKanaSrsCards(userContext, cache, userId, [(wordId, readingIndex)]);

    /// <summary>
    /// Archives and deletes the kana siblings of forms the caller has just marked Mastered
    /// </summary>
    public static async Task<int> RemoveRedundantKanaSrsCards(
        UserDbContext userContext, IWordFormSiblingCache cache, string userId,
        IReadOnlyList<(int WordId, byte ReadingIndex)> masteredForms)
    {
        if (masteredForms.Count == 0)
            return 0;

        var kanaByWord = new Dictionary<int, HashSet<byte>>();
        var anchorsByWord = new Dictionary<int, HashSet<byte>>();

        foreach (var (wordId, readingIndex) in masteredForms)
        {
            var kanaIndexes = cache.GetKanaIndexesForKanji(wordId, readingIndex);
            if (kanaIndexes is not { Length: > 0 })
                continue;

            if (!kanaByWord.TryGetValue(wordId, out var kana))
                kanaByWord[wordId] = kana = [];
            foreach (var kanaRi in kanaIndexes)
                kana.Add(kanaRi);

            if (!anchorsByWord.TryGetValue(wordId, out var anchors))
                anchorsByWord[wordId] = anchors = [];
            anchors.Add(readingIndex);
        }

        if (kanaByWord.Count == 0)
            return 0;

        var wordIds = kanaByWord.Keys.ToList();
        var cards = await userContext.WordCards
                                     .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value))
                                     .ToListAsync();

        var reviewCounts = await LoadReviewCounts(userContext, cards.Select(c => c.CardId).ToList());

        var toRemove = new List<FsrsCard>();
        var coveringByCardId = new Dictionary<long, byte>();

        foreach (var (wordId, kanaIndexes) in kanaByWord)
        {
            var wordCards = cards.Where(c => c.WordId == wordId).ToList();

            foreach (var anchor in anchorsByWord[wordId])
                if (wordCards.All(c => c.ReadingIndex != anchor))
                    wordCards.Add(new FsrsCard(userId, wordId, anchor, state: FsrsState.Mastered));

            var byIndex = wordCards.ToDictionary(c => c.ReadingIndex);
            foreach (var pair in FindRedundantForms(cache, wordId, wordCards, reviewCounts))
            {
                if (!kanaIndexes.Contains(pair.ReadingIndex))
                    continue;
                if (!byIndex.TryGetValue(pair.ReadingIndex, out var card) || card.CardId == 0)
                    continue;

                toRemove.Add(card);
                coveringByCardId[card.CardId] = pair.CoveringReadingIndex;
            }
        }

        if (toRemove.Count == 0)
            return 0;

        await CardArchiveService.ArchiveCardsAsync(userContext, userId, toRemove, CardArchiveReason.KanaRedundancy,
                                                   c => CoveringOf(coveringByCardId, c));
        userContext.FsrsCards.RemoveRange(toRemove);
        return toRemove.Count;
    }

    private static byte? CoveringOf(Dictionary<long, byte> map, FsrsCard card)
        => map.TryGetValue(card.CardId, out var covering) ? covering : null;

    public static async Task<Dictionary<long, int>> LoadReviewCounts(UserDbContext userContext, List<long> cardIds)
    {
        if (cardIds.Count == 0)
            return [];

        return await userContext.FsrsReviewLogs
                                .Where(l => cardIds.Contains(l.CardId))
                                .GroupBy(l => l.CardId)
                                .Select(g => new { CardId = g.Key, Count = g.Count() })
                                .ToDictionaryAsync(g => g.CardId, g => g.Count);
    }

    public static WordFormDto ToFormDto(JmDictWordForm form, JmDictWordFormFrequency? freq, Dictionary<int, int>? usedInMediaByType = null)
    {
        return new WordFormDto
        {
            Text = form.RubyText,
            ReadingIndex = (byte)form.ReadingIndex,
            ReadingType = (JmDictReadingType)(int)form.FormType,
            FrequencyRank = freq?.FrequencyRank ?? 0,
            FrequencyPercentage = freq?.FrequencyPercentage ?? 0,
            UsedInMediaAmount = freq?.UsedInMediaAmount ?? 0,
            UsedInMediaAmountByType = usedInMediaByType ?? new()
        };
    }

    public static WordFormDto ToPlainFormDto(JmDictWordForm form, JmDictWordFormFrequency? freq)
    {
        return new WordFormDto
        {
            Text = form.Text,
            ReadingIndex = (byte)form.ReadingIndex,
            ReadingType = (JmDictReadingType)(int)form.FormType,
            FrequencyRank = freq?.FrequencyRank ?? 0,
            FrequencyPercentage = freq?.FrequencyPercentage ?? 0,
            UsedInMediaAmount = freq?.UsedInMediaAmount ?? 0
        };
    }

    public static WordFormDto ToFormDto(JmDictWordForm form, ScopedFrequency scoped, Dictionary<int, int>? usedInMediaByType = null)
        => ApplyScope(ToFormDto(form, scoped.Frequency, usedInMediaByType), scoped);

    public static WordFormDto ToPlainFormDto(JmDictWordForm form, ScopedFrequency scoped)
        => ApplyScope(ToPlainFormDto(form, scoped.Frequency), scoped);

    private static WordFormDto ApplyScope(WordFormDto dto, ScopedFrequency scoped)
    {
        dto.FrequencyRank = scoped.Rank;
        dto.FrequencyRankSource = scoped.Source;
        dto.IsFrequencyFallback = scoped.IsFallback ? true : null;
        return dto;
    }

    public static async Task<Dictionary<(int, short), JmDictWordForm>> LoadWordForms(JitenDbContext context, List<int> wordIds)
    {
        var forms = await context.WordForms
            .AsNoTracking()
            .Where(wf => wordIds.Contains(wf.WordId))
            .ToDictionaryAsync(wf => (wf.WordId, wf.ReadingIndex));
        RubyTextHelper.EnrichForms(forms);
        return forms;
    }

    /// <summary>The last global rank, which every form found in no media shares; null when every form occurs.</summary>
    public static Task<int?> UnseenRank(JitenDbContext context, IMemoryCache cache) =>
        cache.GetOrCreateAsync("unseen-rank", entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            return context.WordFormFrequencies.AsNoTracking()
                          .OrderByDescending(f => f.FrequencyRank)
                          .Select(f => f.UsedInMediaAmount == 0 ? (int?)f.FrequencyRank : null)
                          .FirstOrDefaultAsync();
        });

    public static async Task<Dictionary<(int, short), JmDictWordFormFrequency>> LoadWordFormFrequencies(JitenDbContext context, List<int> wordIds)
    {
        return await context.WordFormFrequencies
            .AsNoTracking()
            .Where(wff => wordIds.Contains(wff.WordId))
            .ToDictionaryAsync(wff => (wff.WordId, wff.ReadingIndex));
    }

    /// <summary>Same shape as the global loader, but ranked inside one media type; unobserved readings are absent.</summary>
    public static async Task<Dictionary<(int, short), JmDictWordFormFrequency>> LoadWordFormFrequencies(
        JitenDbContext context, List<int> wordIds, MediaType? frequencySource)
    {
        if (frequencySource is null)
            return await LoadWordFormFrequencies(context, wordIds);

        var source = frequencySource.Value;
        return await context.WordFormFrequenciesByType
            .AsNoTracking()
            .Where(wff => wff.MediaType == source && wordIds.Contains(wff.WordId))
            .Select(wff => new JmDictWordFormFrequency
            {
                WordId = wff.WordId,
                ReadingIndex = wff.ReadingIndex,
                FrequencyRank = wff.FrequencyRank,
                FrequencyPercentage = wff.FrequencyPercentage,
                ObservedFrequency = wff.ObservedFrequency,
                UsedInMediaAmount = wff.UsedInMediaAmount
            })
            .ToDictionaryAsync(wff => (wff.WordId, wff.ReadingIndex));
    }

    public static async Task<WordPresentation> LoadWordPresentation(JitenDbContext context, List<int> wordIds,
                                                                    ScopedFormFrequencies? scoped = null)
    {
        var forms = await LoadWordForms(context, wordIds);
        var frequencies = scoped?.Global ?? await LoadWordFormFrequencies(context, wordIds);
        var definitions = await LoadFirstGlosses(context, wordIds);

        return new WordPresentation(forms, frequencies, definitions, scoped);
    }

    /// <summary>The first meaning of each word's first sense.</summary>
    public static async Task<Dictionary<int, string?>> LoadFirstGlosses(JitenDbContext context, List<int> wordIds)
    {
        var glosses = new Dictionary<int, string?>();
        if (wordIds.Count == 0)
            return glosses;

        var rows = await context.Definitions
                                .AsNoTracking()
                                .Where(d => wordIds.Contains(d.WordId))
                                .OrderBy(d => d.WordId).ThenBy(d => d.SenseIndex)
                                .Select(d => new { d.WordId, Meaning = d.EnglishMeanings.FirstOrDefault() })
                                .ToListAsync();

        foreach (var row in rows)
            glosses.TryAdd(row.WordId, row.Meaning);
        return glosses;
    }

    public static long EncodeWordKey(int wordId, byte readingIndex)
        => WordFormKey.Encode(wordId, readingIndex);

    public static long EncodeWordKey(int wordId, short readingIndex)
        => WordFormKey.Encode(wordId, (byte)readingIndex);

    public static (int WordId, byte ReadingIndex) DecodeWordKey(long key)
        => WordFormKey.Decode(key);

    public static async Task<HashSet<long>> GetKanaFormKeys(JitenDbContext context, IEnumerable<int> wordIds)
    {
        var distinctIds = wordIds.Distinct().ToList();
        if (distinctIds.Count == 0) return [];

        var kanaForms = await context.WordForms.AsNoTracking()
            .Where(wf => distinctIds.Contains(wf.WordId) && wf.FormType == JmDictFormType.KanaForm)
            .Select(wf => new { wf.WordId, wf.ReadingIndex })
            .ToListAsync();
        return kanaForms
            .Select(wf => EncodeWordKey(wf.WordId, wf.ReadingIndex))
            .ToHashSet();
    }

    /// <summary>Null when the filter selects no part of speech, meaning every word passes.</summary>
    public static async Task<HashSet<int>?> GetPosMatchedWordIds(JitenDbContext context, string? posFilter, IEnumerable<int> wordIds)
    {
        if (string.IsNullOrEmpty(posFilter)) return null;

        var posTags = JsonSerializer.Deserialize<string[]>(posFilter);
        if (posTags is not { Length: > 0 }) return null;

        var wordIdList = wordIds.ToList();
        return (await context.JMDictWords.AsNoTracking()
                             .Where(w => wordIdList.Contains(w.WordId) && w.PartsOfSpeech.Any(p => posTags.Contains(p)))
                             .Select(w => w.WordId)
                             .ToListAsync())
            .ToHashSet();
    }

    public static void ExpandKanaRedundancyKeys(
        IWordFormSiblingCache cache,
        IEnumerable<(int WordId, byte ReadingIndex)> kanjiCards,
        HashSet<long> target)
    {
        foreach (var (wordId, ri) in kanjiCards)
        {
            var kanaIndexes = cache.GetKanaIndexesForKanji(wordId, ri);
            if (kanaIndexes == null) continue;
            foreach (var kanaRi in kanaIndexes)
                target.Add(EncodeWordKey(wordId, kanaRi));
        }
    }

    /// <summary>Marks every form the user's known keys make derivation-redundant, so new-card selection skips
    /// them the same way it skips kana-redundant forms. No-op while the user has no category enabled.</summary>
    public static void ExpandDerivationRedundancyKeys(
        IDerivationLinkCache cache,
        IReadOnlySet<DerivationCategory> categories,
        IEnumerable<(int WordId, byte ReadingIndex)> knownKeys,
        HashSet<long> target)
    {
        if (categories.Count == 0 || cache.IsEmpty) return;

        foreach (var (wordId, readingIndex) in knownKeys)
        foreach (var covered in cache.GetCoveredKeys(wordId, readingIndex, categories))
            target.Add(EncodeWordKey(covered.WordId, covered.ReadingIndex));
    }

    public static async Task<List<JmDictWordForm>> LoadWordFormsForWord(JitenDbContext context, int wordId)
    {
        var forms = await context.WordForms
            .AsNoTracking()
            .Where(wf => wf.WordId == wordId)
            .OrderBy(wf => wf.ReadingIndex)
            .ToListAsync();
        RubyTextHelper.EnrichForms(forms);
        return forms;
    }
}

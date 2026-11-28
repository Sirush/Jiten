using System.Text.Json;
using System.Collections.Frozen;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.User;
using Jiten.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services;

public class DeckWordResolver(JitenDbContext context, UserDbContext userContext, ICurrentUserService currentUserService,
    IWordFormSiblingCache wordFormCache, IMemoryCache memoryCache) : IDeckWordResolver
{
    private sealed class FormRankRow
    {
        public int WordId { get; set; }
        public short ReadingIndex { get; set; }
        public int FrequencyRank { get; set; }
    }

    public async Task<(List<DeckWord>? Words, IResult? Error)> ResolveDeckWords(DeckWordResolveRequest request)
    {
        var (source, downloadType, order, minFrequency, maxFrequency,
            excludeMatureMasteredBlacklisted, excludeAllTrackedWords,
            targetPercentage, minOccurrences, maxOccurrences, posFilter, startFromKnown, bandSource, orderSource) = request;

        var unfilteredQuery = QuerySource(source);
        var deckWordsQuery = unfilteredQuery;

        if (!string.IsNullOrEmpty(posFilter))
        {
            var posTags = JsonSerializer.Deserialize<string[]>(posFilter);
            if (posTags is { Length: > 0 })
            {
                var wordIdsWithPos = context.JMDictWords.AsNoTracking()
                    .Where(w => w.PartsOfSpeech.Any(p => posTags.Contains(p)));
                deckWordsQuery = deckWordsQuery.Where(dw => wordIdsWithPos.Any(w => w.WordId == dw.WordId));
            }
        }

        List<DeckWord>? deckWordsRaw = null;

        switch (downloadType)
        {
            case DeckDownloadType.Full:
                break;

            case DeckDownloadType.TopGlobalFrequency:
                deckWordsQuery = ApplyFrequencyRankFilter(deckWordsQuery, minFrequency, maxFrequency, bandSource);
                break;

            case DeckDownloadType.TopDeckFrequency:
                deckWordsQuery = ThenByGlobalRank(deckWordsQuery.OrderByDescending(dw => dw.Occurrences))
                                 .Skip(Math.Max(0, minFrequency))
                                 .Take(Math.Max(0, maxFrequency - minFrequency));
                break;

            case DeckDownloadType.TopChronological:
                deckWordsQuery = deckWordsQuery
                                 .OrderBy(dw => dw.DeckWordId)
                                 .Skip(Math.Max(0, minFrequency))
                                 .Take(Math.Max(0, maxFrequency - minFrequency));
                break;

            case DeckDownloadType.TargetCoverage:
                if (!currentUserService.IsAuthenticated)
                    return (null, Results.Unauthorized());

                if (targetPercentage is null or < 1 or > 100)
                    return (null, Results.BadRequest("Target percentage must be between 1 and 100"));

                var coverageRows = await unfilteredQuery.ToListAsync();
                var eligibleWordIds = await LoadPosEligibleWordIds(unfilteredQuery, posFilter);
                var coverageRanks = await LoadTieBreakRanks(coverageRows.Select(dw => dw.WordId));

                var allDeckWordsForCoverage = coverageRows
                                              .OrderByDescending(dw => dw.Occurrences)
                                              .ThenBy(dw => TieBreakRank(coverageRanks, dw.WordId, dw.ReadingIndex))
                                              .ThenBy(dw => dw.WordId)
                                              .ThenBy(dw => dw.ReadingIndex)
                                              .ToList();

                var coverageWordKeys = allDeckWordsForCoverage
                                       .Select(dw => (dw.WordId, dw.ReadingIndex))
                                       .ToList();

                var coverageStates = await currentUserService.GetKnownWordsState(coverageWordKeys);

                var knownKeysSet = coverageStates
                                   .Where(kvp => kvp.Value.Any(s => s is KnownState.Mastered or KnownState.Blacklisted
                                                                   or KnownState.Mature))
                                   .Select(kvp => WordFormHelper.EncodeWordKey(kvp.Key.WordId, kvp.Key.ReadingIndex))
                                   .ToHashSet();

                int totalOccurrences = await TotalOccurrences(source);
                double targetCoverage = targetPercentage.Value;

                var resultWords = CollectCoverageWords(
                    allDeckWordsForCoverage, knownKeysSet, totalOccurrences, targetCoverage, startFromKnown, eligibleWordIds);

                if (order == DeckOrder.Chronological)
                {
                    deckWordsRaw = resultWords.OrderBy(dw => dw.DeckWordId).ToList();
                }
                else if (order == DeckOrder.GlobalFrequency && !orderSource.IsGlobal)
                {
                    deckWordsRaw = await OrderByFrequency(resultWords, orderSource, dw => dw.WordId, dw => dw.ReadingIndex);
                }
                else if (order == DeckOrder.GlobalFrequency)
                {
                    var resultWordIds = resultWords.Select(dw => dw.WordId).Distinct().ToList();
                    var freqMap = await LoadFormRanks(resultWordIds, null);

                    deckWordsRaw = resultWords.OrderBy(dw =>
                                                           freqMap.TryGetValue((dw.WordId, (short)dw.ReadingIndex), out var rank)
                                                               ? rank
                                                               : int.MaxValue
                                                      ).ToList();
                }
                else if (order == DeckOrder.Random)
                {
                    ShuffleInPlace(resultWords);
                    deckWordsRaw = resultWords;
                }
                else
                {
                    deckWordsRaw = resultWords;
                }

                break;

            case DeckDownloadType.OccurrenceCount:
                if (minOccurrences.HasValue)
                    deckWordsQuery = deckWordsQuery.Where(dw => dw.Occurrences >= minOccurrences.Value);
                if (maxOccurrences.HasValue)
                    deckWordsQuery = deckWordsQuery.Where(dw => dw.Occurrences <= maxOccurrences.Value);
                break;

            default:
                return (null, Results.BadRequest());
        }

        if (deckWordsRaw == null)
        {
            switch (order)
            {
                case DeckOrder.Chronological:
                    deckWordsQuery = deckWordsQuery.OrderBy(dw => dw.DeckWordId);
                    break;

                case DeckOrder.GlobalFrequency when orderSource.FrequencyListId.HasValue:
                    deckWordsRaw = await OrderByFrequency(await deckWordsQuery.OrderBy(dw => dw.DeckWordId).ToListAsync(), orderSource,
                                                          dw => dw.WordId, dw => dw.ReadingIndex);
                    break;

                case DeckOrder.GlobalFrequency:
                    deckWordsQuery = ApplyFrequencyRankOrder(deckWordsQuery, orderSource.MediaType);
                    break;

                case DeckOrder.DeckFrequency:
                case DeckOrder.SentenceUnlock:
                    deckWordsQuery = deckWordsQuery.OrderByDescending(dw => dw.Occurrences);
                    break;
                case DeckOrder.Random:
                    var shuffled = await deckWordsQuery.ToListAsync();
                    ShuffleInPlace(shuffled);
                    deckWordsRaw = shuffled;
                    break;
                default:
                    return (null, Results.BadRequest());
            }

            deckWordsRaw ??= await deckWordsQuery.ToListAsync();
        }

        if ((excludeMatureMasteredBlacklisted || excludeAllTrackedWords) && currentUserService.IsAuthenticated)
        {
            var wordKeys = deckWordsRaw.Select(dw => (dw.WordId, dw.ReadingIndex)).ToList();
            var knownStates = await currentUserService.GetKnownWordsState(wordKeys);

            deckWordsRaw = deckWordsRaw
                .Where(dw => !ShouldExcludeWord((dw.WordId, dw.ReadingIndex), knownStates,
                    excludeMatureMasteredBlacklisted, excludeAllTrackedWords))
                .ToList();
        }

        return (deckWordsRaw, null);
    }

    public IQueryable<DeckWord> QuerySource(DeckWordSource source)
    {
        if (source.DeckId is { } deckId)
            return context.DeckWords.AsNoTracking().Where(dw => dw.DeckId == deckId);

        var deckIds = source.DeckIds;
        return MediaGroupStats.MergeWords(context.DeckWords.AsNoTracking().Where(dw => deckIds.Contains(dw.DeckId)), context.Decks);
    }

    private async Task<int> TotalOccurrences(DeckWordSource source)
    {
        if (source.WordCount is { } wordCount)
            return wordCount;

        var deckIds = source.DeckIds;
        var total = await context.Decks.AsNoTracking()
                                 .Where(d => deckIds.Contains(d.DeckId))
                                 .SumAsync(d => (long)d.WordCount);
        return (int)Math.Min(total, int.MaxValue);
    }

    public static void ShuffleInPlace<T>(List<T> items, Random? random = null)
    {
        var rng = random ?? Random.Shared;
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    public async Task<HashSet<long>> GetStudyDeckWordKeys(List<int> deckIds)
    {
        var keys = await context.DeckWords
            .AsNoTracking()
            .Where(dw => deckIds.Contains(dw.DeckId))
            .Select(dw => ((long)dw.WordId << 8) | dw.ReadingIndex)
            .Distinct()
            .ToListAsync();

        return keys.ToHashSet();
    }

    public async Task<HashSet<long>> GetStaticDeckWordKeys(List<int> studyDeckIds)
    {
        var keys = await userContext.UserStudyDeckWords
            .AsNoTracking()
            .Where(w => studyDeckIds.Contains(w.UserStudyDeckId))
            .Select(w => ((long)w.WordId << 8) | (long)w.ReadingIndex)
            .Distinct()
            .ToListAsync();

        return keys.ToHashSet();
    }

    /// Rank 0 and missing rows both mean unranked, which sorts last.
    private IOrderedQueryable<DeckWord> ThenByGlobalRank(IOrderedQueryable<DeckWord> query)
    {
        return query.ThenBy(dw => context.WordFormFrequencies
                                         .Where(wff => wff.WordId == dw.WordId
                                                       && wff.ReadingIndex == (short)dw.ReadingIndex
                                                       && wff.FrequencyRank > 0)
                                         .Select(wff => (int?)wff.FrequencyRank)
                                         .FirstOrDefault() ?? int.MaxValue)
                    .ThenBy(dw => dw.DeckWordId);
    }

    private IQueryable<DeckWord> ApplyFrequencyRankFilter(IQueryable<DeckWord> query, int minFrequency, int maxFrequency,
        MediaType? frequencySource)
    {
        if (frequencySource.HasValue)
        {
            var source = frequencySource.Value;
            return query.Where(dw => context.WordFormFrequenciesByType
                                            .Any(wff => wff.MediaType == source &&
                                                        wff.WordId == dw.WordId &&
                                                        wff.ReadingIndex == (short)dw.ReadingIndex &&
                                                        wff.FrequencyRank >= minFrequency &&
                                                        wff.FrequencyRank <= maxFrequency));
        }

        return query.Where(dw => context.WordFormFrequencies
                                        .Any(wff => wff.WordId == dw.WordId &&
                                                    wff.ReadingIndex == (short)dw.ReadingIndex &&
                                                    wff.FrequencyRank >= minFrequency &&
                                                    wff.FrequencyRank <= maxFrequency));
    }

    private IQueryable<DeckWord> ApplyFrequencyRankOrder(IQueryable<DeckWord> query, MediaType? frequencySource)
    {
        if (frequencySource.HasValue)
        {
            var source = frequencySource.Value;
            // Unobserved words rank last, not first as the global path's FirstOrDefault() zero would put them.
            return ThenByGlobalRank(query.OrderBy(dw => context.WordFormFrequenciesByType
                                                               .Where(wff => wff.MediaType == source &&
                                                                             wff.WordId == dw.WordId &&
                                                                             wff.ReadingIndex == (short)dw.ReadingIndex)
                                                               .Select(wff => (int?)wff.FrequencyRank)
                                                               .FirstOrDefault() ?? int.MaxValue));
        }

        return query.OrderBy(dw => context.WordFormFrequencies
                                          .Where(wff => wff.WordId == dw.WordId &&
                                                        wff.ReadingIndex == (short)dw.ReadingIndex)
                                          .Select(wff => wff.FrequencyRank)
                                          .FirstOrDefault());
    }

    private async Task<Dictionary<(int, short), int>> LoadFormRanks(List<int> wordIds, MediaType? frequencySource)
    {
        if (wordIds.Count == 0) return new Dictionary<(int, short), int>();

        if (frequencySource.HasValue)
        {
            var source = frequencySource.Value;
            return await context.WordFormFrequenciesByType.AsNoTracking()
                                .Where(wff => wff.MediaType == source && wordIds.Contains(wff.WordId))
                                .Select(wff => new { wff.WordId, wff.ReadingIndex, wff.FrequencyRank })
                                .ToDictionaryAsync(wff => (wff.WordId, wff.ReadingIndex), wff => wff.FrequencyRank);
        }

        return await context.WordFormFrequencies.AsNoTracking()
                            .Where(wff => wordIds.Contains(wff.WordId))
                            .Select(wff => new { wff.WordId, wff.ReadingIndex, wff.FrequencyRank })
                            .ToDictionaryAsync(wff => (wff.WordId, wff.ReadingIndex), wff => wff.FrequencyRank);
    }

    private IQueryable<FormRankRow> BuildGlobalFrequencyQuery(int? minFreq, int? maxFreq, string? posFilter,
        MediaType? frequencySource = null)
    {
        IQueryable<FormRankRow> query;
        if (frequencySource.HasValue)
        {
            var source = frequencySource.Value;
            query = context.WordFormFrequenciesByType.AsNoTracking()
                           .Where(wff => wff.MediaType == source)
                           .Select(wff => new FormRankRow
                           {
                               WordId = wff.WordId, ReadingIndex = wff.ReadingIndex, FrequencyRank = wff.FrequencyRank
                           });
        }
        else
        {
            query = context.WordFormFrequencies.AsNoTracking()
                           .Select(wff => new FormRankRow
                           {
                               WordId = wff.WordId, ReadingIndex = wff.ReadingIndex, FrequencyRank = wff.FrequencyRank
                           });
        }

        if (minFreq.HasValue)
            query = query.Where(wff => wff.FrequencyRank >= minFreq.Value);
        if (maxFreq.HasValue)
            query = query.Where(wff => wff.FrequencyRank <= maxFreq.Value);

        if (!string.IsNullOrEmpty(posFilter))
        {
            var posTags = JsonSerializer.Deserialize<string[]>(posFilter);
            if (posTags is { Length: > 0 })
            {
                var wordIdsWithPos = context.JMDictWords.AsNoTracking()
                    .Where(w => w.PartsOfSpeech.Any(p => posTags.Contains(p)));
                query = query.Where(wff => wordIdsWithPos.Any(w => w.WordId == wff.WordId));
            }
        }

        return query;
    }

    private Task<DateTime?> GetListStamp(long listId)
        => userContext.UserFrequencyLists.AsNoTracking()
                      .Where(f => f.Id == listId)
                      .Select(f => f.BlobGeneratedAt)
                      .FirstOrDefaultAsync();

    private async Task<IReadOnlyList<(int WordId, byte ReadingIndex)>> LoadRankedListWords(long listId)
    {
        var blobGeneratedAt = await GetListStamp(listId);
        if (blobGeneratedAt is null) return [];

        var cacheKey = $"freqlistwords:{listId}:{blobGeneratedAt.Value.Ticks}";
        if (memoryCache.TryGetValue(cacheKey, out IReadOnlyList<(int WordId, byte ReadingIndex)>? cached) && cached != null)
            return cached;

        var blob = await userContext.UserFrequencyLists.AsNoTracking()
                                    .Where(f => f.Id == listId)
                                    .Select(f => f.RankedWordsBlob)
                                    .FirstOrDefaultAsync();

        IReadOnlyList<(int WordId, byte ReadingIndex)> decoded = FrequencyListBlobPacker.Unpack(blob);
        memoryCache.Set(cacheKey, decoded, TimeSpan.FromMinutes(30));
        return decoded;
    }

    /// <summary>Word key to 1-based rank for a saved list. Kept apart from the unpacked list because single-word
    /// lookups happen per page view, where scanning tens of thousands of entries would dominate the request.</summary>
    public async Task<IReadOnlyDictionary<long, int>> GetListRankMap(long listId)
    {
        var blobGeneratedAt = await GetListStamp(listId);
        if (blobGeneratedAt is null) return EmptyRankMap;

        var cacheKey = $"freqlistranks:{listId}:{blobGeneratedAt.Value.Ticks}";
        if (memoryCache.TryGetValue(cacheKey, out IReadOnlyDictionary<long, int>? cached) && cached != null)
            return cached;

        var ranked = await LoadRankedListWords(listId);
        var map = new Dictionary<long, int>(ranked.Count);
        for (var i = 0; i < ranked.Count; i++)
        {
            var (wordId, readingIndex) = ranked[i];
            map.TryAdd(WordFormHelper.EncodeWordKey(wordId, readingIndex), i + 1);
        }

        memoryCache.Set(cacheKey, (IReadOnlyDictionary<long, int>)map, TimeSpan.FromMinutes(10));
        return map;
    }

    private static readonly IReadOnlyDictionary<long, int> EmptyRankMap = new Dictionary<long, int>();

    /// <summary>Rank-ordered list entries in [minRank, maxRank] after the same POS and kana filters the SQL path applies.</summary>
    private async Task<List<(int WordId, byte ReadingIndex, int Rank)>> ResolveListWords(long listId, int? minRank, int? maxRank,
        string? posFilter, bool excludeKana)
    {
        var ranked = await LoadRankedListWords(listId);
        if (ranked.Count == 0) return [];

        var entries = FrequencyListBlobPacker.Slice(ranked, minRank, maxRank);
        if (entries.Count == 0) return entries;

        if (!string.IsNullOrEmpty(posFilter))
        {
            var posTags = JsonSerializer.Deserialize<string[]>(posFilter);
            if (posTags is { Length: > 0 })
            {
                var candidateIds = entries.Select(e => e.WordId).Distinct().ToList();
                var matched = (await context.JMDictWords.AsNoTracking()
                                            .Where(w => candidateIds.Contains(w.WordId) && w.PartsOfSpeech.Any(p => posTags.Contains(p)))
                                            .Select(w => w.WordId)
                                            .ToListAsync()).ToHashSet();
                entries = entries.Where(e => matched.Contains(e.WordId)).ToList();
            }
        }

        if (excludeKana && entries.Count > 0)
        {
            var kanaKeys = await WordFormHelper.GetKanaFormKeys(context, entries.Select(e => e.WordId).Distinct());
            if (kanaKeys.Count > 0)
                entries = entries.Where(e => !kanaKeys.Contains(WordFormHelper.EncodeWordKey(e.WordId, e.ReadingIndex))).ToList();
        }

        return entries;
    }

    public async Task<GlobalDynamicResult> ResolveGlobalDynamicWords(int? minFreq, int? maxFreq, string? posFilter,
        bool excludeKana, bool excludeMatureMasteredBlacklisted, bool excludeAllTrackedWords, FrequencyScope scope = default)
    {
        const int maxResults = 500_000;

        var excludedKeys = await BuildExcludedWordKeys(excludeMatureMasteredBlacklisted, excludeAllTrackedWords);

        List<ResolvedWord> words;
        bool wasTruncated;

        if (scope.FrequencyListId.HasValue)
        {
            var entries = await ResolveListWords(scope.FrequencyListId.Value, minFreq, maxFreq, posFilter, excludeKana);
            wasTruncated = entries.Count > maxResults;
            if (wasTruncated)
                entries = entries.Take(maxResults).ToList();

            words = entries.Select(e => new ResolvedWord
            {
                WordId = e.WordId, ReadingIndex = e.ReadingIndex, Occurrences = 1, SortOrder = e.Rank
            }).ToList();
        }
        else
        {
            var query = BuildGlobalFrequencyQuery(minFreq, maxFreq, posFilter, scope.MediaType);

            if (excludeKana)
                query = query.Where(wff => context.WordForms
                    .Any(wf => wf.WordId == wff.WordId && wf.ReadingIndex == wff.ReadingIndex && wf.FormType != JmDictFormType.KanaForm));

            words = await query
                .OrderBy(wff => wff.FrequencyRank)
                .ThenBy(wff => wff.WordId)
                .ThenBy(wff => wff.ReadingIndex)
                .Take(maxResults + 1)
                .Select(wff => new ResolvedWord
                {
                    WordId = wff.WordId,
                    ReadingIndex = (byte)wff.ReadingIndex,
                    Occurrences = 1,
                    SortOrder = wff.FrequencyRank
                })
                .ToListAsync();

            wasTruncated = words.Count > maxResults;
            if (wasTruncated)
                words = words.Take(maxResults).ToList();
        }

        if (excludedKeys.Count > 0)
        {
            words = words
                .Where(w => !excludedKeys.Contains(WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex)))
                .ToList();
        }

        return new GlobalDynamicResult(words, wasTruncated);
    }

    public async Task<Dictionary<(int, byte), int>> GetFrequencyRanks(List<int> wordIds, FrequencyScope scope = default)
    {
        var result = new Dictionary<(int, byte), int>();
        if (wordIds.Count == 0) return result;

        if (scope.FrequencyListId.HasValue)
        {
            var rankMap = await GetListRankMap(scope.FrequencyListId.Value);
            var wanted = wordIds.ToHashSet();
            foreach (var (key, rank) in rankMap)
            {
                var wordId = (int)(key >> 8);
                if (wanted.Contains(wordId))
                    result.TryAdd((wordId, (byte)(key & 0xFF)), rank);
            }

            return result;
        }

        foreach (var (key, rank) in await LoadFormRanks(wordIds, scope.MediaType))
            result[(key.Item1, (byte)key.Item2)] = rank;

        return result;
    }

    public async Task<FrequencyOrderKeys> LoadFrequencyOrderKeys(List<int> wordIds, FrequencyScope scope)
    {
        var global = await LoadFormRanks(wordIds, null);
        var scoped = scope.IsGlobal ? new Dictionary<(int, byte), int>() : await GetFrequencyRanks(wordIds, scope);
        return new FrequencyOrderKeys(scoped, global);
    }

    /// <summary>Stable, so words tied on both ranks keep the order they arrived in.</summary>
    private async Task<List<T>> OrderByFrequency<T>(List<T> items, FrequencyScope scope,
                                                     Func<T, int> wordId, Func<T, byte> readingIndex)
    {
        var keys = await LoadFrequencyOrderKeys(items.Select(wordId).Distinct().ToList(), scope);
        return items.OrderBy(i => keys.For(wordId(i), readingIndex(i))).ToList();
    }

    public async Task<List<ResolvedWord>> ResolveStaticDeckWords(int studyDeckId, int order,
        bool excludeMatureMasteredBlacklisted = false, bool excludeAllTrackedWords = false,
        DeckDownloadType downloadType = DeckDownloadType.Full,
        int minFrequency = 0, int maxFrequency = 0,
        int? minOccurrences = null, int? maxOccurrences = null,
        float? targetPercentage = null, bool startFromKnown = false,
        FrequencyScope orderSource = default)
    {
        var words = await userContext.UserStudyDeckWords
            .AsNoTracking()
            .Where(w => w.UserStudyDeckId == studyDeckId)
            .Select(w => new ResolvedWord
            {
                WordId = w.WordId,
                ReadingIndex = (byte)w.ReadingIndex,
                Occurrences = w.Occurrences,
                SortOrder = w.SortOrder
            })
            .ToListAsync();

        if (words.Count == 0) return words;

        // Global frequency ranks live in the jiten context, so filtering/sorting on them happens in memory.
        Dictionary<(int, short), JmDictWordFormFrequency>? freqMap = null;
        if (downloadType == DeckDownloadType.TopGlobalFrequency || (order == (int)DeckOrder.GlobalFrequency && orderSource.IsGlobal))
        {
            var wordIds = words.Select(w => w.WordId).Distinct().ToList();
            freqMap = await WordFormHelper.LoadWordFormFrequencies(context, wordIds);
        }

        switch (downloadType)
        {
            case DeckDownloadType.Full:
                break;

            case DeckDownloadType.TopGlobalFrequency:
                words = words.Where(w => freqMap!.TryGetValue((w.WordId, (short)w.ReadingIndex), out var f) &&
                                         f.FrequencyRank >= minFrequency && f.FrequencyRank <= maxFrequency)
                             .ToList();
                break;

            case DeckDownloadType.TopDeckFrequency:
            {
                var windowRanks = await LoadTieBreakRanks(words.Select(w => w.WordId));
                words = words.OrderByDescending(w => w.Occurrences)
                             .ThenBy(w => TieBreakRank(windowRanks, w.WordId, w.ReadingIndex))
                             .ThenBy(w => w.WordId)
                             .ThenBy(w => w.ReadingIndex)
                             .Skip(minFrequency)
                             .Take(Math.Max(0, maxFrequency - minFrequency))
                             .ToList();
                break;
            }

            case DeckDownloadType.TopChronological:
                words = words.OrderBy(w => w.SortOrder)
                             .Skip(minFrequency)
                             .Take(Math.Max(0, maxFrequency - minFrequency))
                             .ToList();
                break;

            case DeckDownloadType.OccurrenceCount:
                if (minOccurrences.HasValue)
                    words = words.Where(w => w.Occurrences >= minOccurrences.Value).ToList();
                if (maxOccurrences.HasValue)
                    words = words.Where(w => w.Occurrences <= maxOccurrences.Value).ToList();
                break;

            case DeckDownloadType.TargetCoverage:
            {
                if (targetPercentage is null or < 1 or > 100) return [];

                var coverageRanks = await LoadTieBreakRanks(words.Select(w => w.WordId));

                var byOccurrences = words.OrderByDescending(w => w.Occurrences)
                                         .ThenBy(w => TieBreakRank(coverageRanks, w.WordId, w.ReadingIndex))
                                         .ThenBy(w => w.WordId)
                                         .ThenBy(w => w.ReadingIndex)
                                         .ToList();
                var keysWithOccurrences = byOccurrences
                    .Select(w => (Key: WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex), w.Occurrences))
                    .ToList();

                HashSet<long>? knownKeys = null;
                if (currentUserService.IsAuthenticated)
                {
                    var states = await currentUserService.GetKnownWordsState(
                        byOccurrences.Select(w => (w.WordId, w.ReadingIndex)).ToList());
                    knownKeys = states
                        .Where(kvp => kvp.Value.Any(s => s is KnownState.Mastered or KnownState.Blacklisted or KnownState.Mature))
                        .Select(kvp => WordFormHelper.EncodeWordKey(kvp.Key.WordId, kvp.Key.ReadingIndex))
                        .ToHashSet();
                }

                var totalOccurrences = byOccurrences.Sum(w => w.Occurrences);
                var selected = CollectCoverageKeys(keysWithOccurrences, knownKeys, totalOccurrences,
                    targetPercentage.Value, startFromKnown);
                words = byOccurrences
                    .Where(w => selected.Contains(WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex)))
                    .ToList();
                break;
            }

            default:
                return [];
        }

        if (order == (int)DeckOrder.GlobalFrequency && !orderSource.IsGlobal)
        {
            words = await OrderByFrequency(words.OrderBy(w => w.SortOrder).ToList(), orderSource, w => w.WordId, w => w.ReadingIndex);
        }
        else if (order == (int)DeckOrder.GlobalFrequency)
        {
            words.Sort((a, b) =>
            {
                var rankA = freqMap!.TryGetValue((a.WordId, a.ReadingIndex), out var fa) ? fa.FrequencyRank : int.MaxValue;
                var rankB = freqMap!.TryGetValue((b.WordId, b.ReadingIndex), out var fb) ? fb.FrequencyRank : int.MaxValue;
                return rankA.CompareTo(rankB);
            });
        }
        else if (order == (int)DeckOrder.DeckFrequency)
        {
            words = words.OrderByDescending(w => w.Occurrences).ToList();
        }
        else if (order == (int)DeckOrder.Random)
        {
            ShuffleInPlace(words);
        }
        else
        {
            words = words.OrderBy(w => w.SortOrder).ToList();
        }

        return FilterExcludedWords(words, await BuildExcludedWordKeys(excludeMatureMasteredBlacklisted, excludeAllTrackedWords));
    }

    public async Task<HashSet<long>> GetGlobalDynamicWordKeys(int? minFreq, int? maxFreq, string? posFilter, bool excludeKana = false,
        FrequencyScope scope = default)
    {
        if (scope.FrequencyListId.HasValue)
            return FrequencyListBlobPacker.ToKeySet(
                await ResolveListWords(scope.FrequencyListId.Value, minFreq, maxFreq, posFilter, excludeKana));

        var query = BuildGlobalFrequencyQuery(minFreq, maxFreq, posFilter, scope.MediaType);

        if (excludeKana)
            query = query.Where(wff => context.WordForms
                .Any(wf => wf.WordId == wff.WordId && wf.ReadingIndex == wff.ReadingIndex && wf.FormType != JmDictFormType.KanaForm));

        var keys = await query
            .Select(wff => ((long)wff.WordId << 8) | (byte)wff.ReadingIndex)
            .Distinct()
            .ToListAsync();

        return keys.ToHashSet();
    }

    public async Task<HashSet<long>> GetGlobalDynamicWordKeysForWordIds(int? minFreq, int? maxFreq, string? posFilter, List<int> wordIds,
        bool excludeKana = false, FrequencyScope scope = default)
    {
        if (wordIds.Count == 0) return [];

        if (scope.FrequencyListId.HasValue)
        {
            var wanted = wordIds.ToHashSet();
            var entries = await ResolveListWords(scope.FrequencyListId.Value, minFreq, maxFreq, posFilter, excludeKana);
            return FrequencyListBlobPacker.ToKeySet(entries.Where(e => wanted.Contains(e.WordId)));
        }

        var query = BuildGlobalFrequencyQuery(minFreq, maxFreq, posFilter, scope.MediaType)
            .Where(wff => wordIds.Contains(wff.WordId));

        if (excludeKana)
            query = query.Where(wff => context.WordForms
                .Any(wf => wf.WordId == wff.WordId && wf.ReadingIndex == wff.ReadingIndex && wf.FormType != JmDictFormType.KanaForm));

        var keys = await query
            .Select(wff => ((long)wff.WordId << 8) | (byte)wff.ReadingIndex)
            .Distinct()
            .ToListAsync();

        return keys.ToHashSet();
    }

    public async Task<(int Count, bool WasTruncated)> CountGlobalDynamicWords(int? minFreq, int? maxFreq, string? posFilter, bool excludeKana,
        bool excludeMatureMasteredBlacklisted = false, bool excludeAllTrackedWords = false, FrequencyScope scope = default)
    {
        if (scope.FrequencyListId.HasValue)
        {
            var entries = await ResolveListWords(scope.FrequencyListId.Value, minFreq, maxFreq, posFilter, excludeKana);
            var listExcluded = await BuildExcludedWordKeys(excludeMatureMasteredBlacklisted, excludeAllTrackedWords);
            if (listExcluded.Count == 0) return (entries.Count, false);

            return (entries.Count(e => !listExcluded.Contains(WordFormHelper.EncodeWordKey(e.WordId, e.ReadingIndex))), false);
        }

        var query = BuildGlobalFrequencyQuery(minFreq, maxFreq, posFilter, scope.MediaType);

        if (excludeKana)
            query = query.Where(wff => context.WordForms
                .Any(wf => wf.WordId == wff.WordId && wf.ReadingIndex == wff.ReadingIndex && wf.FormType != JmDictFormType.KanaForm));

        var excludedKeys = await BuildExcludedWordKeys(excludeMatureMasteredBlacklisted, excludeAllTrackedWords);

        if (excludedKeys.Count > 0)
        {
            const int maxResults = 500_000;
            var words = await query
                .OrderBy(wff => wff.FrequencyRank)
                .ThenBy(wff => wff.WordId)
                .ThenBy(wff => wff.ReadingIndex)
                .Take(maxResults + 1)
                .Select(wff => new { wff.WordId, ReadingIndex = (byte)wff.ReadingIndex })
                .ToListAsync();

            var wasTruncated = words.Count > maxResults;
            if (wasTruncated)
                words = words.Take(maxResults).ToList();

            var count = words.Count(w => !excludedKeys.Contains(WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex)));
            return (count, wasTruncated);
        }

        return (await query.CountAsync(), false);
    }

    /// <summary>Depends only on the subscription mix, not the user, so every holder of the same sets shares one result.</summary>
    public async Task<(int Mastered, int Blacklisted)> CountGlobalDynamicSetForms(int? minFreq, int? maxFreq, string? posFilter,
        bool excludeKana, FrequencyScope scope, UserWordSets wordSets)
    {
        if (wordSets.IsEmpty) return (0, 0);

        if (scope.FrequencyListId.HasValue)
        {
            var entries = await ResolveListWords(scope.FrequencyListId.Value, minFreq, maxFreq, posFilter, excludeKana);
            int listMastered = 0, listBlacklisted = 0;
            foreach (var key in FrequencyListBlobPacker.ToKeySet(entries))
            {
                if (!wordSets.TryGetState(key, out var state)) continue;
                if (state == WordSetStateType.Mastered) listMastered++;
                else listBlacklisted++;
            }

            return (listMastered, listBlacklisted);
        }

        var cacheKey = $"gd-setforms:{wordSets.CacheKey}:{minFreq}:{maxFreq}:{posFilter}:{excludeKana}:{scope.MediaType}";
        if (memoryCache.TryGetValue(cacheKey, out (int Mastered, int Blacklisted) cached))
            return cached;

        var allSetIds = wordSets.Sets.Select(s => s.SetId).ToList();
        var masteredSetIds = wordSets.Sets.Where(s => s.State == WordSetStateType.Mastered).Select(s => s.SetId).ToList();

        var query = BuildGlobalFrequencyQuery(minFreq, maxFreq, posFilter, scope.MediaType);
        if (excludeKana)
            query = query.Where(wff => context.WordForms
                .Any(wf => wf.WordId == wff.WordId && wf.ReadingIndex == wff.ReadingIndex && wf.FormType != JmDictFormType.KanaForm));

        Task<int> CountInSets(List<int> setIds)
            => query.CountAsync(wff => context.WordSetMembers.Any(m => setIds.Contains(m.SetId) &&
                                                                        m.WordId == wff.WordId &&
                                                                        m.ReadingIndex == wff.ReadingIndex));

        var inAnySet = await CountInSets(allSetIds);
        var mastered = masteredSetIds.Count == 0 ? 0
            : masteredSetIds.Count == allSetIds.Count ? inAnySet
            : await CountInSets(masteredSetIds);
        var blacklisted = inAnySet - mastered;

        memoryCache.Set(cacheKey, (mastered, blacklisted), TimeSpan.FromHours(1));
        return (mastered, blacklisted);
    }

    /// <summary>Must apply the same rank, kana and POS tests the study-deck stats apply per card, or the shadow subtraction drifts.</summary>
    public async Task<IReadOnlyDictionary<VocabularyTier, int>> CountGlobalDynamicTiers(int? minFreq, int? maxFreq, string? posFilter,
        bool excludeKana, FrequencyScope scope, RedundantTiers redundantTiers)
    {
        var tiers = redundantTiers.SetDriven;
        if (tiers.Count == 0) return FrozenDictionary<VocabularyTier, int>.Empty;

        DateTime? listStamp = null;
        if (scope.FrequencyListId.HasValue)
        {
            listStamp = await GetListStamp(scope.FrequencyListId.Value);
            if (listStamp == null) return FrozenDictionary<VocabularyTier, int>.Empty;
        }

        var cacheKey = $"gd-tiers:{redundantTiers.SetDrivenCacheKey}:{minFreq}:{maxFreq}:{posFilter}:{excludeKana}:{scope.MediaType}:" +
                       $"{scope.FrequencyListId}:{listStamp?.Ticks}";
        if (memoryCache.TryGetValue(cacheKey, out IReadOnlyDictionary<VocabularyTier, int>? cached) && cached != null)
            return cached;

        var wordIds = tiers.Keys.Select(k => WordFormHelper.DecodeWordKey(k).WordId).Distinct().ToList();
        var ranks = await GetFrequencyRanks(wordIds, scope);
        var kanaKeys = excludeKana ? await WordFormHelper.GetKanaFormKeys(context, wordIds) : null;
        var posWordIds = await WordFormHelper.GetPosMatchedWordIds(context, posFilter, wordIds);

        var counts = new Dictionary<VocabularyTier, int>();
        foreach (var (key, tier) in tiers)
        {
            var (wordId, readingIndex) = WordFormHelper.DecodeWordKey(key);
            if (!ranks.TryGetValue((wordId, readingIndex), out var rank)) continue;
            if (minFreq.HasValue && rank < minFreq.Value) continue;
            if (maxFreq.HasValue && rank > maxFreq.Value) continue;
            if (kanaKeys != null && kanaKeys.Contains(key)) continue;
            if (posWordIds != null && !posWordIds.Contains(wordId)) continue;
            counts[tier] = counts.GetValueOrDefault(tier) + 1;
        }

        memoryCache.Set(cacheKey, (IReadOnlyDictionary<VocabularyTier, int>)counts, TimeSpan.FromHours(1));
        return counts;
    }

     public async Task<(int Count, HashSet<long> WordKeys)> CountDeckWords(DeckWordResolveRequest request, bool excludeKana,
                                                                          HashSet<long>? globalFrequencyKeys = null)
    {
        var (source, downloadType, order, minFrequency, maxFrequency,
            excludeMatureMasteredBlacklisted, excludeAllTrackedWords,
            targetPercentage, minOccurrences, maxOccurrences, posFilter, startFromKnown, bandSource, _) = request;

        var query = QuerySource(source);

        switch (downloadType)
        {
            case DeckDownloadType.Full:
                break;
            case DeckDownloadType.TopGlobalFrequency:
                if (globalFrequencyKeys == null)
                    query = ApplyFrequencyRankFilter(query, minFrequency, maxFrequency, bandSource);
                break;
            case DeckDownloadType.TopDeckFrequency:
                query = ThenByGlobalRank(query.OrderByDescending(dw => dw.Occurrences))
                        .Skip(minFrequency)
                        .Take(maxFrequency - minFrequency);
                break;
            case DeckDownloadType.TopChronological:
                query = query.OrderBy(dw => dw.DeckWordId)
                             .Skip(minFrequency)
                             .Take(maxFrequency - minFrequency);
                break;
            case DeckDownloadType.OccurrenceCount:
                if (minOccurrences.HasValue)
                    query = query.Where(dw => dw.Occurrences >= minOccurrences.Value);
                if (maxOccurrences.HasValue)
                    query = query.Where(dw => dw.Occurrences <= maxOccurrences.Value);
                break;
            default:
                return (0, []);
        }

        if (excludeKana)
            query = query.Where(dw => context.WordForms
                .Any(wf => wf.WordId == dw.WordId && wf.ReadingIndex == (short)dw.ReadingIndex && wf.FormType != JmDictFormType.KanaForm));

        if (!string.IsNullOrEmpty(posFilter))
        {
            var posTags = JsonSerializer.Deserialize<string[]>(posFilter);
            if (posTags is { Length: > 0 })
            {
                var wordIdsWithPos = context.JMDictWords.AsNoTracking()
                    .Where(w => w.PartsOfSpeech.Any(p => posTags.Contains(p)));
                query = query.Where(dw => wordIdsWithPos.Any(w => w.WordId == dw.WordId));
            }
        }

        var pairs = await query
            .Select(dw => new { dw.WordId, dw.ReadingIndex })
            .ToListAsync();

        if ((excludeMatureMasteredBlacklisted || excludeAllTrackedWords) && currentUserService.IsAuthenticated)
        {
            var wordKeys = pairs.Select(p => (p.WordId, p.ReadingIndex)).ToList();
            var knownStates = await currentUserService.GetKnownWordsState(wordKeys);

            pairs = pairs
                .Where(p => !ShouldExcludeWord((p.WordId, p.ReadingIndex), knownStates,
                    excludeMatureMasteredBlacklisted, excludeAllTrackedWords))
                .ToList();
        }

        var keySet = pairs.Select(p => WordFormHelper.EncodeWordKey(p.WordId, p.ReadingIndex)).ToHashSet();

        if (globalFrequencyKeys != null && downloadType == DeckDownloadType.TopGlobalFrequency)
            keySet.IntersectWith(globalFrequencyKeys);

        return (keySet.Count, keySet);
    }

    private static bool ShouldExcludeWord(
        (int WordId, byte ReadingIndex) key,
        Dictionary<(int WordId, byte ReadingIndex), List<KnownState>> knownStates,
        bool excludeMatureMasteredBlacklisted,
        bool excludeAllTrackedWords)
    {
        if (!knownStates.TryGetValue(key, out var states))
            return false;
        if (excludeAllTrackedWords && states.Any(s => s != KnownState.New))
            return true;
        if (excludeMatureMasteredBlacklisted &&
            states.Any(s => s is KnownState.Mastered or KnownState.Blacklisted or KnownState.Mature))
            return true;
        return false;
    }

    public async Task<(int Count, HashSet<long> WordKeys)> CountTargetCoverageWords(DeckWordSource source, float targetPercentage, bool excludeKana, string? posFilter = null, bool startFromKnown = false)
    {
        if (!currentUserService.IsAuthenticated)
            return (0, []);

        var deckWordsQuery = QuerySource(source);
        var eligibleWordIds = await LoadPosEligibleWordIds(deckWordsQuery, posFilter);

        var allDeckWordsUnordered = await deckWordsQuery
            .Select(dw => new { dw.WordId, dw.ReadingIndex, dw.Occurrences })
            .ToListAsync();

        var coverageRanks = await LoadTieBreakRanks(allDeckWordsUnordered.Select(dw => dw.WordId));

        var allDeckWords = allDeckWordsUnordered
            .OrderByDescending(dw => dw.Occurrences)
            .ThenBy(dw => TieBreakRank(coverageRanks, dw.WordId, dw.ReadingIndex))
            .ThenBy(dw => dw.WordId)
            .ThenBy(dw => dw.ReadingIndex)
            .ToList();

        int totalOccurrences = await TotalOccurrences(source);

        var keysWithOccurrences = allDeckWords
            .Select(dw => (Key: WordFormHelper.EncodeWordKey(dw.WordId, dw.ReadingIndex), dw.Occurrences))
            .ToList();

        HashSet<long>? knownKeysSet = null;
        if (startFromKnown)
        {
            var coverageWordKeys = allDeckWords.Select(dw => (dw.WordId, dw.ReadingIndex)).ToList();
            var coverageStates = await currentUserService.GetKnownWordsState(coverageWordKeys);
            knownKeysSet = coverageStates
                .Where(kvp => kvp.Value.Any(s => s is KnownState.Mastered or KnownState.Blacklisted or KnownState.Mature))
                .Select(kvp => WordFormHelper.EncodeWordKey(kvp.Key.WordId, kvp.Key.ReadingIndex))
                .ToHashSet();
        }

        var resultKeys = CollectCoverageKeys(keysWithOccurrences, knownKeysSet, totalOccurrences, targetPercentage, startFromKnown,
                                             eligibleWordIds);

        if (excludeKana)
        {
            var wordIds = resultKeys.Select(k => (int)(k >> 8)).Distinct();
            var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(context, wordIds);
            if (kanaFormKeys.Count > 0)
                resultKeys.RemoveWhere(k => kanaFormKeys.Contains(k));
        }

        return (resultKeys.Count, resultKeys);
    }

    public async Task<(int Count, HashSet<long> WordKeys)> CountStaticDeckWords(int studyDeckId, bool excludeKana,
        bool excludeMatureMasteredBlacklisted = false, bool excludeAllTrackedWords = false)
    {
        IQueryable<UserStudyDeckWord> query = userContext.UserStudyDeckWords
            .AsNoTracking()
            .Where(w => w.UserStudyDeckId == studyDeckId);

        if (excludeKana)
            query = query.Where(w => context.WordForms
                .Any(wf => wf.WordId == w.WordId && wf.ReadingIndex == w.ReadingIndex && wf.FormType != JmDictFormType.KanaForm));

        var pairs = await query
            .Select(w => new { w.WordId, w.ReadingIndex })
            .ToListAsync();

        var keySet = pairs.Select(p => WordFormHelper.EncodeWordKey(p.WordId, p.ReadingIndex)).ToHashSet();

        var excludedKeys = await BuildExcludedWordKeys(excludeMatureMasteredBlacklisted, excludeAllTrackedWords);
        if (excludedKeys.Count > 0)
            keySet.ExceptWith(excludedKeys);

        return (keySet.Count, keySet);
    }

    private static List<ResolvedWord> FilterExcludedWords(List<ResolvedWord> words, HashSet<long> excludedKeys)
    {
        if (excludedKeys.Count == 0) return words;
        return words.Where(w => !excludedKeys.Contains(WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex))).ToList();
    }

    private async Task<HashSet<long>> BuildExcludedWordKeys(bool excludeMatureMasteredBlacklisted, bool excludeAllTrackedWords)
    {
        if ((!excludeMatureMasteredBlacklisted && !excludeAllTrackedWords) || !currentUserService.IsAuthenticated)
            return [];

        var userId = currentUserService.UserId!;
        var excluded = new HashSet<long>();

        IQueryable<FsrsCard> cardQuery = userContext.WordCards.AsNoTracking()
            .Where(c => c.UserId == userId);

        if (excludeMatureMasteredBlacklisted && !excludeAllTrackedWords)
        {
            cardQuery = cardQuery.Where(c =>
                c.State == FsrsState.Mastered ||
                c.State == FsrsState.Blacklisted ||
                (c.State != FsrsState.New && c.LastReview != null && c.Due >= c.LastReview.Value.AddDays(KnownWordRules.MatureIntervalDays)));
        }

        var cards = await cardQuery
            .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex })
            .ToListAsync();

        foreach (var c in cards)
            excluded.Add(WordFormHelper.EncodeWordKey(c.WordId, (byte)c.ReadingIndex));

        var setStatesQuery = userContext.UserWordSetStates
            .AsNoTracking()
            .Where(uwss => uwss.UserId == userId);

        if (excludeMatureMasteredBlacklisted && !excludeAllTrackedWords)
            setStatesQuery = setStatesQuery.Where(s => s.State == WordSetStateType.Mastered || s.State == WordSetStateType.Blacklisted);

        var relevantSetIds = await setStatesQuery
            .Select(s => s.SetId)
            .ToListAsync();

        if (relevantSetIds.Count > 0)
        {
            var members = await context.WordSetMembers
                .AsNoTracking()
                .Where(wsm => relevantSetIds.Contains(wsm.SetId))
                .Select(wsm => new { wsm.WordId, wsm.ReadingIndex })
                .ToListAsync();

            foreach (var m in members)
            {
                excluded.Add(WordFormHelper.EncodeWordKey(m.WordId, m.ReadingIndex));
            }
        }

        WordFormHelper.ExpandKanaRedundancyKeys(wordFormCache,
            cards.Select(c => (c.WordId, (byte)c.ReadingIndex)),
            excluded);

        return excluded;
    }

    /// Selection ties always rank on the site-wide list so a deck's membership matches across resolve, count and study-deck paths.
    private async Task<Dictionary<(int, short), int>> LoadTieBreakRanks(IEnumerable<int> wordIds)
    {
        return await LoadFormRanks(wordIds.Distinct().ToList(), null);
    }

    private static int TieBreakRank(Dictionary<(int, short), int> ranks, int wordId, byte readingIndex)
    {
        // Rank 0 means unranked, which sorts last rather than first.
        return ranks.TryGetValue((wordId, (short)readingIndex), out var rank) && rank > 0 ? rank : int.MaxValue;
    }

    private static List<DeckWord> CollectCoverageWords(
        List<DeckWord> allWords, HashSet<long> knownKeysSet,
        int totalOccurrences, double targetPercentage, bool startFromKnown, HashSet<int>? eligibleWordIds)
    {
        var keysWithOccurrences = allWords
            .Select(dw => (Key: WordFormHelper.EncodeWordKey(dw.WordId, dw.ReadingIndex), dw.Occurrences))
            .ToList();

        var selectedKeys = CollectCoverageKeys(keysWithOccurrences, knownKeysSet, totalOccurrences, (float)targetPercentage, startFromKnown,
                                               eligibleWordIds);

        var result = new List<DeckWord>(selectedKeys.Count);
        for (int i = 0; i < allWords.Count && result.Count < selectedKeys.Count; i++)
        {
            var key = keysWithOccurrences[i].Key;
            if (selectedKeys.Contains(key))
                result.Add(allWords[i]);
        }
        return result;
    }

    /// <summary>Coverage is measured against the whole deck; <paramref name="eligibleWordIds"/> (null = all) only limits which words may be picked.</summary>
    private static HashSet<long> CollectCoverageKeys(
        List<(long Key, int Occurrences)> items, HashSet<long>? knownKeysSet,
        int totalOccurrences, float targetPercentage, bool startFromKnown, HashSet<int>? eligibleWordIds = null)
    {
        var result = new HashSet<long>();
        bool IsEligible(long key) => eligibleWordIds == null || eligibleWordIds.Contains((int)(key >> 8));
        bool Reached(int cumulative) => (double)cumulative / totalOccurrences * 100 >= targetPercentage;

        if (startFromKnown && knownKeysSet != null)
        {
            int cumulative = 0;
            foreach (var (key, occ) in items)
            {
                if (knownKeysSet.Contains(key))
                    cumulative += occ;
            }

            if (Reached(cumulative))
                return result;

            foreach (var (key, occ) in items)
            {
                if (knownKeysSet.Contains(key) || !IsEligible(key))
                    continue;

                result.Add(key);
                cumulative += occ;
                if (Reached(cumulative))
                    break;
            }
        }
        else
        {
            int cumulative = 0;
            foreach (var (key, occ) in items)
            {
                cumulative += occ;
                if ((knownKeysSet == null || !knownKeysSet.Contains(key)) && IsEligible(key))
                    result.Add(key);
                if (Reached(cumulative))
                    break;
            }
        }

        return result;
    }

    /// <summary>Null when the filter selects no tags.</summary>
    private async Task<HashSet<int>?> LoadPosEligibleWordIds(IQueryable<DeckWord> deckWordsQuery, string? posFilter)
    {
        if (string.IsNullOrEmpty(posFilter))
            return null;

        var posTags = JsonSerializer.Deserialize<string[]>(posFilter);
        if (posTags is not { Length: > 0 })
            return null;

        var wordIdsWithPos = context.JMDictWords.AsNoTracking()
            .Where(w => w.PartsOfSpeech.Any(p => posTags.Contains(p)));
        var ids = await deckWordsQuery
            .Where(dw => wordIdsWithPos.Any(w => w.WordId == dw.WordId))
            .Select(dw => dw.WordId)
            .Distinct()
            .ToListAsync();
        return ids.ToHashSet();
    }
}

using System.Collections.Concurrent;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Utils;
using Jiten.Parser.Data.Redis;
using Jiten.Parser.Diagnostics;
using Jiten.Parser.Scoring;
using StackExchange.Redis;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        // Narrower than IsNumeralChar: runs containing 万/億/兆 must still shatter so those survive as standalone words.
        private const string NumeralKanji = "一二三四五六七八九十百千〇零";

        private static readonly Dictionary<char, int> NumberUnitWordIds = new()
        {
            ['百'] = 1488000, ['千'] = 1388740, ['万'] = 1584460, ['億'] = 1182620, ['兆'] = 1427430
        };

        private static async Task<List<(DeckWord? word, int? margin)>> ProcessWordsInBatches(
            List<WordInfo> words,
            Deconjugator deconjugator,
            int batchSize = 1000,
            ParserDiagnostics? diagnostics = null,
            Dictionary<string, DeckDictionaryEntry>? dictionaryEntriesBySurface = null)
        {
            List<(DeckWord? word, int? margin)> allProcessedWords = new();

            for (int i = 0; i < words.Count; i += batchSize)
            {
                var batch = words.GetRange(i, Math.Min(batchSize, words.Count - i));
                var batchWordCache = new ConcurrentDictionary<int, JmDictWord>();
                using var loadFailed = new CancellationTokenSource();

                var batchResults = UseCache && diagnostics == null
                    ? await ProcessBatchWithCache(batch, deconjugator, batchWordCache, loadFailed)
                    : await Task.WhenAll(batch.Select(word => word.IsDiscoveredName
                        ? Task.FromResult(ProcessWordResult.FilteredOut)
                        : ProcessWord(word, deconjugator, loadFailed, null, diagnostics, batchWordCache)));

                if (UseCache && diagnostics == null)
                {
                    try
                    {
                        var cacheEntries = new List<(DeckWordCacheKey key, DeckWord word)>();
                        foreach (var result in batchResults)
                        {
                            if (result is { CacheKey: not null, CacheWord: not null })
                                cacheEntries.Add((result.CacheKey, result.CacheWord));
                        }

                        if (cacheEntries.Count > 0)
                            await DeckWordCache.SetManyAsync(cacheEntries, CommandFlags.FireAndForget);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Warning] Failed to batch-write DeckWordCache: {ex.Message}");
                    }
                }

                for (int j = 0; j < batch.Count; j++)
                {
                    var result = batchResults[j];
                    var surface = batch[j].Text;

                    if (batch[j].IsDiscoveredName)
                    {
                        var nameWord = await ResolveAsNameEntry(surface, batchWordCache);
                        allProcessedWords.Add(nameWord != null ? (nameWord, int.MaxValue) : (null, null));
                        continue;
                    }

                    if (dictionaryEntriesBySurface != null &&
                        dictionaryEntriesBySurface.TryGetValue(surface, out var dictEntry))
                    {
                        bool shouldOverride = !IsRiskyNameEntry(surface) || batch[j].IsPersonNameContext;
                        var overrideWord = shouldOverride ? dictEntry.EntryType switch
                        {
                            DeckDictionaryEntryType.Name or DeckDictionaryEntryType.DiscoveredName =>
                                await ResolveAsNameEntry(surface, batchWordCache),
                            _ => null
                        } : null;

                        if (overrideWord != null)
                        {
                            allProcessedWords.Add((overrideWord, int.MaxValue));
                            continue;
                        }
                    }

                    // An all-kanji-numeral surface is a number, never a JMnedict name (二千, 四万); unlike NumeralKanji, 万 counts.
                    if (result.Word != null && surface.Length >= 2
                        && surface.All(c => NumeralKanji.Contains(c) || c is '万' or '億' or '兆')
                        && WordMeta.TryGetValue(result.Word.WordId, out var numeralNameMeta)
                        && numeralNameMeta.Pos.Length > 0
                        && numeralNameMeta.Pos.All(p => p is PartOfSpeech.Name or PartOfSpeech.Unknown))
                    {
                        allProcessedWords.Add((null, null));
                        continue;
                    }

                    allProcessedWords.Add((result.Word, result.Margin));
                }
            }

            return allProcessedWords;
        }

        /// <summary>Process-local cache hits resolve inline; misses and pinned words go through ProcessWord in their original relative order.</summary>
        private static async Task<ProcessWordResult[]> ProcessBatchWithCache(List<WordInfo> batch, Deconjugator deconjugator,
                                                                             ConcurrentDictionary<int, JmDictWord> batchWordCache,
                                                                             CancellationTokenSource loadFailed)
        {
            var results = new ProcessWordResult[batch.Count];
            var localHits = new DeckWord?[batch.Count];
            var uncached = new List<int>();
            var missKeys = new List<DeckWordCacheKey>();

            for (int j = 0; j < batch.Count; j++)
            {
                var wordInfo = batch[j];
                if (wordInfo.IsDiscoveredName || IsNumberOrSingleLetter(wordInfo.Text))
                {
                    results[j] = ProcessWordResult.FilteredOut;
                    continue;
                }

                if (!IsPinned(wordInfo))
                {
                    var key = BuildCacheKey(wordInfo);
                    if (!DeckWordCache.TryGetShared(key, out var shared))
                        missKeys.Add(key);
                    else if (shared!.WordId != -1)
                    {
                        localHits[j] = shared;
                        continue;
                    }
                }

                uncached.Add(j);
            }

            var missTask = missKeys.Count > 0 ? DeckWordCache.GetManyAsync(missKeys) : null;

            for (int j = 0; j < batch.Count; j++)
            {
                if (localHits[j] is { } shared)
                    results[j] = ResolvedFromCache(batch[j], shared);
            }

            Dictionary<DeckWordCacheKey, DeckWord?>? prefetchedCache = null;
            try
            {
                prefetchedCache = missTask != null ? await missTask : new Dictionary<DeckWordCacheKey, DeckWord?>();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Warning] Failed to pre-fetch DeckWordCache: {ex.Message}");
            }

            var uncachedResults = await Task.WhenAll(uncached.Select(j => ProcessWord(batch[j], deconjugator, loadFailed, prefetchedCache, null, batchWordCache)));
            for (int k = 0; k < uncached.Count; k++)
                results[uncached[k]] = uncachedResults[k];

            return results;
        }

        /// <summary>Only reads <paramref name="cached"/>, which may be the cache's shared stored instance.</summary>
        private static ProcessWordResult ResolvedFromCache(WordInfo wordInfo, DeckWord cached)
        {
            var resolved = new DeckWord
                           {
                               WordId = cached.WordId, OriginalText = wordInfo.Text,
                               ReadingIndex = cached.ReadingIndex,
                               PartsOfSpeech = new List<PartOfSpeech>(cached.PartsOfSpeech), Origin = cached.Origin,
                               SudachiReading = wordInfo.Reading,
                               SudachiPartOfSpeech = wordInfo.PartOfSpeech
                           };
            resolved.CopyConjugationsFrom(cached);
            return ProcessWordResult.FromResolved(resolved, margin: cached.CachedMargin);
        }

        private static DeckWordCacheKey BuildCacheKey(WordInfo wordInfo) =>
            new(wordInfo.Text, wordInfo.PartOfSpeech, wordInfo.DictionaryForm, wordInfo.NormalizedForm, CacheKeyReading(wordInfo),
                wordInfo.IsPersonNameContext,
                PosMapper.IsNameLikeSudachiNoun(wordInfo.PartOfSpeech, wordInfo.PartOfSpeechSection1,
                                                wordInfo.PartOfSpeechSection2, wordInfo.PartOfSpeechSection3),
                wordInfo.IsImperative);

        /// <summary>The cache key has no pin context (帽子のツバ→鍔 and ツバを飲む→唾 share a key), so pinned words skip the cache.</summary>
        private static bool IsPinned(WordInfo wordInfo) =>
            wordInfo.PreMatchedWordId != null || wordInfo.PreMatchedCandidateWordIds != null;

        /// <summary>char.IsDigit rather than IsAsciiDigit: full-width digits are numbers too.</summary>
        private static bool IsNumberOrSingleLetter(string text)
        {
            var core = text.AsSpan().TrimEnd('ー');
            if (core.Length == 0)
                return false;
            if (core.Length == 1 && core[0].IsAsciiOrFullWidthLetter())
                return true;
            foreach (var c in core)
            {
                if (!char.IsDigit(c))
                    return false;
            }

            return true;
        }

        private static readonly SemaphoreSlim _processSemaphore = new SemaphoreSlim(100, 100);

        private enum ProcessWordStatus
        {
            Resolved,
            FilteredOut,
            Unresolved
        }

        private readonly struct ProcessWordResult
        {
            private ProcessWordResult(ProcessWordStatus status, DeckWord? word = null,
                                      DeckWordCacheKey? cacheKey = null, DeckWord? cacheWord = null,
                                      int? margin = null)
            {
                Status = status;
                Word = word;
                CacheKey = cacheKey;
                CacheWord = cacheWord;
                Margin = margin;
            }

            public ProcessWordStatus Status { get; }
            public DeckWord? Word { get; }
            public DeckWordCacheKey? CacheKey { get; }
            public DeckWord? CacheWord { get; }
            public int? Margin { get; }

            public static ProcessWordResult FromResolved(DeckWord word, DeckWordCacheKey? cacheKey = null,
                                                         DeckWord? cacheWord = null, int? margin = null)
                => new(ProcessWordStatus.Resolved, word, cacheKey, cacheWord, margin);

            public static ProcessWordResult FilteredOut { get; } = new(ProcessWordStatus.FilteredOut);
            public static ProcessWordResult Unresolved { get; } = new(ProcessWordStatus.Unresolved);
        }

        /// <summary>A reclassified suffix keys on its Sudachi reading, which noun-vs-verb arbitration weighs (上 ジョウ vs ウエ).</summary>
        private static string CacheKeyReading(WordInfo wordInfo) =>
            string.IsNullOrEmpty(wordInfo.Reading) ? wordInfo.SuffixReading ?? string.Empty : wordInfo.Reading;

        /// <summary>A failed load cancels <paramref name="loadFailed"/>, so the batch's queued words stop instead of each waiting out a dead database.</summary>
        private static async Task<ProcessWordResult> ProcessWord(WordInfo wordInfo, Deconjugator deconjugator,
                                                                 CancellationTokenSource loadFailed,
                                                                 Dictionary<DeckWordCacheKey, DeckWord?>? prefetchedCache = null,
                                                                 ParserDiagnostics? diagnostics = null,
                                                                 ConcurrentDictionary<int, JmDictWord>? batchWordCache = null)
        {

            await _processSemaphore.WaitAsync();

            try
            {
                loadFailed.Token.ThrowIfCancellationRequested();

                if (IsNumberOrSingleLetter(wordInfo.Text))
                    return ProcessWordResult.FilteredOut;

                var cacheKey = BuildCacheKey(wordInfo);
                var isNameLikeSudachiNoun = cacheKey.IsNameLikeSudachiNoun;
                bool hasPin = IsPinned(wordInfo);

                if (UseCache && diagnostics == null && !hasPin)
                {
                    try
                    {
                        DeckWord? cachedWord = null;
                        if (prefetchedCache != null)
                            prefetchedCache.TryGetValue(cacheKey, out cachedWord);
                        else
                            cachedWord = await DeckWordCache.GetAsync(cacheKey);

                        if (cachedWord != null && cachedWord.WordId != -1)
                            return ResolvedFromCache(wordInfo, cachedWord);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Warning] Failed to read from DeckWordCache: {ex.Message}");
                    }
                }

                DeckWord? processedWord = null;
                int? resolvedMargin = null;

                // Captured before the escalation chain rewrites the POS; gates POS-relaxed lookups for exclamations.
                wordInfo.IsKanaExclamation =
                    wordInfo.PartOfSpeech is PartOfSpeech.Interjection or PartOfSpeech.Filler
                    && JapaneseTextHelper.IsAllKana(wordInfo.Text);
                wordInfo.IsKatakanaNounSurface =
                    wordInfo.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                    && JapaneseTextHelper.IsAllKatakana(wordInfo.Text);
                bool isProcessed = false;
                int attemptCount = 0;
                const int maxAttempts = 3;

                var baseWord = wordInfo.Text;
                do
                {
                    attemptCount++;
                    try
                    {
                        // A resegmentation pin also carries PreMatchedCandidateWordIds and goes through the full scorer.
                        if (wordInfo.PreMatchedWordId.HasValue
                            && wordInfo.PreMatchedCandidateWordIds == null)
                        {
                            var preMatched = await TryResolvePreMatched(wordInfo, batchWordCache);
                            if (preMatched != null)
                            {
                                processedWord = preMatched;
                                resolvedMargin = ScoringPolicy.HighConfidenceThreshold;
                                break;
                            }
                        }

                        if (wordInfo.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.IAdjective or PartOfSpeech.Auxiliary
                                or PartOfSpeech.NaAdjective or PartOfSpeech.Expression ||
                            wordInfo.PartOfSpeechSection1 is PartOfSpeechSection.Adjectival)
                        {
                            var verbResult = await DeconjugateVerbOrAdjective(wordInfo, deconjugator, diagnostics, batchWordCache);
                            if (!verbResult.success || verbResult.word == null)
                            {
                                // A noun misparsed as a verb/adjective (お祭り).
                                var nounResult = await DeconjugateWord(wordInfo, diagnostics, batchWordCache);
                                processedWord = nounResult.word;
                                resolvedMargin = nounResult.margin;
                            }
                            else
                            {
                                processedWord = verbResult.word;
                                resolvedMargin = verbResult.margin;
                            }
                        }
                        else
                        {
                            var nounResult = await DeconjugateWord(wordInfo, diagnostics, batchWordCache);
                            if (!nounResult.success || nounResult.word == null)
                            {
                                var verbResult = await ResolveByPosEscalation(wordInfo, deconjugator, diagnostics, batchWordCache);
                                processedWord = verbResult.word;
                                resolvedMargin = verbResult.margin;
                            }
                            else if (wordInfo.PartOfSpeech is PartOfSpeech.Pronoun or PartOfSpeech.Conjunction
                                     or PartOfSpeech.Interjection or PartOfSpeech.Particle or PartOfSpeech.Adverb
                                     or PartOfSpeech.NaAdjective or PartOfSpeech.Suffix or PartOfSpeech.NounSuffix
                                     or PartOfSpeech.PrenounAdjectival or PartOfSpeech.Prefix)
                            {
                                processedWord = nounResult.word;
                                resolvedMargin = nounResult.margin;
                            }
                            else
                            {
                                (processedWord, resolvedMargin) = await ArbitrateNounVsVerbStem(
                                    wordInfo, nounResult, isNameLikeSudachiNoun, deconjugator, diagnostics, batchWordCache);
                            }
                        }

                        if (processedWord != null && IsKanaCollisionResolution(processedWord, wordInfo, baseWord))
                        {
                            processedWord = null;
                            resolvedMargin = null;
                        }

                        if (processedWord != null)
                        {
                            if (wordInfo.Text != baseWord)
                                diagnostics?.LogParserEvent(
                                    "ProcessWord", "variant-resolved", [baseWord], [wordInfo.Text],
                                    $"resolved after fallback text mutation (WordId={processedWord.WordId})");

                            processedWord.OriginalText = baseWord;
                            break;
                        }

                        var mutatedText = NextSurfaceMutation(wordInfo, baseWord);
                        if (mutatedText != null)
                            wordInfo.Text = mutatedText;
                        else
                            isProcessed = true;

                        if (attemptCount >= maxAttempts)
                        {
                            isProcessed = true;
                        }
                    }
                    catch (Exception ex) when (ex is not DictionaryLoadException)
                    {
                        Console.WriteLine($"[Error] Failed to process word '{wordInfo.Text}': {ex.Message}");
                        isProcessed = true;
                    }
                } while (!isProcessed);

                // WordInfo is shared with example sentence extraction and diagnostics.
                wordInfo.Text = baseWord;

                if (processedWord != null && (wordInfo.PreMatchedWordId == null || wordInfo.PreMatchedCandidateWordIds != null))
                {
                    var geminationRetry = await TryGeminationCollapseRetry(wordInfo, processedWord, baseWord,
                                                                           deconjugator, diagnostics, batchWordCache);
                    if (geminationRetry != null)
                        (processedWord, resolvedMargin) = geminationRetry.Value;
                }

                if (processedWord == null)
                {
                    diagnostics?.RunSummary.IncrementUnresolvedTokenCount();
                    return ProcessWordResult.Unresolved;
                }

                processedWord.SudachiReading = wordInfo.Reading;
                processedWord.SudachiPartOfSpeech = wordInfo.PartOfSpeech;

                if (!UseCache || hasPin)
                    return ProcessWordResult.FromResolved(processedWord, margin: resolvedMargin);

                var cacheWord = new DeckWord
                                {
                                    WordId = processedWord.WordId, OriginalText = processedWord.OriginalText,
                                    ReadingIndex = processedWord.ReadingIndex, Conjugations = processedWord.Conjugations,
                                    PartsOfSpeech = processedWord.PartsOfSpeech, Origin = processedWord.Origin,
                                    CachedMargin = resolvedMargin
                                };

                return ProcessWordResult.FromResolved(processedWord, cacheKey, cacheWord, resolvedMargin);
            }
            catch (DictionaryLoadException)
            {
                loadFailed.Cancel();
                throw;
            }
            finally
            {
                _processSemaphore.Release();
            }
        }

        private static async Task<DeckWord?> TryResolvePreMatched(WordInfo wordInfo,
                                                                  ConcurrentDictionary<int, JmDictWord>? batchWordCache)
        {
            var preMatchedWordId = wordInfo.PreMatchedWordId!.Value;
            var wordCache = await GetWordsWithCache([preMatchedWordId], batchWordCache);
            if (!wordCache.TryGetValue(preMatchedWordId, out var preMatchedWord))
                return null;

            // Surface first: DictionaryForm may be a kanji homograph set only for cache-keying (いける→生ける).
            // DictionaryForm is the fallback when the surface isn't a form of the word (食べた→食べる).
            var surface = wordInfo.Text;
            byte readingIndex;
            if (wordInfo.PreMatchedReadingIndex.HasValue)
            {
                readingIndex = wordInfo.PreMatchedReadingIndex.Value;
            }
            else
            {
                readingIndex = GetBestReadingIndex(preMatchedWord, surface, wordInfo.Reading);
                if (readingIndex == 255 && !string.IsNullOrEmpty(wordInfo.DictionaryForm)
                    && wordInfo.DictionaryForm != surface)
                    readingIndex = GetBestReadingIndex(preMatchedWord, wordInfo.DictionaryForm, wordInfo.Reading);
                // Mixed-script pins (憎みあう) match no written form: try NormalizedForm (憎み合う), then reading 0, never 255.
                // Skipped when (WordId, 0) is an excluded misparse, which the filter would silently drop.
                if (readingIndex == 255 && !string.IsNullOrEmpty(wordInfo.NormalizedForm)
                    && wordInfo.NormalizedForm != surface
                    && wordInfo.NormalizedForm != wordInfo.DictionaryForm)
                    readingIndex = GetBestReadingIndex(preMatchedWord, wordInfo.NormalizedForm, wordInfo.Reading);
                if (readingIndex == 255 && !ExcludedMisparses.Contains((preMatchedWordId, (byte)0)))
                    readingIndex = 0;
            }

            return new DeckWord
                   {
                       WordId = preMatchedWordId, ReadingIndex = readingIndex,
                       OriginalText = wordInfo.Text,
                       Conjugations = wordInfo.PreMatchedConjugations?.ToList() ?? [],
                       PartsOfSpeech = [..preMatchedWord.CachedPOS], Origin = preMatchedWord.Origin
                   };
        }

        // Retry POS order when Sudachi's POS resolved nothing; its mistags (らしく as noun, 朧気 as name) resolve under another.
        private static readonly (PartOfSpeech pos, bool directLookupFirst, bool deconjugateAfter)[] PosEscalationLadder =
        [
            (PartOfSpeech.Verb, false, true),
            (PartOfSpeech.IAdjective, false, true),
            (PartOfSpeech.NaAdjective, true, true),
            (PartOfSpeech.Interjection, true, false),
        ];

        private static async Task<(bool success, DeckWord? word, int? margin)>
            ResolveByPosEscalation(WordInfo wordInfo, Deconjugator deconjugator,
                                   ParserDiagnostics? diagnostics, ConcurrentDictionary<int, JmDictWord>? batchWordCache)
        {
            var verbResult = await DeconjugateVerbOrAdjective(wordInfo, deconjugator, diagnostics, batchWordCache);

            var oldPos = wordInfo.PartOfSpeech;
            foreach (var (pos, directLookupFirst, deconjugateAfter) in PosEscalationLadder)
            {
                if (verbResult is { success: true, word: not null })
                    break;

                wordInfo.PartOfSpeech = pos;
                if (directLookupFirst)
                {
                    var direct = await DeconjugateWord(wordInfo, diagnostics, batchWordCache);
                    if (direct is { success: true, word: not null })
                    {
                        verbResult = (true, direct.word, direct.margin);
                        continue;
                    }
                }

                if (deconjugateAfter)
                    verbResult = await DeconjugateVerbOrAdjective(wordInfo, deconjugator, diagnostics, batchWordCache);
            }

            wordInfo.PartOfSpeech = oldPos;
            return verbResult;
        }

        // Noun-tagged tokens may be verb stems (抱え: rare noun "armful" or 連用形 of 抱える), so both readings compete.
        private static async Task<(DeckWord? word, int? margin)> ArbitrateNounVsVerbStem(
            WordInfo wordInfo,
            (bool success, DeckWord? word, int? margin) nounResult,
            bool isNameLikeSudachiNoun, Deconjugator deconjugator,
            ParserDiagnostics? diagnostics, ConcurrentDictionary<int, JmDictWord>? batchWordCache)
        {
            DeckWord? processedWord;
            int? resolvedMargin;

            var savedPos = wordInfo.PartOfSpeech;
            wordInfo.PartOfSpeech = PartOfSpeech.Verb;
            var verbFallback = await DeconjugateVerbOrAdjective(wordInfo, deconjugator, diagnostics, batchWordCache);
            wordInfo.PartOfSpeech = savedPos;

            // A bare kanji is never a whole i-adjective form (孝|宏 is a name, not 宏い); clipped 寒っ is repaired upstream.
            if (verbFallback.word is { } adjFallback
                && wordInfo.Text.All(JapaneseTextHelper.IsKanji)
                && adjFallback.PartsOfSpeech.Contains(PartOfSpeech.IAdjective)
                && !adjFallback.PartsOfSpeech.Contains(PartOfSpeech.Verb))
                verbFallback = (false, null, null);

            // Bare ichidan stems have no ending to deconjugate, so look up surface+る directly (抱え → 抱える).
            if (nounResult.word != null &&
                (!verbFallback.success || verbFallback.word == null ||
                 verbFallback.word.WordId == nounResult.word.WordId))
            {
                var surfaceHira = KanaConverter.ToHiragana(wordInfo.Text,
                                                           convertLongVowelMark: false);
                var ruText = surfaceHira + "る";
                if (_lookups.TryGetValue(ruText, out List<int>? ruIds))
                {
                    var ruWordCache = await GetWordsWithCache(ruIds, batchWordCache);
                    bool isKanaForStem = JapaneseTextHelper.IsAllKana(wordInfo.Text);
                    JmDictWord? bestV1 = null;
                    foreach (var (_, ruWord) in ruWordCache)
                    {
                        if (ruWord.PartsOfSpeech.Any(p => p is "v1" or "v1-s") &&
                            (bestV1 == null ||
                             ruWord.GetPriorityScore(isKanaForStem) > bestV1.GetPriorityScore(isKanaForStem)))
                            bestV1 = ruWord;
                    }

                    if (bestV1 != null)
                    {
                        // The stem (抱え) isn't one of 抱える's forms, so match the kana form minus る.
                        var stemHira = KanaConverter.ToHiragana(wordInfo.Text, convertLongVowelMark: false);
                        var stemReadingIndex = bestV1.Forms
                                                     .Where(f => f.FormType == JmDictFormType.KanaForm &&
                                                                 KanaConverter.ToHiragana(f.Text,
                                                                     convertLongVowelMark: false) ==
                                                                 stemHira + "る")
                                                     .Select(f => (byte)f.ReadingIndex)
                                                     .DefaultIfEmpty((byte)0)
                                                     .First();
                        verbFallback = (
                            true,
                            new DeckWord
                            {
                                WordId = bestV1.WordId, OriginalText = wordInfo.Text,
                                ReadingIndex = stemReadingIndex,
                                Conjugations = ["continuative"], PartsOfSpeech = [..bestV1.CachedPOS],
                                Origin = bestV1.Origin
                            }, (int?)null);
                    }
                }
            }

            bool nounIsPureNameEntry = nounResult.word != null &&
                                       nounResult.word.PartsOfSpeech.All(p => p is PartOfSpeech.Name
                                                                             or PartOfSpeech.Unknown);
            if ((wordInfo.IsPersonNameContext || isNameLikeSudachiNoun) && nounIsPureNameEntry)
            {
                processedWord = nounResult.word;
                resolvedMargin = nounResult.margin;
            }
            else if (verbFallback is { success: true, word: not null } && nounResult.word != null)
            {
                var bothCache = await GetWordsWithCache(
                                                                [nounResult.word.WordId, verbFallback.word.WordId], batchWordCache);
                if (bothCache.TryGetValue(nounResult.word.WordId, out var nounEntry) &&
                    bothCache.TryGetValue(verbFallback.word.WordId, out var verbEntry))
                {
                    bool isKana = JapaneseTextHelper.IsAllKana(wordInfo.Text);

                    // Same word-level scorers as the main scorer so archaic penalties and copula boosts agree.
                    int NounVerbScore(JmDictWord word, byte readingIndex)
                    {
                        var form = word.Forms.FirstOrDefault(f => (byte)f.ReadingIndex == readingIndex)
                                   ?? word.Forms.FirstOrDefault();
                        if (form == null) return 0;
                        var candidate = new FormCandidate(word, form, readingIndex, form.Text, null);
                        return WordPriorityScorer.Score(candidate, isNameContext: false, isArchaicSentence: false,
                                                        ArchaicPosTypes)
                               + EntryPriorityScorer.Score(candidate);
                    }

                    var reading = string.IsNullOrEmpty(wordInfo.Reading) ? wordInfo.SuffixReading : wordInfo.Reading;
                    bool nounReadingMatch = !string.IsNullOrEmpty(reading) &&
                                            FormCandidateFactory.HasKanaReadingMatch(nounEntry, reading);
                    bool verbReadingMatch = !string.IsNullOrEmpty(reading) &&
                                            FormCandidateFactory.HasKanaReadingMatch(verbEntry, reading,
                                                allowStemMatch: true);
                    bool verbExactReadingMatch = !string.IsNullOrEmpty(reading) &&
                                                 FormCandidateFactory.HasKanaReadingMatch(verbEntry, reading);

                    if (nounReadingMatch && !verbReadingMatch)
                    {
                        processedWord = nounResult.word;
                        resolvedMargin = nounResult.margin;
                    }
                    else if (!nounReadingMatch && verbReadingMatch)
                    {
                        bool nounIsAdji = nounEntry.PartsOfSpeech.Contains("adj-i");
                        // A function-word-only verb side can't realize a noun token (バッカ stays 馬鹿, not particle ばかり).
                        bool verbIsFunctionWordOnly = verbEntry.CachedPOS.All(
                            p => p is PartOfSpeech.Particle or PartOfSpeech.Conjunction
                                or PartOfSpeech.Auxiliary or PartOfSpeech.Unknown);
                        if (verbIsFunctionWordOnly && wordInfo.PartOfSpeech == PartOfSpeech.Noun)
                        {
                            processedWord = nounResult.word;
                            resolvedMargin = nounResult.margin;
                        }
                        else if (nounIsAdji && ScoringPolicy.IsHighConfidence(nounResult.margin))
                        {
                            processedWord = nounResult.word;
                            resolvedMargin = nounResult.margin;
                        }
                        else
                        {
                            processedWord = verbFallback.word;
                            resolvedMargin = verbFallback.margin;
                        }
                    }
                    else if (nounReadingMatch && verbReadingMatch && !verbExactReadingMatch)
                    {
                        // A stem-only verb (でき → 出来) needs a margin, larger over a confident noun (うえ → 上, not 飢える).
                        int stemThreshold = ScoringPolicy.IsHighConfidence(nounResult.margin) ? 30 : 15;
                        int nounEvidence = NounVerbScore(nounEntry, nounResult.word.ReadingIndex);
                        int verbEvidence = NounVerbScore(verbEntry, verbFallback.word.ReadingIndex);
                        // A standalone suru-noun is complete (真似+できない); its verb homograph 真似る needs more evidence.
                        if (nounEntry.PartsOfSpeech.Contains("vs"))
                            nounEvidence += 40;
                        // Sudachi's own-entry noun (備え) holds when nf <= 20; rarer nouns (抱え, nf23) yield to the verb.
                        if (wordInfo.DictionaryForm == wordInfo.Text)
                        {
                            var nounNf = (nounEntry.Priorities ?? [])
                                .FirstOrDefault(p => p.StartsWith("nf", StringComparison.Ordinal));
                            if (nounNf is { Length: > 2 }
                                && int.TryParse(nounNf[2..], out var nfRank)
                                && nfRank <= 20)
                                nounEvidence += 20;
                        }
                        if (verbEvidence - nounEvidence > stemThreshold)
                        {
                            processedWord = verbFallback.word;
                            resolvedMargin = verbFallback.margin;
                        }
                        else
                        {
                            processedWord = nounResult.word;
                            resolvedMargin = nounResult.margin;
                        }
                    }
                    else if (NounVerbScore(verbEntry, verbFallback.word.ReadingIndex) >
                             NounVerbScore(nounEntry, nounResult.word.ReadingIndex))
                    {
                        processedWord = verbFallback.word;
                        resolvedMargin = verbFallback.margin;
                    }
                    else
                    {
                        processedWord = nounResult.word;
                        resolvedMargin = nounResult.margin;
                    }
                }
                else
                {
                    processedWord = nounResult.word;
                    resolvedMargin = nounResult.margin;
                }
            }
            else
            {
                processedWord = nounResult.word;
                resolvedMargin = nounResult.margin;
            }

            return (processedWord, resolvedMargin);
        }

        // Reading-key collisions the surface can't support: イエイ → 遺影, ひゅーん → 庇陰, てりゃあ → テリア.
        private static bool IsKanaCollisionResolution(DeckWord processedWord, WordInfo wordInfo, string baseWord)
        {
            if (wordInfo.IsKanaExclamation
                && !IsKanaAppropriateId(processedWord.WordId)
                && !(_lookups.TryGetValue(wordInfo.Text, out var exclDirectIds)
                     && exclDirectIds.Contains(processedWord.WordId)))
                return true;

            if (!wordInfo.IsKanaExclamation
                && wordInfo.Text != baseWord && JapaneseTextHelper.IsAllKana(baseWord)
                && !IsKanaAppropriateId(processedWord.WordId)
                && !(_lookups.TryGetValue(baseWord, out var baseDirectIds)
                     && baseDirectIds.Contains(processedWord.WordId)))
                return true;

            if (wordInfo.Text != baseWord
                && IsHiraganaSurface(baseWord)
                && WordMeta.TryGetValue(processedWord.WordId, out var mutatedMeta)
                && mutatedMeta.Origin == WordOrigin.Gairaigo
                && !(_lookups.TryGetValue(baseWord, out var gairaigoDirectIds)
                     && gairaigoDirectIds.Contains(processedWord.WordId)))
                return true;

            return false;
        }

        /// <summary>One mutation per attempt, in priority order; never on numbers, where a repeated digit is a value.</summary>
        private static string? NextSurfaceMutation(WordInfo wordInfo, string baseWord)
        {
            if (wordInfo.Text.Any(c => c == '〇' || char.IsDigit(c)))
                return null;

            // A trailing small vowel is stretching in hiragana (なんちゃってぇ) but identity in katakana (ソフィ, not ソフ).
            if (wordInfo.Text.Length > 2 &&
                (wordInfo.Text[^1] is 'っ' or 'ー' or 'ぁ' or 'ぃ' or 'ぅ' or 'ぇ' or 'ぉ' ||
                 (wordInfo.Text[^1] is 'ァ' or 'ィ' or 'ゥ' or 'ェ' or 'ォ'
                      && !JapaneseTextHelper.IsAllKatakana(wordInfo.Text)) ||
                 wordInfo.Text[^2] == wordInfo.Text[^1]))
            {
                return wordInfo.Text[..^1];
            }

            if (wordInfo.Text.StartsWith('お') || wordInfo.Text.StartsWith('御'))
            {
                return wordInfo.Text[1..];
            }

            // Before the blanket strips, which eat geminates: drop only echoing small vowels (たぁっぷり), not ふぁ or katakana ソフィ.
            if (!JapaneseTextHelper.IsAllKatakana(wordInfo.Text)
                && TryRemoveEchoedSmallVowels(wordInfo.Text, out var echoStripped))
            {
                return echoStripped;
            }

            if (wordInfo.Text.Contains('ー'))
            {
                return wordInfo.Text.Replace("ー", "");
            }

            if (wordInfo.Text.Contains('っ') || wordInfo.Text.Contains('ッ'))
            {
                return baseWord.Replace("っ", "").Replace("ッ", "");
            }

            if (wordInfo.Text.Contains('ゃ') || wordInfo.Text.Contains('ゅ') ||
                wordInfo.Text.Contains('ょ') || wordInfo.Text.Contains('ぁ') ||
                wordInfo.Text.Contains('ぃ') || wordInfo.Text.Contains('ぅ') ||
                wordInfo.Text.Contains('ぇ') || wordInfo.Text.Contains('ぉ'))
            {
                return baseWord.Replace("ゃ", "").Replace("ゅ", "")
                               .Replace("ょ", "").Replace("ぁ", "")
                               .Replace("ぃ", "").Replace("ぅ", "")
                               .Replace("ぇ", "").Replace("ぉ", "")
                               .Replace("っ", "").Replace("ッ", "");
            }

            // Sudachi fuses adv-to words with と (凛と, 毅然と); JMDict has only the base form.
            if (wordInfo.PartOfSpeech == PartOfSpeech.Adverb &&
                wordInfo.Text.Length > 1 &&
                wordInfo.Text[^1] == 'と')
            {
                return wordInfo.Text[..^1];
            }

            return null;
        }

        /// <summary>De-sokuon forms never match the surface, so form priority alone would pick ばか for バッカ; the surface's script decides.</summary>
        private static FormCandidate PreferScriptExactDesokuonForm(
            FormCandidate best, List<FormCandidate> allCandidates, string desokuonText)
        {
            if (best.Form.Text == desokuonText
                || !KanaScoringHelpers.IsPureKanaScriptDifference(best.Form.Text, desokuonText))
                return best;

            foreach (var c in allCandidates)
            {
                if (c.Word.WordId == best.Word.WordId && c.Form.Text == desokuonText)
                    return c;
            }

            return best;
        }

        // A junk collision via emphatic sokuon (ばっかな → 幕下) retries without it; kana-appropriate hits (ばっか = ばかり) stay.
        private static async Task<(DeckWord word, int? margin)?> TryGeminationCollapseRetry(
            WordInfo wordInfo, DeckWord processedWord, string baseWord,
            Deconjugator deconjugator, ParserDiagnostics? diagnostics,
            ConcurrentDictionary<int, JmDictWord>? batchWordCache)
        {
            if (baseWord.Length < 3 || !JapaneseTextHelper.IsAllKana(baseWord)
                || IsKanaAppropriateId(processedWord.WordId) || HasPrioritizedMeta(processedWord.WordId))
                return null;

            var desokuon = RemoveInternalSokuon(baseWord);
            if (desokuon == baseWord || desokuon.Length < 2)
                return null;

            var retryInfo = wordInfo.WithSurface(desokuon, wordInfo.Reading);
            var retry = await DeconjugateVerbOrAdjective(retryInfo, deconjugator, diagnostics, batchWordCache);
            if (retry.word == null)
                retry = await DeconjugateWord(retryInfo, diagnostics, batchWordCache);
            if (retry.word != null
                && (IsKanaAppropriateId(retry.word.WordId) || HasPrioritizedMeta(retry.word.WordId)))
            {
                retry.word.OriginalText = baseWord;
                return (retry.word, retry.margin);
            }

            return null;
        }

        // Mirrors DeconjugateVerbOrAdjective's form fallback; when it can resolve, the reading channel must stay out.
        private static bool DictOrNormalizedFormHasLookup(WordInfo wordInfo)
        {
            if (!string.IsNullOrEmpty(wordInfo.DictionaryForm))
            {
                var dictHiragana = KanaConverter.ToHiragana(wordInfo.DictionaryForm.Replace("ゎ", "わ").Replace("ヮ", "わ"),
                                                            convertLongVowelMark: false);
                if (_lookups.ContainsKey(dictHiragana) || _lookups.ContainsKey(wordInfo.DictionaryForm))
                    return true;
            }

            if (!string.IsNullOrEmpty(wordInfo.NormalizedForm)
                && !NormalizedFormIntroducesKanji(wordInfo.Text, wordInfo.NormalizedForm))
            {
                var normalizedHiragana = KanaConverter.ToHiragana(wordInfo.NormalizedForm, convertLongVowelMark: false);
                if (_lookups.ContainsKey(normalizedHiragana) || _lookups.ContainsKey(wordInfo.NormalizedForm))
                    return true;
            }

            return false;
        }

        /// <summary>腹まき for 腹巻き: the surface's kanji survive in order and the kana tail isn't okurigana of a real verb (屈し is 屈する, not 屈指).</summary>
        private static bool IsPartialKanaSpelling(string text, string normalizedForm)
        {
            if (text.Length < 2 || !text.Any(JapaneseTextHelper.IsKanji) || !text.Any(JapaneseTextHelper.IsHiragana)
                || _partialKanaSpellings.GetValueOrDefault(text) is null)
                return false;

            foreach (var f in Deconjugator.Instance.Deconjugate(KanaConverter.ToHiragana(text, convertLongVowelMark: false)))
                if (f.Process.Length > 0 && f.Tags.Any(t => t.StartsWith('v') || t == "adj-i") && HasVerbOrAdjectiveLookup(f.Text))
                    return false;

            int n = 0;
            foreach (var c in text)
            {
                if (!JapaneseTextHelper.IsKanji(c)) continue;
                while (n < normalizedForm.Length && normalizedForm[n] != c) n++;
                if (n == normalizedForm.Length) return false;
                n++;
            }

            return true;
        }

        // Okurigana rewritten into extra kanji is another lexeme (屈し ≠ 屈指); 敲き → 叩く and チックショー → 畜生 are fine.
        private static bool NormalizedFormIntroducesKanji(string text, string normalizedForm)
        {
            int surfaceKanji = 0, normalizedKanji = 0;
            foreach (var c in text)
                if (JapaneseTextHelper.IsKanji(c)) surfaceKanji++;
            if (surfaceKanji == 0)
                return false;

            foreach (var c in normalizedForm)
                if (JapaneseTextHelper.IsKanji(c)) normalizedKanji++;

            return normalizedKanji > surfaceKanji;
        }
    }
}

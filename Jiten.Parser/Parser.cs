using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.SpeechBoundaries;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Data.Redis;
using Jiten.Parser.Diagnostics;
using Jiten.Parser.NameDiscovery;
using Jiten.Parser.Resegmentation;
using Jiten.Parser.Runtime;
using Jiten.Parser.Scoring;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace Jiten.Parser
{
    /// <summary>One resolved token in text order, before per-deck deduplication into DeckWords.</summary>
    /// <param name="ShapedBy">Stage or rewrite rule that last set the token's surface; null when Sudachi's segmentation stands.</param>
    public sealed record ParsedOccurrence(int WordId, byte ReadingIndex, string Surface, WordChoice Choice, string? ShapedBy);

    public static partial class Parser
    {
        public static bool RubyPriorsEnabled
        {
            get => Scoring.WsdModel.Enabled;
            set => Scoring.WsdModel.Enabled = value;
        }

        private static readonly bool UseCache = true;

        private static readonly ParserRuntime _parserRuntime = new();
        private static IDeckWordCache DeckWordCache = null!;
        private static IJmDictCache JmDictCache = null!;

        private static IDbContextFactory<JitenDbContext> _contextFactory = null!;
        private static Dictionary<string, List<int>> _lookups = null!;
        private static Dictionary<int, int> _wordFrequencyRanks = null!;
        private static HashSet<int> _nameOnlyWordIds = null!;
        private static HashSet<int> _expressionWordIds = null!;
        private static HashSet<int> _kanjiBackedWordIds = null!;
        internal static Dictionary<int, Data.JmDictWordMeta> WordMeta = null!;
        private static Dictionary<string, Data.PartialKanaForm?> _partialKanaSpellings = new();
        private static Dictionary<string, Data.PartialKanaForm?> _partialKanaPredicates = new();

        private static int _maxLookupKeyLength;
        private static Dictionary<string, List<int>>.AlternateLookup<ReadOnlySpan<char>> _lookupsAlt;

        private static FilteredHashSet? _compoundHashSet;
        private static long[]? _hashBasePowers;
        private const long HASH_BASE = 131L;

        private static readonly Regex MultiLongVowelRegex = new(@"ー{2,}", RegexOptions.Compiled);
        private static readonly Regex DialogueRegex = new(@"[「『].{0,200}?[」』]", RegexOptions.Compiled | RegexOptions.Singleline);

        // Opening quotes/brackets start a fresh utterance; the next content token counts as sentence-initial.
        private static readonly HashSet<char> OpeningQuoteChars =
            ['「', '『', '（', '〈', '《', '【', '〔', '｢', '(', '“', '‘', '"', '\''];

        public static async Task WarmupAsync(IDbContextFactory<JitenDbContext> contextFactory, Action<string>? log = null)
        {
            await EnsureInitializedAsync(contextFactory, log);
            var settings = ParserRuntimeSettings.Current;
            SudachiInterop.WarmPool(settings.SudachiConfigPath, settings.DictionaryPath, log);
            if (NameDiscoveryEnabled && MlNameDiscoveryEnabled)
                await NameDiscoveryRuntime.WarmupAsync(contextFactory, log);
        }

        public static async Task WaitForJmDictPrefillAsync(IDbContextFactory<JitenDbContext> contextFactory)
        {
            var runtime = await _parserRuntime.EnsureInitializedAsync(contextFactory);
            await runtime.JmDictPrefillTask;
        }

        internal static Task<ParserRuntimeSnapshot> GetRuntimeSnapshotAsync(IDbContextFactory<JitenDbContext> contextFactory) =>
            _parserRuntime.EnsureInitializedAsync(contextFactory);

        private static async Task EnsureInitializedAsync(IDbContextFactory<JitenDbContext> contextFactory, Action<string>? log = null)
        {
            _contextFactory = contextFactory;
            var runtime = await _parserRuntime.EnsureInitializedAsync(contextFactory, log);
            DeckWordCache = runtime.DeckWordCache;
            JmDictCache = runtime.JmDictCache;
            _lookups = runtime.Lookups;
            _lookupsAlt = _lookups.GetAlternateLookup<ReadOnlySpan<char>>();
            _wordFrequencyRanks = runtime.WordFrequencyRanks;
            WordFrequencyPriors.Current = runtime.WordObservedFrequencies;
            _nameOnlyWordIds = runtime.NameOnlyWordIds;
            _expressionWordIds = runtime.ExpressionWordIds;
            _kanjiBackedWordIds = runtime.KanjiBackedWordIds;
            _partialKanaSpellings = runtime.PartialKanaSpellings;
            _partialKanaPredicates = runtime.PartialKanaPredicates;
            WordMeta = runtime.WordMeta;
            if (_compoundHashSet == null)
                BuildCompoundHashSet();
        }

        private static List<WordInfo> ExtractWordInfos(List<SentenceInfo> sentences)
        {
            return sentences.SelectMany(s => s.Words)
                            .Where(w => w.word.PartOfSpeech != PartOfSpeech.SupplementarySymbol)
                            .Select(w => w.word)
                            .ToList();
        }

        // Occurrences aren't counted here: ProcessSentencesToDeck recounts them and other callers discard them.
        private static List<WordInfo> CollectUniqueWordInfos(List<WordInfo> wordInfos)
        {
            var uniqueWords = new List<WordInfo>();
            var seen = new HashSet<WordDedupKey>();

            foreach (var word in wordInfos)
            {
                if (seen.Add(GetDedupKey(word)))
                    uniqueWords.Add(word);
            }

            return uniqueWords;
        }

        /// <summary>JMdict entries with their forms, served from the parser's cache. Requires a prior ParseText call.</summary>
        public static Task<Dictionary<int, JmDictWord>> GetWordsAsync(IEnumerable<int> wordIds) => GetWordsWithCache(wordIds, null);

        public static async Task<List<DeckWord>> ParseText(IDbContextFactory<JitenDbContext> contextFactory, string text,
                                                           bool preserveStopToken = false,
                                                           ParserDiagnostics? diagnostics = null,
                                                           List<ParsedOccurrence>? occurrenceSink = null)
        {
            await EnsureInitializedAsync(contextFactory);

            var (cleanText, furiganaHints) = FuriganaHintExtractor.Extract(text);

            var parser = new MorphologicalAnalyser { Interactive = true, HasCompoundLookup = HasLookupForCompound, HasNonNameCompoundLookup = HasNonNameLookup, IsLoanword = IsLoanwordSpelling, IsNameOnly = IsNameOnlySpelling, HasPrioritizedNonNameCompoundLookup = HasPrioritizedNonNameLookup, HasKanaAppropriateCompoundLookup = HasKanaAppropriateLookup, HasSuruVerbCompoundLookup = HasSuruVerbLookup, GetNonNameCompoundWordId = GetNonNameCompoundId, GetNonNameCompoundFrequencyRank = GetBestNonNameFrequencyRank, HasVerbOrAdjectiveLookup = HasVerbOrAdjectiveLookup, HasExpressionLookup = HasExpressionLookup, HasCounterSenseLookup = HasCounterSenseAvailable, GetPartialKanaSpelling = GetPartialKanaSpelling };
            var (sentences, cleanedOriginal) = await parser.ParseWithCleanedOriginal(cleanText, preserveStopToken: preserveStopToken, diagnostics: diagnostics);

            // ComputeTokenOffsets strips \r\n, so relocate in the same coordinate space.
            var cleanedOriginalFlat = cleanedOriginal.Replace("\r", "").Replace("\n", "");
            FuriganaHint[]? relocatedHints = furiganaHints.Length > 0 && cleanedOriginalFlat.Length > 0
                ? FuriganaHintExtractor.RelocateToCleanedOriginal(cleanedOriginalFlat, furiganaHints, cleanText)
                : null;

            PreprocessSentences(sentences, diagnostics);
            MergeConfirmedNameSplits([sentences]);
            if (NameDiscoveryEnabled && MlNameDiscoveryEnabled && cleanText.Length >= NameDiscoveryRuntime.MinMlDiscoveryChars)
                await NameDiscoveryRuntime.DiscoverAndApplyAsync(contextFactory, [sentences]);
            else if (NameDiscoveryEnabled)
                SingleKanjiNames.Apply([sentences], excludedNames: null, curatedNames: null);
            PropagatePersonNameContexts(sentences);
            NameGuesses.Apply([sentences]);
            WarawaPronoun.Apply([sentences]);
            var wordInfos = ExtractWordInfos(sentences);
            var processedWithMargins = await ProcessWordsInBatches(wordInfos, Deconjugator.Instance, diagnostics: diagnostics);

            var marginMap = BuildMarginMap(sentences, processedWithMargins);

            if (ResegmentationEngine.TryResegmentLowConfidenceTokens(sentences, _lookups, _wordFrequencyRanks, marginMap,
                                                                    WordMeta, diagnostics))
            {
                diagnostics?.Results.Clear();

                var oldResultLookup = new Dictionary<WordDedupKey, (DeckWord? word, int? margin)>();
                for (int i = 0; i < wordInfos.Count; i++)
                {
                    var key = GetDedupKey(wordInfos[i]);
                    oldResultLookup.TryAdd(key, (processedWithMargins[i].word, processedWithMargins[i].margin));
                }

                wordInfos = ExtractWordInfos(sentences);

                var newTokens = new List<WordInfo>();
                foreach (var wi in wordInfos)
                {
                    var key = GetDedupKey(wi);
                    if (!oldResultLookup.ContainsKey(key))
                        newTokens.Add(wi);
                }

                if (newTokens.Count > 0)
                {
                    var newResults = await ProcessWordsInBatches(newTokens, Deconjugator.Instance, diagnostics: diagnostics);
                    for (int i = 0; i < newTokens.Count; i++)
                    {
                        var key = GetDedupKey(newTokens[i]);
                        oldResultLookup.TryAdd(key, (newResults[i].word, newResults[i].margin));
                    }
                }

                processedWithMargins = wordInfos.Select(wi => LookupResult(wi, oldResultLookup)).ToList();
            }

            var corrected = await ApplyAdjacentScoring(sentences, processedWithMargins, diagnostics, relocatedHints);
            corrected = await ApplyMisparseGates(sentences, corrected, FlatLineBreakOffsets(cleanedOriginal), diagnostics);
            var words = ExcludeFinalMisparses(corrected, diagnostics);
            occurrenceSink?.AddRange(ListOccurrences(sentences, words.Select(w => (w.WordId, w.ReadingIndex)).ToHashSet()));
            return words;
        }

        public static async Task<Deck> ParseTextToDeck(IDbContextFactory<JitenDbContext> contextFactory, string text,
                                                       bool storeRawText = false,
                                                       bool predictDifficulty = true,
                                                       MediaType mediatype = MediaType.Novel,
                                                       ParserDiagnostics? diagnostics = null,
                                                       BenchmarkTimings? timings = null,
                                                       List<DeckDictionaryEntry>? dictionaryEntries = null,
                                                       byte[]? speechBoundaries = null,
                                                       ICollection<string>? discoveredNames = null,
                                                       IReadOnlySet<string>? excludedNames = null)
        {
            var results = await ParseTextsToDeck(contextFactory, [text], storeRawText, predictDifficulty, mediatype, diagnostics, timings, dictionaryEntries,
                                                 speechBoundaries: [speechBoundaries], discoveredNames: discoveredNames, excludedNames: excludedNames);
            return results.Count > 0 ? results[0] : new Deck();
        }

        public static async Task<List<List<SentenceInfo>>> TokenizeForNameDiscoveryAsync(
            IDbContextFactory<JitenDbContext> contextFactory,
            List<string> texts,
            MediaType mediatype = MediaType.Novel)
        {
            if (texts.Count == 0) return [];
            await EnsureInitializedAsync(contextFactory);

            var parseTexts = texts;
            if (MediaTypes.IsSubtitleSpeech(mediatype))
            {
                parseTexts = new List<string>(texts.Count);
                foreach (var t in texts)
                {
                    var (assembled, _) = SpeechTextAssembler.Prepare(t, null, SpeechBoundaryModel.Default);
                    parseTexts.Add(assembled);
                }
            }
            else if (mediatype == MediaType.YouTube)
            {
                parseTexts = new List<string>(texts.Count);
                foreach (var t in texts)
                {
                    var (prepared, _) = YouTubeSpeechText.Prepare(t, SpeechBoundaryModel.YouTube);
                    parseTexts.Add(prepared);
                }
            }

            var cleanTexts = new List<string>(parseTexts.Count);
            foreach (var t in parseTexts)
                cleanTexts.Add(FuriganaHintExtractor.Extract(t).CleanText);

            var analyser = new MorphologicalAnalyser
            {
                HasCompoundLookup = HasLookupForCompound,
                HasNonNameCompoundLookup = HasNonNameLookup, IsLoanword = IsLoanwordSpelling, IsNameOnly = IsNameOnlySpelling,
                HasPrioritizedNonNameCompoundLookup = HasPrioritizedNonNameLookup,
                HasKanaAppropriateCompoundLookup = HasKanaAppropriateLookup,
                HasSuruVerbCompoundLookup = HasSuruVerbLookup,
                GetNonNameCompoundWordId = GetNonNameCompoundId,
                GetNonNameCompoundFrequencyRank = GetBestNonNameFrequencyRank,
                HasVerbOrAdjectiveLookup = HasVerbOrAdjectiveLookup,
                HasExpressionLookup = HasExpressionLookup,
                HasCounterSenseLookup = HasCounterSenseAvailable,
                GetPartialKanaSpelling = GetPartialKanaSpelling
            };

            var batched = await analyser.ParseBatch(cleanTexts);
            for (int i = 0; i < batched.Count; i++)
                PreprocessSentences(batched[i]);
            return batched;
        }

        public static async Task<List<Deck>> ParseTextsToDeck(IDbContextFactory<JitenDbContext> contextFactory,
                                                              List<string> texts,
                                                              bool storeRawText = false,
                                                              bool predictDifficulty = true,
                                                              MediaType mediatype = MediaType.Novel,
                                                              ParserDiagnostics? diagnostics = null,
                                                              BenchmarkTimings? timings = null,
                                                              List<DeckDictionaryEntry>? dictionaryEntries = null,
                                                              List<List<ParsedOccurrence>>? occurrenceSink = null,
                                                              IReadOnlyList<byte[]?>? speechBoundaries = null,
                                                              ICollection<string>? discoveredNames = null,
                                                              IReadOnlySet<string>? excludedNames = null)
        {
            if (texts.Count == 0) return [];

            await EnsureInitializedAsync(contextFactory);

            var carriedNames = NameDiscoveryEnabled
                ? await NameDiscoveryRuntime.CommonWordNamesAsync(contextFactory, dictionaryEntries)
                : null;
            if (carriedNames != null)
                dictionaryEntries = dictionaryEntries!.Where(e => !carriedNames.ContainsKey(e.Surface.Trim())).ToList();

            var userDictCsv = BuildUserDictCsv(dictionaryEntries);
            var protectedSurfaces = dictionaryEntries is { Count: > 0 }
                ? new HashSet<string>(dictionaryEntries.Select(e => e.Surface.Trim()))
                : null;
            var dictionaryEntriesBySurface = dictionaryEntries is { Count: > 0 }
                ? dictionaryEntries.ToDictionary(e => e.Surface.Trim())
                : null;

            // Subtitle lines rarely end in punctuation, so they are rejoined into one sentence per line before parsing.
            var parseTexts = texts;
            byte[]?[]? boundariesByText = null;
            if (MediaTypes.IsSubtitleSpeech(mediatype))
            {
                parseTexts = new List<string>(texts.Count);
                boundariesByText = new byte[texts.Count][];
                for (int i = 0; i < texts.Count; i++)
                {
                    var stored = speechBoundaries != null && i < speechBoundaries.Count ? speechBoundaries[i] : null;
                    var (assembled, boundaries) = SpeechTextAssembler.Prepare(texts[i], stored, SpeechBoundaryModel.Default);
                    parseTexts.Add(assembled);
                    boundariesByText[i] = boundaries;
                }
            }
            else if (mediatype == MediaType.YouTube)
            {
                parseTexts = new List<string>(texts.Count);
                boundariesByText = new byte[texts.Count][];
                for (int i = 0; i < texts.Count; i++)
                {
                    var (prepared, boundaries) = YouTubeSpeechText.Prepare(texts[i], SpeechBoundaryModel.YouTube);
                    parseTexts.Add(prepared);
                    boundariesByText[i] = boundaries;
                }
            }

            var cleanTexts = new List<string>(texts.Count);
            var hintsByText = new List<FuriganaHint[]>(texts.Count);
            foreach (var t in parseTexts)
            {
                var (clean, hints) = FuriganaHintExtractor.Extract(t);
                cleanTexts.Add(clean);
                hintsByText.Add(hints);
            }

            var timer = new Stopwatch();
            timer.Start();

            var parser = new MorphologicalAnalyser { HasCompoundLookup = HasLookupForCompound, HasNonNameCompoundLookup = HasNonNameLookup, IsLoanword = IsLoanwordSpelling, IsNameOnly = IsNameOnlySpelling, HasPrioritizedNonNameCompoundLookup = HasPrioritizedNonNameLookup, HasKanaAppropriateCompoundLookup = HasKanaAppropriateLookup, HasSuruVerbCompoundLookup = HasSuruVerbLookup, GetNonNameCompoundWordId = GetNonNameCompoundId, GetNonNameCompoundFrequencyRank = GetBestNonNameFrequencyRank, HasVerbOrAdjectiveLookup = HasVerbOrAdjectiveLookup, HasExpressionLookup = HasExpressionLookup, HasCounterSenseLookup = HasCounterSenseAvailable, GetPartialKanaSpelling = GetPartialKanaSpelling };
            var cleanedOriginals = new List<string>();
            var rawCharCounts = new List<int>();
            var batchedSentences = await parser.ParseBatch(cleanTexts, diagnostics: diagnostics, timings: timings, userDictCsv: userDictCsv, cleanedOriginals: cleanedOriginals, rawContentCharCounts: rawCharCounts);

            timer.Restart();

            for (int textIndex = 0; textIndex < batchedSentences.Count; textIndex++)
                PreprocessSentences(batchedSentences[textIndex], diagnostics, protectedSurfaces, timings);

            MergeConfirmedNameSplits(batchedSentences);
            var mlDiscovered = await NameDiscoveryRuntime.DiscoverAndApplyAsync(
                contextFactory, batchedSentences, excludedNames, protectedSurfaces, carriedNames);
            foreach (var name in mlDiscovered.Keys)
                discoveredNames?.Add(name);
            PropagatePersonNameContexts(batchedSentences);
            NameGuesses.Apply(batchedSentences);
            WarawaPronoun.Apply(batchedSentences);
            if (dictionaryEntriesBySurface != null)
                SplitUnknownFullNames(batchedSentences, dictionaryEntriesBySurface, diagnostics);

            timer.Stop();
            if (timings != null) timings.PreprocessingMs = timer.Elapsed.TotalMilliseconds;

            var decks = new List<Deck>();
            Deconjugator deconjugator = Deconjugator.Instance;

            for (int textIndex = 0; textIndex < batchedSentences.Count; textIndex++)
            {
                var sentences = batchedSentences[textIndex];
                var text = texts[textIndex];

                var coFlat = cleanedOriginals[textIndex].Replace("\r", "").Replace("\n", "");
                FuriganaHint[]? relocated = hintsByText[textIndex].Length > 0 && coFlat.Length > 0
                    ? FuriganaHintExtractor.RelocateToCleanedOriginal(coFlat, hintsByText[textIndex], cleanTexts[textIndex])
                    : null;

                var subtitleSpeech = boundariesByText?[textIndex] != null;
                // Manga text holds one speech bubble per line and bubbles rarely end in punctuation.
                var lineBreaks = FlatLineBreakOffsets(cleanedOriginals[textIndex]);
                var profileLineBreaks = mediatype == MediaType.Manga ? lineBreaks : null;
                var deck = await ProcessSentencesToDeck(sentences, text, deconjugator, storeRawText, predictDifficulty, mediatype, subtitleSpeech, lineBreaks, timings, dictionaryEntriesBySurface, relocated, rawCharCounts[textIndex], diagnostics, occurrenceSink, profileLineBreaks);
                if (deck.RawText != null && boundariesByText != null)
                    deck.RawText.SpeechBoundaries = boundariesByText[textIndex];
                decks.Add(deck);
                batchedSentences[textIndex] = null!;
            }

            return decks;
        }

        /// <summary>Line break positions counted in the text with line breaks removed, which is what word offsets index.</summary>
        private static List<int> FlatLineBreakOffsets(string text)
        {
            var offsets = new List<int>();
            int flatPos = 0;
            foreach (char c in text)
            {
                if (c == '\n')
                {
                    if (flatPos > 0 && (offsets.Count == 0 || offsets[^1] != flatPos))
                        offsets.Add(flatPos);
                }
                else if (c != '\r')
                {
                    flatPos++;
                }
            }

            return offsets;
        }

        private static async Task<Deck> ProcessSentencesToDeck(
            List<SentenceInfo> sentences,
            string text,
            Deconjugator deconjugator,
            bool storeRawText,
            bool predictDifficulty,
            MediaType mediatype,
            bool subtitleSpeech,
            List<int> lineBreaks,
            BenchmarkTimings? timings = null,
            Dictionary<string, DeckDictionaryEntry>? dictionaryEntriesBySurface = null,
            FuriganaHint[]? relocatedHints = null,
            int? rawContentCharCount = null,
            ParserDiagnostics? diagnostics = null,
            List<List<ParsedOccurrence>>? occurrenceSink = null,
            IReadOnlyList<int>? profileLineBreaks = null)
        {
            var sw = timings != null ? Stopwatch.StartNew() : null;

            var wordInfos = ExtractWordInfos(sentences);
            var uniqueWords = CollectUniqueWordInfos(wordInfos);

            var allProcessedWithMargins = await ProcessWordsInBatches(uniqueWords, deconjugator, dictionaryEntriesBySurface: dictionaryEntriesBySurface);

            var resultLookup = new Dictionary<WordDedupKey, (DeckWord? word, int? margin)>();
            for (int i = 0; i < uniqueWords.Count; i++)
                resultLookup.TryAdd(GetDedupKey(uniqueWords[i]), allProcessedWithMargins[i]);

            if (sw != null) { timings!.DeconjugationLookupMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            if (ResegmentationEngine.TryResegmentLowConfidenceTokens(sentences, _lookups, _wordFrequencyRanks,
                                                                    (_, _, word) => LookupResult(word, resultLookup).margin,
                                                                    WordMeta, diagnostics))
            {
                var newWordInfos = ExtractWordInfos(sentences);
                var newUniqueWords = new List<WordInfo>();
                foreach (var wi in newWordInfos)
                {
                    var key = GetDedupKey(wi);
                    if (!resultLookup.ContainsKey(key))
                        newUniqueWords.Add(wi);
                }

                if (newUniqueWords.Count > 0)
                {
                    var deduped = CollectUniqueWordInfos(newUniqueWords);
                    var newResults = await ProcessWordsInBatches(deduped, deconjugator);
                    for (int i = 0; i < deduped.Count; i++)
                        resultLookup.TryAdd(GetDedupKey(deduped[i]), newResults[i]);
                }

                wordInfos = newWordInfos;
            }

            if (sw != null) { timings!.ResegmentationMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            var corrected = await ApplyAdjacentScoring(sentences, resultLookup, relocatedHints: relocatedHints);
            corrected = await ApplyMisparseGates(sentences, corrected, lineBreaks);

            if (sw != null) { timings!.AdjacentScoringMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            // First-appearance order, first instance carries the total; manual loop avoids GroupBy's key allocations.
            var dedup = new Dictionary<(int, byte), DeckWord>(corrected.Count);
            var processedList = new List<DeckWord>(corrected.Count);
            foreach (var x in corrected)
            {
                var key = (x.WordId, x.ReadingIndex);
                if (dedup.TryGetValue(key, out var first))
                {
                    first.Occurrences++;
                }
                else
                {
                    x.Occurrences = 1;
                    dedup[key] = x;
                    processedList.Add(x);
                }
            }
            var processedWords = processedList.ToArray();

            processedWords = ExcludeFinalMisparses(processedWords, diagnostics).ToArray();

            if (occurrenceSink != null)
            {
                var kept = new HashSet<(int, byte)>(processedWords.Select(w => (w.WordId, w.ReadingIndex)));
                occurrenceSink.Add(ListOccurrences(sentences, kept));
            }

            bool extractExamples = subtitleSpeech || mediatype is MediaType.Novel or MediaType.NonFiction or MediaType.VideoGame
                or MediaType.VisualNovel or MediaType.WebNovel;
            var formFreqRanks = extractExamples ? _parserRuntime.FormFrequencyRanks : null;

            var totalWordCount = processedWords.Select(w => w.Occurrences).Sum();

            var charCounts = new Dictionary<char, int>();
            int wordInfoCharCount = 0;
            foreach (var w in wordInfos)
            {
                wordInfoCharCount += w.Text.Length;
                foreach (var c in w.Text)
                {
                    if (JapaneseTextHelper.IsKanji(c))
                        charCounts[c] = charCounts.GetValueOrDefault(c) + 1;
                }
            }

            int uniqueKanjiCount = 0, uniqueKanjiUsedOnceCount = 0;
            foreach (var (_, count) in charCounts)
            {
                uniqueKanjiCount++;
                if (count == 1) uniqueKanjiUsedOnceCount++;
            }

            var characterCount = rawContentCharCount ?? wordInfoCharCount;

            int tokenCharCount = CountTokenChars(text);
            int dialogueCharacterCount = 0;
            foreach (var match in DialogueRegex.EnumerateMatches(text))
                dialogueCharacterCount += CountTokenChars(text.AsSpan(match.Index, match.Length));

            float dialoguePercentage = tokenCharCount > 0
                ? (float)dialogueCharacterCount / tokenCharCount * 100f
                : 0f;

            var sentenceProfile = SentenceProfileBuilder.Build(sentences, processedWords, profileLineBreaks);

            List<ExampleSentence>? exampleSentences = null;
            if (formFreqRanks != null)
            {
                exampleSentences = ExampleSentenceExtractor.ExtractSentences(
                    sentences, processedWords, formFreqRanks, _wordFrequencyRanks, subtitleSpeech);
            }

            var deck = new Deck
                       {
                           CharacterCount = characterCount, WordCount = totalWordCount, UniqueWordCount = processedWords.Length,
                           UniqueWordUsedOnceCount = processedWords.Count(x => x.Occurrences == 1),
                           UniqueKanjiCount = uniqueKanjiCount, UniqueKanjiUsedOnceCount = uniqueKanjiUsedOnceCount,
                           SentenceCount = sentences.Count, DialoguePercentage = dialoguePercentage, DeckWords = processedWords,
                           RawText = storeRawText ? new DeckRawText(text) : null, ExampleSentences = exampleSentences,
                           SentenceProfile = sentenceProfile
                       };

            if (sw != null) timings!.StatsBuildMs += sw.Elapsed.TotalMilliseconds;

            return deck;
        }

        /// <summary>Call after jmdict.WordFormFrequencies is rewritten; a process that has not parsed yet loads fresh ranks on first use instead.</summary>
        public static Task ReloadFormFrequencyRanksAsync(IDbContextFactory<JitenDbContext> contextFactory) =>
            _parserRuntime.ReloadFormFrequencyRanksAsync(contextFactory);

        public static async Task<List<DeckWord?>> ParseMorphenes(IDbContextFactory<JitenDbContext> contextFactory, string text,
                                                                 ParserDiagnostics? diagnostics = null)
        {
            await EnsureInitializedAsync(contextFactory);

            var parser = new MorphologicalAnalyser { HasCompoundLookup = HasLookupForCompound, HasNonNameCompoundLookup = HasNonNameLookup, IsLoanword = IsLoanwordSpelling, IsNameOnly = IsNameOnlySpelling, HasPrioritizedNonNameCompoundLookup = HasPrioritizedNonNameLookup, HasKanaAppropriateCompoundLookup = HasKanaAppropriateLookup, HasSuruVerbCompoundLookup = HasSuruVerbLookup, GetNonNameCompoundWordId = GetNonNameCompoundId, GetNonNameCompoundFrequencyRank = GetBestNonNameFrequencyRank, HasVerbOrAdjectiveLookup = HasVerbOrAdjectiveLookup, HasExpressionLookup = HasExpressionLookup, HasCounterSenseLookup = HasCounterSenseAvailable, GetPartialKanaSpelling = GetPartialKanaSpelling };
            var sentences = await parser.Parse(text, morphemesOnly: true, diagnostics: diagnostics);
            var wordInfos = sentences.SelectMany(s => s.Words).Select(w => w.word).ToList();

            wordInfos.ForEach(x => x.Text = x.Text.Replace("ッー", ""));
            var processedWithMargins = await ProcessWordsInBatches(wordInfos, Deconjugator.Instance, batchSize: 5000);

            return processedWithMargins
                   .Select(p => p.word)
                   .Where(w => w == null || !ExcludedMisparses.Contains((w.WordId, w.ReadingIndex)))
                   .ToList();
        }

        /// <summary>Raw Sudachi Mode A (no userdic) morphemes per text; no JMDict resolution or recombination.</summary>
        public static async Task<List<List<WordInfo>>> GetMorphemesBatch(
            IDbContextFactory<JitenDbContext> contextFactory, List<string> texts)
        {
            await EnsureInitializedAsync(contextFactory);
            // morphemesOnly skips RunPipeline, so the Has*CompoundLookup delegates are never invoked.
            var analyser = new MorphologicalAnalyser();
            var batches = await analyser.ParseBatch(texts, morphemesOnly: true);
            return batches
                   .Select(sentences => sentences.SelectMany(s => s.Words).Select(w => w.word).ToList())
                   .ToList();
        }

        private const int MaxLoadAttempts = 3;

        /// <summary>Throws once the retries run out: read as "no match", a failed load picks another word and caches it for weeks.</summary>
        private static async Task<Dictionary<int, JmDictWord>> LoadWords(IEnumerable<int> wordIds)
        {
            for (int attempt = 1;; attempt++)
            {
                try
                {
                    return await JmDictCache.GetWordsAsync(wordIds);
                }
                catch (Exception ex) when (attempt < MaxLoadAttempts)
                {
                    Console.WriteLine($"[Warning] Dictionary load failed, attempt {attempt} of {MaxLoadAttempts}: {ex.Message}");
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt));
                }
                catch (Exception ex)
                {
                    throw new DictionaryLoadException($"Dictionary load failed after {MaxLoadAttempts} attempts: {ex.Message}", ex);
                }
            }
        }

        private static async Task<Dictionary<int, JmDictWord>> GetWordsWithCache(
            IEnumerable<int> wordIds,
            ConcurrentDictionary<int, JmDictWord>? batchCache)
        {
            if (batchCache == null)
            {
                // PriorityOverrides are applied once at insert into the in-process JmDict cache.
                return await LoadWords(wordIds);
            }

            var distinct = wordIds.Distinct().ToList();
            var result = new Dictionary<int, JmDictWord>(distinct.Count);
            var needed = new List<int>();

            foreach (var id in distinct)
            {
                if (batchCache.TryGetValue(id, out var cached))
                    result[id] = cached;
                else
                    needed.Add(id);
            }

            if (needed.Count > 0)
            {
                var fetched = await LoadWords(needed);
                foreach (var (id, word) in fetched)
                {
                    result[id] = word;
                    batchCache.TryAdd(id, word);
                }
            }

            return result;
        }

        /// <summary>First-seen order; `first` must already be duplicate-free (CollectIds output is).</summary>
        private static List<int> AppendDistinct(List<int> first, List<int> second)
        {
            var seen = new HashSet<int>(first);
            var merged = new List<int>(first.Count + second.Count);
            merged.AddRange(first);
            foreach (var id in second)
                if (seen.Add(id))
                    merged.Add(id);
            return merged;
        }
    }
}

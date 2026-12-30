using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Scoring;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        public static async Task<List<DeckWord>> GetWordsDirectLookup(IDbContextFactory<JitenDbContext> contextFactory, List<string> words)
        {
            await EnsureInitializedAsync(contextFactory);

            var (candidates, formFrequencies) = await ResolveDirectLookupCandidates(words);

            var matchedWords = new List<DeckWord>();
            foreach (var word in words)
            {
                if (!candidates.TryGetValue(word, out var matches)) continue;
                var best = PickBestDirectLookupMatch(matches, formFrequencies, readingHint: null);
                if (best == null) continue;
                matchedWords.Add(BuildDirectLookupWord(word, best.Value));
            }

            return ExcludeFinalMisparses(matchedWords);
        }

        /// <summary>Readings may list alternatives split by ; , 、 or /; any dictionary hit adds to surfacesInDictionary.</summary>
        public static async Task<Dictionary<(string Word, string Reading), DeckWord>> GetWordsDirectLookupByReading(
            IDbContextFactory<JitenDbContext> contextFactory, List<(string Word, string Reading)> pairs,
            ISet<string>? surfacesInDictionary = null)
        {
            await EnsureInitializedAsync(contextFactory);

            var (candidates, formFrequencies) = await ResolveDirectLookupCandidates(pairs.Select(p => p.Word));

            var result = new Dictionary<(string Word, string Reading), DeckWord>();
            foreach (var (word, reading) in pairs)
            {
                var key = (word, reading ?? "");
                if (result.ContainsKey(key)) continue;
                if (!candidates.TryGetValue(word, out var matches)) continue;
                surfacesInDictionary?.Add(word);

                var best = PickBestDirectLookupMatch(matches, formFrequencies, reading, requireReadingMatch: true);
                if (best == null) continue;
                if (ExcludedMisparses.Contains((best.Value.match.WordId, (byte)best.Value.readingIndex))) continue;

                result[key] = BuildDirectLookupWord(word, best.Value);
            }

            return result;
        }

        private static async Task<(Dictionary<string, List<(JmDictWord match, int readingIndex)>> candidates,
                                   Dictionary<(int, short), JmDictWordFormFrequency> frequencies)>
            ResolveDirectLookupCandidates(IEnumerable<string> surfaces)
        {
            var candidates = new Dictionary<string, List<(JmDictWord match, int readingIndex)>>();
            var allCandidateWordIds = new HashSet<int>();

            foreach (var word in surfaces)
            {
                if (candidates.ContainsKey(word)) continue;
                if (word.Length > _maxLookupKeyLength * 2) continue;

                var wordInHiragana = KanaConverter.ToHiragana(word, convertLongVowelMark: false);
                var wordNormalized = KanaNormalizer.Normalize(wordInHiragana);

                if (!_lookups.TryGetValue(wordNormalized, out var matchesIds) || matchesIds.Count == 0)
                    continue;

                var wordCache = await JmDictCache.GetWordsAsync(matchesIds);
                if (wordCache == null || wordCache.Count == 0)
                    continue;

                List<(JmDictWord match, int readingIndex)> matchesWithReading = new();
                foreach (var id in matchesIds)
                {
                    if (!wordCache.TryGetValue(id, out var match)) continue;
                    var matchedForm = match.Forms.FirstOrDefault(f => f.Text == word);
                    if (matchedForm != null)
                        matchesWithReading.Add((match, matchedForm.ReadingIndex));
                }

                if (matchesWithReading.Count == 0)
                    continue;

                candidates[word] = matchesWithReading;
                foreach (var m in matchesWithReading)
                    allCandidateWordIds.Add(m.match.WordId);
            }

            Dictionary<(int, short), JmDictWordFormFrequency> formFrequencies = new();
            if (allCandidateWordIds.Count > 0)
            {
                await using var context = await _contextFactory.CreateDbContextAsync();
                formFrequencies = await context.WordFormFrequencies
                                               .AsNoTracking()
                                               .Where(wff => allCandidateWordIds.Contains(wff.WordId))
                                               .ToDictionaryAsync(wff => (wff.WordId, wff.ReadingIndex));
            }

            return (candidates, formFrequencies);
        }

        private static (JmDictWord match, int readingIndex)? PickBestDirectLookupMatch(
            List<(JmDictWord match, int readingIndex)> matches,
            Dictionary<(int, short), JmDictWordFormFrequency> formFrequencies,
            string? readingHint,
            bool requireReadingMatch = false)
        {
            if (matches.Count == 0)
                return null;

            int FreqRank((JmDictWord match, int readingIndex) m) =>
                formFrequencies.TryGetValue((m.match.WordId, (short)m.readingIndex), out var wff) ? wff.FrequencyRank : int.MaxValue;

            if (!string.IsNullOrWhiteSpace(readingHint))
            {
                foreach (var hint in readingHint.Split(ReadingHintSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var hintHira = KanaNormalizer.Normalize(KanaConverter.ToHiragana(hint, convertLongVowelMark: false));
                    var byReading = matches.Where(m => WordHasKanaReading(m.match, hintHira)).ToList();
                    if (byReading.Count == 0)
                        byReading = matches.Where(m => WordHasKanaReading(m.match, hintHira, ignoreKanaSize: true)).ToList();
                    if (byReading.Count > 0)
                        return byReading.OrderBy(FreqRank).First();
                }

                if (requireReadingMatch)
                    return null;
            }

            return matches.OrderBy(FreqRank).First();
        }

        private static readonly char[] ReadingHintSeparators = [';', '；', ',', '，', '、', '/', '／', '|'];

        private static bool WordHasKanaReading(JmDictWord word, string hintHira, bool ignoreKanaSize = false)
        {
            foreach (var f in word.Forms)
            {
                if (f.FormType != JmDictFormType.KanaForm) continue;

                var formHira = KanaNormalizer.Normalize(KanaConverter.ToHiragana(f.Text, convertLongVowelMark: false));
                if (ignoreKanaSize ? FuriganaHintScorer.MatchesIgnoringKanaSize(formHira, hintHira) : formHira == hintHira)
                    return true;
            }

            return false;
        }

        private static DeckWord BuildDirectLookupWord(string word, (JmDictWord match, int readingIndex) best) =>
            new DeckWord
            {
                WordId = best.match.WordId, ReadingIndex = (byte)best.readingIndex, OriginalText = word,
                SudachiReading = GetKatakanaReading(best.match, (byte)best.readingIndex)
            };

        private static string GetKatakanaReading(JmDictWord word, byte readingIndex)
        {
            var kanaForm = word.Forms.FirstOrDefault(f => f.FormType == JmDictFormType.KanaForm && f.ReadingIndex == readingIndex);
            return kanaForm != null ? JapaneseTextHelper.ToKatakana(kanaForm.Text) : "";
        }

        private static byte GetBestReadingIndex(JmDictWord word, string originalText, string? sudachiReading = null)
        {
            if (word.Forms.Count == 0)
                return 0;

            var targetHiragana = KanaConverter.ToHiragana(originalText, convertLongVowelMark: false);
            var candidates =
                FormCandidateFactory.EnumerateCandidateForms(word, targetHiragana, allowLooseLvmMatch: true, surface: originalText);

            if (candidates.Count == 0)
                return 255;

            var (best, _) = PickBestFormCandidate(candidates, originalText,
                                                  dictionaryForm: null, normalizedForm: null, isNameContext: false,
                                                  sudachiReading: sudachiReading);

            return best?.ReadingIndex ?? 255;
        }

        // The length sort's tie-break relies on iteration order after Clear being insertion order.
        [ThreadStatic] private static HashSet<string>? _compoundScratchSet;
    }
}

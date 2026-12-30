using System.Collections.Concurrent;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Utils;
using Jiten.Parser.Diagnostics;
using Jiten.Parser.Resolution;
using Jiten.Parser.Scoring;
using Microsoft.EntityFrameworkCore;
using WanaKanaShaapu;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        private static async Task<(bool success, DeckWord? word, int? margin)> DeconjugateWord(
            WordInfo wordInfo,
            ParserDiagnostics? diagnostics = null,
            ConcurrentDictionary<int, JmDictWord>? batchWordCache = null)
        {
            string text = wordInfo.Text;

            var textWithoutBar = text.TrimEnd('ー');
            if ((textWithoutBar.Length > 0 && textWithoutBar.All(char.IsDigit)) || (text.Length == 1 && text.IsAsciiOrFullWidthLetter()))
            {
                return (false, null, null);
            }

            var textInHiragana = KanaConverter.ToHiragana(wordInfo.Text, convertLongVowelMark: false);
            List<int>? candidates;
            bool isStripped = false;
            string textStripped = "";
            string? desokuonText = null;

            if (wordInfo.PreMatchedCandidateWordIds is { Count: > 0 } constrainedIds)
            {
                candidates = new List<int>(constrainedIds);
            }
            else
            {
                // Kana surfaces reaching a word only via long-vowel rewrites need a kana-appropriate word (イエーイ ≠ 遺影).
                Func<int, bool>? normalizedTierGate = JapaneseTextHelper.IsAllKana(text) ? IsKanaAppropriateId : null;

                var collected = LookupCandidateCollector.CollectIds(_lookups, text,
                                                                    includeKanaNormalized: true, includeLongVowelStripped: true,
                                                                    normalizedTierGate: normalizedTierGate);

                // NormalizedForm catches variants: チックショー → チクショー (畜生), partial-kana 腹まき → 腹巻き.
                if (!string.IsNullOrEmpty(wordInfo.NormalizedForm) &&
                    wordInfo.NormalizedForm != text &&
                    (!NormalizedFormIntroducesKanji(text, wordInfo.NormalizedForm) || IsPartialKanaSpelling(text, wordInfo.NormalizedForm)))
                {
                    var normalizedCollected = LookupCandidateCollector.CollectIds(_lookups, wordInfo.NormalizedForm,
                                                                                  includeKanaNormalized: true,
                                                                                  includeLongVowelStripped: true,
                                                                                  normalizedTierGate: normalizedTierGate);
                    if (normalizedCollected.Count > 0)
                        collected = AppendDistinct(collected, normalizedCollected);
                }

                // Emphatic-sokuon kana (バッカ = 馬鹿) also tries the de-sokuon key; priority-less kanji collisions (麦価) then drop.
                if (text.Length >= 3 && JapaneseTextHelper.IsAllKana(text))
                {
                    var desokuon = RemoveInternalSokuon(text);
                    if (desokuon != text && desokuon.Length >= 2)
                    {
                        var desokuonCollected = LookupCandidateCollector.CollectIds(_lookups, desokuon,
                                                                                    includeKanaNormalized: true,
                                                                                    includeLongVowelStripped: false,
                                                                                    normalizedTierGate: IsKanaAppropriateId);
                        if (desokuonCollected.Count > 0)
                        {
                            desokuonText = desokuon;
                            collected = AppendDistinct(
                                collected.Where(id => IsKanaAppropriateId(id) || HasPrioritizedMeta(id)).ToList(),
                                desokuonCollected);
                        }
                    }
                }

                candidates = collected.Count > 0 ? collected : null;

                if (text.Contains('ー'))
                {
                    isStripped = true;
                    textStripped = text.Replace("ー", "");
                }
            }

            if (candidates is { Count: not 0 })
            {
                candidates.Sort();

                Dictionary<int, JmDictWord> wordCache;
                try
                {
                    wordCache = await GetWordsWithCache(candidates, batchWordCache);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error retrieving word cache: {ex.Message}");
                    return (false, null, null);
                }

                if (wordCache.Count == 0)
                {
                    return (false, null, null);
                }

                // A katakana hit bars words with no katakana form (カモン ≠ 家紋, フル ≠ 降る); 懐炉/カイロ still competes.
                if (wordInfo.PreMatchedCandidateWordIds is not { Count: > 0 }
                    && KanaScoringHelpers.IsPureKatakanaToken(text)
                    && _lookups.TryGetValue(text, out var directKatakanaIds))
                {
                    // Script is evidence for content words only: katakana function words are colloquial spelling (部屋ン中 = 部屋の中).
                    bool isFunctionWordToken = wordInfo.PartOfSpeech
                        is PartOfSpeech.Particle or PartOfSpeech.Auxiliary;

                    bool hasUsableDirectCandidate = !isFunctionWordToken && directKatakanaIds.Any(id =>
                        wordCache.TryGetValue(id, out var w)
                        && w.CachedPOS.Any(p => p is not (PartOfSpeech.Name or PartOfSpeech.Unknown)));

                    if (hasUsableDirectCandidate)
                    {
                        var directIdSet = new HashSet<int>(directKatakanaIds);
                        candidates = candidates.Where(id =>
                            directIdSet.Contains(id)
                            || (wordCache.TryGetValue(id, out var w)
                                && w.Forms.Any(f => KanaScoringHelpers.ContainsKatakana(f.Text)))).ToList();
                    }
                }

                bool isNameLikeSudachiNoun = PosMapper.IsNameLikeSudachiNoun(
                                                                             wordInfo.PartOfSpeech,
                                                                             wordInfo.PartOfSpeechSection1,
                                                                             wordInfo.PartOfSpeechSection2,
                                                                             wordInfo.PartOfSpeechSection3);

                bool isKanaSurfaceToken = JapaneseTextHelper.IsAllKana(text);

                bool hasAnyNonNameCandidate = false;
                var compatibleNonNameMatches = new List<JmDictWord>();
                var nameCandidates = new List<JmDictWord>();

                foreach (var id in candidates)
                {
                    if (!wordCache.TryGetValue(id, out var word)) continue;

                    var posList = word.CachedPOS;
                    bool hasNonNamePos = posList.Any(p => p is not (PartOfSpeech.Name or PartOfSpeech.Unknown));
                    if (hasNonNamePos)
                        hasAnyNonNameCandidate = true;

                    // Entries with both name and non-name tags count as non-name.
                    bool isPureNameEntry = !hasNonNamePos && posList.Contains(PartOfSpeech.Name);

                    // Stripped surfaces allow the interjection fallback (よー, こーら).
                    bool compatible = PosMapper.IsJmDictCompatibleWithSudachi(
                                                                              word.CachedPOS,
                                                                              wordInfo.PartOfSpeech,
                                                                              allowInterjectionFallback: isStripped,
                                                                              allowNounExpressionFallback: isKanaSurfaceToken
                                                                                  && isNameLikeSudachiNoun);

                    if (compatible && hasNonNamePos)
                    {
                        compatibleNonNameMatches.Add(word);
                        continue;
                    }

                    if (isPureNameEntry && (wordInfo.IsPersonNameContext || isNameLikeSudachiNoun))
                    {
                        nameCandidates.Add(word);
                    }
                }

                List<JmDictWord> candidatePool;
                bool isNameContext;

                if (wordInfo.IsPersonNameContext && nameCandidates.Count > 0)
                {
                    candidatePool = nameCandidates;
                    isNameContext = true;
                }
                else if (isNameLikeSudachiNoun && nameCandidates.Count > 0)
                {
                    candidatePool = new List<JmDictWord>(compatibleNonNameMatches);
                    candidatePool.AddRange(nameCandidates);
                    isNameContext = true;
                }
                else if (compatibleNonNameMatches.Count > 0)
                {
                    candidatePool = compatibleNonNameMatches;
                    isNameContext = false;
                }
                else if (!hasAnyNonNameCandidate && nameCandidates.Count > 0)
                {
                    candidatePool = nameCandidates;
                    isNameContext = true;
                }
                else if (hasAnyNonNameCandidate)
                {
                    // POS-relaxed fallback admits any non-name entry, except kana exclamations into kanji words (イエイ → 遺影).
                    bool requireKanaAppropriate = wordInfo.IsKanaExclamation;
                    foreach (var id in candidates)
                    {
                        if (!wordCache.TryGetValue(id, out var word)) continue;
                        // Exact-surface forms are real spellings, not collisions (あなた → 貴方, ファルマ → name).
                        if (requireKanaAppropriate && !IsKanaAppropriateId(id) &&
                            !word.Forms.Any(f => f.Text == text))
                            continue;
                        var posList = word.CachedPOS;
                        if (posList.Any(p => p is not (PartOfSpeech.Name or PartOfSpeech.Unknown)))
                            compatibleNonNameMatches.Add(word);
                    }

                    candidatePool = compatibleNonNameMatches;
                    isNameContext = false;
                }
                else
                {
                    var lastResortCandidates = new List<JmDictWord>();
                    bool surfaceIsHiragana = WanaKana.IsHiragana(text);
                    foreach (var id in candidates)
                    {
                        if (!wordCache.TryGetValue(id, out var word))
                            continue;

                        // Hiragana reaching a name only via the katakana fold is onomatopoeia (ひゅーん ≠ ヒューン).
                        if (surfaceIsHiragana &&
                            word.CachedPOS.All(p => p is PartOfSpeech.Name or PartOfSpeech.Unknown) &&
                            !word.Forms.Any(f => f.Text == text))
                            continue;

                        lastResortCandidates.Add(word);
                    }

                    if (lastResortCandidates.Count > 0)
                    {
                        candidatePool = lastResortCandidates;
                        isNameContext = true;
                    }
                    else
                    {
                        return (false, null, null);
                    }
                }

                // Surviving Suffix POS means attached to a noun: pure suffixes (め=奴, ら, ども) beat noun/suffix hybrids like 目.
                if (wordInfo.PartOfSpeech == PartOfSpeech.Suffix && !isNameContext)
                {
                    var pureSuffixes = candidatePool.FindAll(w =>
                        (w.CachedPOSMask & (PosMask.Bit(PartOfSpeech.Suffix) | PosMask.Bit(PartOfSpeech.NounSuffix))) != 0 &&
                        (w.CachedPOSMask & PosMask.NounLike) == 0);
                    if (pureSuffixes.Count > 0)
                        candidatePool = pureSuffixes;
                }

                var allFormCandidates = new List<FormCandidate>();
                foreach (JmDictWord word in candidatePool)
                {
                    var forms = FormCandidateFactory.EnumerateCandidateForms(word, textInHiragana, allowLooseLvmMatch: true, surface: text);
                    allFormCandidates.AddRange(forms);

                    // Gemination fallback words match only via the de-sokuon text (バッカ → バカ → 馬鹿).
                    if (desokuonText != null)
                    {
                        var desokuonHira = KanaConverter.ToHiragana(desokuonText, convertLongVowelMark: false);
                        if (desokuonHira != textInHiragana)
                            allFormCandidates.AddRange(
                                FormCandidateFactory.EnumerateCandidateForms(word, desokuonHira, allowLooseLvmMatch: true,
                                                                             surface: desokuonText));
                    }

                    if (!isStripped)
                        continue;

                    var strippedHira = KanaConverter.ToHiragana(textStripped, convertLongVowelMark: false);
                    if (strippedHira == textInHiragana)
                        continue;

                    var strippedForms =
                        FormCandidateFactory.EnumerateCandidateForms(word, strippedHira, allowLooseLvmMatch: true, surface: textStripped);
                    allFormCandidates.AddRange(strippedForms);
                }

                var (bestPair, margin) = PickBestFormCandidate(allFormCandidates, text,
                                                               wordInfo.DictionaryForm, wordInfo.NormalizedForm,
                                                               isNameContext,
                                                               diagnostics,
                                                               sudachiReading: wordInfo.Reading,
                                                               sudachiPOS: wordInfo.PartOfSpeech,
                                                               isSudachiPossibleDependant: wordInfo.HasPartOfSpeechSection(PartOfSpeechSection.PossibleDependant),
                                                               isSudachiNameGuess: isNameLikeSudachiNoun && !wordInfo.IsPersonNameContext);

                // Resegmented tokens break scorer ties with the frequency-best candidate chosen at resegmentation.
                if (margin == 0
                    && wordInfo.PreMatchedCandidateWordIds != null
                    && wordInfo.PreMatchedWordId is { } preferredId)
                {
                    var preferred = allFormCandidates
                                    .Where(c => c.Word.WordId == preferredId)
                                    .MaxBy(c => c.TotalScore);
                    if (preferred != null && preferred.TotalScore >= bestPair!.TotalScore)
                        bestPair = preferred;
                }

                if (bestPair == null)
                    return (false, null, null);

                if (desokuonText != null)
                    bestPair = PreferScriptExactDesokuonForm(bestPair, allFormCandidates, desokuonText);

                DeckWord deckWord = new()
                                    {
                                        WordId = bestPair.Word.WordId, OriginalText = wordInfo.Text,
                                        ReadingIndex = bestPair.ReadingIndex,
                                        PartsOfSpeech = [..bestPair.Word.CachedPOS], Origin = bestPair.Word.Origin
                                    };
                return (true, deckWord, margin);
            }

            return (false, null, null);
        }

        private static async Task<(bool success, DeckWord? word, int? margin)> DeconjugateVerbOrAdjective(
            WordInfo wordInfo, Deconjugator deconjugator,
            ParserDiagnostics? diagnostics = null,
            ConcurrentDictionary<int, JmDictWord>? batchWordCache = null)
        {
            // Before WanaKana, which can't convert full-width digits.
            if (IsNumberOrSingleLetter(wordInfo.Text))
                return (false, null, null);

            var normalizedText = KanaNormalizer.Normalize(KanaConverter.ToHiragana(wordInfo.Text));

            if (normalizedText.Length == 1 && normalizedText.IsAsciiOrFullWidthLetter())
            {
                return (false, null, null);
            }

            var (deconjugated, candidates, fromReadingChannel) =
                CollectVerbAdjectiveCandidates(wordInfo, deconjugator, normalizedText);

            var baseDictionaryWord = KanaConverter.ToHiragana(wordInfo.DictionaryForm.Replace("ゎ", "わ").Replace("ヮ", "わ"),
                                                              convertLongVowelMark: false);
            var (allCandidateIds, directSurfaceIds) =
                PrioritiseAndCollectCandidateIds(wordInfo, candidates, baseDictionaryWord);

            if (allCandidateIds.Count == 0)
                return (false, null, null);

            Dictionary<int, JmDictWord> wordCache;
            try
            {
                wordCache = await GetWordsWithCache(allCandidateIds, batchWordCache);

                if (wordCache.Count == 0)
                {
                    return (false, null, null);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error retrieving verb/adjective word cache: {ex.Message}");
                return (false, null, null);
            }

            var (matches, filteredSuruNounIds) = await FilterAndMatchCandidates(
                wordInfo, deconjugated, candidates, wordCache, fromReadingChannel, normalizedText,
                baseDictionaryWord, batchWordCache);

            if (matches.Count == 0)
            {
                return (false, null, null);
            }

            var allFormCandidates = EnumerateMatchAndSurfaceCandidates(
                wordInfo, matches, directSurfaceIds, filteredSuruNounIds, wordCache,
                normalizedText, baseDictionaryWord);

            var (bestPair, margin) = PickBestFormCandidate(allFormCandidates, wordInfo.Text,
                                                           wordInfo.DictionaryForm, wordInfo.NormalizedForm,
                                                           isNameContext: wordInfo.IsPersonNameContext,
                                                           diagnostics,
                                                           sudachiReading: wordInfo.Reading,
                                                           sudachiPOS: wordInfo.PartOfSpeech,
                                                           isSudachiPossibleDependant: wordInfo.HasPartOfSpeechSection(PartOfSpeechSection.PossibleDependant));

            (bestPair, margin) = ApplyConjugationChainOverrides(bestPair, margin, allFormCandidates, wordInfo);

            if (bestPair == null)
                return (false, null, null);

            DeckWord deckWord = new()
                                {
                                    WordId = bestPair.Word.WordId, OriginalText = wordInfo.Text,
                                    ReadingIndex = bestPair.ReadingIndex, Conjugations =
                                        bestPair.DeconjForm?.Process is ["casual kind request"] &&
                                        bestPair.Word.PartsOfSpeech.Contains("adj-na")
                                            ? []
                                            : bestPair.DeconjForm?.Process.ToList() ?? [],
                                    PartsOfSpeech = [..bestPair.Word.CachedPOS], Origin = bestPair.Word.Origin
                                };

            return (true, deckWord, margin);
        }

        private static (List<DeconjugationForm> deconjugated, List<(DeconjugationForm form, List<int> ids)> candidates,
            bool fromReadingChannel) CollectVerbAdjectiveCandidates(WordInfo wordInfo, Deconjugator deconjugator,
                                                                    string normalizedText)
        {
            var deconjugated = deconjugator.Deconjugate(normalizedText).ToList();

            // Deconjugating a katakana noun into a kanji word fabricates vocabulary (ハガナ → 剥ぐ); ヤバイ → やばい stays.
            bool katakanaNounSurface = wordInfo.IsKatakanaNounSurface;

            List<(DeconjugationForm form, List<int> ids)> candidates = new();
            foreach (var form in deconjugated)
            {
                if (_lookups.TryGetValue(form.Text, out List<int>? lookup))
                {
                    // A suru-noun stem (tagged n: アクシュシヨウ → あくしゅ+しよう) is the noun itself, not fabricated.
                    if (katakanaNounSurface && form.Process.Length > 0 && !form.Tags.Contains("n"))
                    {
                        var kanaIds = lookup.Where(IsKanaAppropriateId).ToList();
                        if (kanaIds.Count == 0)
                            continue;
                        candidates.Add((form, kanaIds));
                        continue;
                    }

                    candidates.Add((form, lookup));
                }
                else if (_partialKanaPredicates.GetValueOrDefault(form.Text) is { } partial)
                {
                    candidates.Add((new DeconjugationForm(partial.Spelling, form.OriginalText, form.Tags, form.SeenChain, form.Process),
                                    [partial.WordId]));
                }
            }

            // Kana-for-kanji spellings (帰りつけた) deconjugate to non-keys, so deconjugate the reading when nothing else can.
            // Excludes single kanji and digit tokens, whose readings hit homophones (髀 → 蒲桃, ３万 → 散漫).
            bool fromReadingChannel = false;
            if (candidates.Count == 0 && wordInfo.Text.Length >= 2 &&
                wordInfo.Text.Any(JapaneseTextHelper.IsKanji) &&
                !wordInfo.Text.Any(c => char.IsDigit(c) || c is >= '０' and <= '９') &&
                !string.IsNullOrEmpty(wordInfo.Reading) &&
                !DictOrNormalizedFormHasLookup(wordInfo))
            {
                var readingHiragana = KanaNormalizer.Normalize(KanaConverter.ToHiragana(wordInfo.Reading));
                if (readingHiragana != normalizedText && WanaKana.IsHiragana(readingHiragana))
                {
                    foreach (var form in deconjugator.Deconjugate(readingHiragana))
                    {
                        if (_lookups.TryGetValue(form.Text, out List<int>? lookup))
                        {
                            candidates.Add((form, lookup));
                            fromReadingChannel = true;
                        }
                    }
                }
            }

            return (deconjugated, candidates, fromReadingChannel);
        }

        private static (List<int> allCandidateIds, List<int> directSurfaceIds) PrioritiseAndCollectCandidateIds(
            WordInfo wordInfo, List<(DeconjugationForm form, List<int> ids)> candidates, string baseDictionaryWord)
        {
            bool tryDictionaryFormFallback = candidates.Count == 0 && !string.IsNullOrEmpty(wordInfo.DictionaryForm);

            var baseDictionaryWordIndex = candidates.FindIndex(c => c.form.Text == baseDictionaryWord);
            if (baseDictionaryWordIndex != -1)
            {
                var baseDictionaryWordCandidate = candidates[baseDictionaryWordIndex];
                candidates.RemoveAt(baseDictionaryWordIndex);
                candidates.Insert(0, baseDictionaryWordCandidate);
            }

            var baseWord = KanaConverter.ToHiragana(wordInfo.Text);
            var baseWordIndex = candidates.FindIndex(c => c.form.Text == baseWord);
            if (baseWordIndex != -1 && candidates[0].form.Text != baseDictionaryWord)
            {
                var baseWordCandidate = candidates[baseWordIndex];
                candidates.RemoveAt(baseWordIndex);
                candidates.Insert(0, baseWordCandidate);
            }

            var seenIds = new HashSet<int>();
            var allCandidateIds = new List<int>();
            foreach (var c in candidates)
                foreach (var id in c.ids)
                    if (seenIds.Add(id))
                        allCandidateIds.Add(id);

            if (tryDictionaryFormFallback)
            {
                if (_lookups.TryGetValue(baseDictionaryWord, out List<int>? dictFormLookupIds) ||
                    _lookups.TryGetValue(wordInfo.DictionaryForm, out dictFormLookupIds))
                {
                    if (dictFormLookupIds is { Count: > 0 })
                    {
                        foreach (var id in dictFormLookupIds)
                            if (seenIds.Add(id))
                                allCandidateIds.Add(id);
                    }
                }

                // 多き: DictionaryForm 多し, NormalizedForm 多い.
                if (dictFormLookupIds is not { Count: > 0 } && !string.IsNullOrEmpty(wordInfo.NormalizedForm)
                    && !NormalizedFormIntroducesKanji(wordInfo.Text, wordInfo.NormalizedForm))
                {
                    var normalizedHiragana = KanaConverter.ToHiragana(wordInfo.NormalizedForm,
                                                                      convertLongVowelMark: false);
                    if (_lookups.TryGetValue(normalizedHiragana, out dictFormLookupIds) ||
                        _lookups.TryGetValue(wordInfo.NormalizedForm, out dictFormLookupIds))
                    {
                        if (dictFormLookupIds is { Count: > 0 })
                        {
                            foreach (var id in dictFormLookupIds)
                                if (seenIds.Add(id))
                                    allCandidateIds.Add(id);
                        }
                    }
                }
            }

            // Exact-surface entries (adverb 悪しからず, not deconjugated 悪しい); keep the full set, matches were POS-filtered.
            var directSurfaceIds = LookupCandidateCollector.CollectIds(_lookups, wordInfo.Text, includeKanaNormalized: false);
            foreach (var id in directSurfaceIds)
                if (seenIds.Add(id))
                    allCandidateIds.Add(id);

            return (allCandidateIds, directSurfaceIds);
        }

        private static async Task<(List<(JmDictWord word, DeconjugationForm form)> matches, HashSet<int>? filteredSuruNounIds)>
            FilterAndMatchCandidates(WordInfo wordInfo,
                                     List<DeconjugationForm> deconjugated,
                                     List<(DeconjugationForm form, List<int> ids)> candidates,
                                     Dictionary<int, JmDictWord> wordCache, bool fromReadingChannel,
                                     string normalizedText, string baseDictionaryWord,
                                     ConcurrentDictionary<int, JmDictWord>? batchWordCache)
        {
            // Reading-derived candidates must share a kanji with the token (帰りつけた/帰り着く), or any homophone wins.
            if (fromReadingChannel)
            {
                var surfaceKanji = wordInfo.Text.Where(JapaneseTextHelper.IsKanji).ToArray();
                for (int ci = candidates.Count - 1; ci >= 0; ci--)
                {
                    var kept = candidates[ci].ids.Where(id => wordCache.TryGetValue(id, out var w)
                                   && w.Forms.Any(f => f.Text.IndexOfAny(surfaceKanji) >= 0)).ToList();
                    if (kept.Count > 0)
                        candidates[ci] = (candidates[ci].form, kept);
                    else
                        candidates.RemoveAt(ci);
                }
            }

            var matchResults = DeconjugationMatcher.FilterMatches(candidates, wordCache, wordInfo.PartOfSpeech);
            List<(JmDictWord word, DeconjugationForm form)> matches = matchResults.Select(m => (m.Word, m.Form)).ToList();

            // When DictionaryForm differs (いかん → いく), drop vs-only identity matches so 移管 can't beat 行かん/行く.
            HashSet<int>? filteredSuruNounIds = null;
            if (matches.Count > 1 && normalizedText != baseDictionaryWord && !string.IsNullOrEmpty(baseDictionaryWord))
            {
                bool hasDictFormMatch = matches.Any(m => m.form.Text == baseDictionaryWord && m.form.Process.Length > 0);
                if (hasDictFormMatch)
                {
                    filteredSuruNounIds = matches
                                          .Where(m => m.form.Process.Length == 0 &&
                                                      FormCandidateFactory.IsSuruNounWithoutExpression(m.word.PartsOfSpeech))
                                          .Select(m => m.word.WordId)
                                          .ToHashSet();
                    if (filteredSuruNounIds.Count > 0)
                        matches.RemoveAll(m => filteredSuruNounIds.Contains(m.word.WordId));
                    else
                        filteredSuruNounIds = null;
                }
            }

            if (matches.Count == 0)
            {
                if (!string.IsNullOrEmpty(wordInfo.DictionaryForm))
                {
                    await TryFallbackLookup(wordInfo.DictionaryForm.Replace("ゎ", "わ").Replace("ヮ", "わ"),
                        wordInfo, deconjugated, matches, batchWordCache);
                }

                if (matches.Count == 0 && !string.IsNullOrEmpty(wordInfo.NormalizedForm) &&
                    wordInfo.NormalizedForm != wordInfo.DictionaryForm &&
                    !NormalizedFormIntroducesKanji(wordInfo.Text, wordInfo.NormalizedForm))
                {
                    await TryFallbackLookup(wordInfo.NormalizedForm,
                        wordInfo, deconjugated, matches, batchWordCache, baseDictionaryWord);
                }

                // POS-relaxed fallback: any non-name entry, still validating deconjugation tags.
                if (matches.Count == 0)
                {
                    foreach (var m in DeconjugationMatcher.FilterMatches(candidates, wordCache, wordInfo.PartOfSpeech,
                                                                         strictPosCheck: false))
                        matches.Add((m.Word, m.Form));
                }
            }

            return (matches, filteredSuruNounIds);
        }

        private static List<FormCandidate> EnumerateMatchAndSurfaceCandidates(
            WordInfo wordInfo, List<(JmDictWord word, DeconjugationForm form)> matches,
            List<int> directSurfaceIds, HashSet<int>? filteredSuruNounIds,
            Dictionary<int, JmDictWord> wordCache, string normalizedText, string baseDictionaryWord)
        {
            // Each match's deconjForm.Text is the targetHiragana for phonetic gating.
            var allFormCandidates = new List<FormCandidate>();
            foreach (var match in matches)
            {
                var formCandidates = FormCandidateFactory.EnumerateCandidateForms(match.word, match.form.Text,
                                                                                  allowLooseLvmMatch: true, deconjForm: match.form,
                                                                                  surface: wordInfo.Text);
                allFormCandidates.AddRange(formCandidates);
            }

            // Words already in matches are skipped (a duplicate fakes margin=0); POS-incompatible ones are marked for penalty.
            var matchedWordIds = new HashSet<int>(matches.Select(m => m.word.WordId));
            // A merged inflection whose deconjugation confirms DictionaryForm (いない → 居る) drops POS-incompatible 以内.
            // Merged tokens only: single-token ambiguity (いい as adj vs verb いう) still competes.
            bool hasMergeConfirmedDeconj = wordInfo.IsMergedInflection &&
                matches.Any(m => m.form.Text == baseDictionaryWord && m.form.Process.Length > 0);
            var pastFormProcess = matches.FirstOrDefault(m => m.form.Process.Contains("past")).form?.Process;
            foreach (var id in directSurfaceIds)
            {
                if (matchedWordIds.Contains(id)) continue;
                if (filteredSuruNounIds != null && filteredSuruNounIds.Contains(id)) continue;
                if (!wordCache.TryGetValue(id, out var directWord)) continue;
                var posList = directWord.CachedPOS;
                if (!posList.Any(p => p is not (PartOfSpeech.Name or PartOfSpeech.Unknown))) continue;
                bool isPosIncompat = matches.Count > 0 &&
                                     !PosMapper.IsJmDictCompatibleWithSudachi(directWord.CachedPOS, wordInfo.PartOfSpeech);
                if (isPosIncompat && hasMergeConfirmedDeconj)
                    continue;
                if (pastFormProcess != null
                    && FormCandidateSelector.IsUnattestedInterjectionOverPastForm(directWord, pastFormProcess))
                    continue;
                var forms = FormCandidateFactory.EnumerateCandidateForms(directWord, normalizedText, allowLooseLvmMatch: true,
                                                                         surface: wordInfo.Text);
                if (isPosIncompat)
                    foreach (var f in forms)
                        f.IsPosIncompatibleDirectSurface = true;
                allFormCandidates.AddRange(forms);
            }

            return allFormCandidates;
        }

        private static (FormCandidate? bestPair, int? margin) ApplyConjugationChainOverrides(
            FormCandidate? bestPair, int? margin, List<FormCandidate> allFormCandidates, WordInfo wordInfo)
        {
            // 行けよ is almost always 行く's imperative, rarely potential 行ける's.
            if (bestPair != null
                && wordInfo.IsImperative
                && !string.IsNullOrEmpty(wordInfo.NormalizedForm)
                && wordInfo.NormalizedForm != wordInfo.DictionaryForm)
            {
                var normalizedHira = KanaConverter.ToHiragana(wordInfo.NormalizedForm,
                                                              convertLongVowelMark: false);
                var normalizedFormHira = KanaNormalizer.Normalize(normalizedHira);

                var baseVerbCandidate = allFormCandidates
                                        .Where(c => c.Form.Text == wordInfo.NormalizedForm
                                                    || KanaNormalizer.Normalize(
                                                                                KanaConverter.ToHiragana(c.Form.Text,
                                                                                    convertLongVowelMark: false)) ==
                                                    normalizedFormHira)
                                        .OrderByDescending(c => ScoringPolicy.EffectiveScore(c))
                                        .FirstOrDefault();

                if (baseVerbCandidate != null)
                {
                    bestPair = baseVerbCandidate;
                    margin = ScoringPolicy.HighConfidenceThreshold;
                }
            }

            // Sudachi's ん was negative ぬ, but the shorter slurred-る chain wins (認められん as non-negative), so swap chains.
            // margin stays: the word is unchanged, and lowering it would trigger a resegmentation re-cut.
            if (bestPair != null && wordInfo.IsSlurredNegative
                && bestPair.DeconjForm?.Process.Any(p => p.Contains("negative")) != true)
            {
                var negativeChain = allFormCandidates
                                    .Where(c => c.Word.WordId == bestPair.Word.WordId
                                                && c.DeconjForm?.Process.Any(p => p.Contains("negative")) == true)
                                    .OrderByDescending(c => ScoringPolicy.EffectiveScore(c))
                                    .FirstOrDefault();
                if (negativeChain != null)
                    bestPair = negativeChain;
            }

            return (bestPair, margin);
        }

        private static bool IsGodanClassTag(string tag) => tag.StartsWith("v5", StringComparison.Ordinal) || tag.StartsWith("v4", StringComparison.Ordinal);

        private static bool IsIchidanOnlyVerb(List<string> partsOfSpeech) =>
            partsOfSpeech.Any(p => p is "v1" or "v1-s")
            && !partsOfSpeech.Any(p => IsGodanClassTag(p) || p.StartsWith("v2", StringComparison.Ordinal)
                                       || p.StartsWith("vs", StringComparison.Ordinal) || p is "vk" or "vz");

        private static async Task TryFallbackLookup(
            string formText,
            WordInfo wordInfo,
            List<DeconjugationForm> deconjugated,
            List<(JmDictWord word, DeconjugationForm form)> matches,
            ConcurrentDictionary<int, JmDictWord>? batchWordCache,
            string? extraProcessPrefix = null)
        {
            var formHiragana = KanaConverter.ToHiragana(formText, convertLongVowelMark: false);
            if (!_lookups.TryGetValue(formHiragana, out List<int>? lookupIds) &&
                !_lookups.TryGetValue(formText, out lookupIds))
                return;
            if (lookupIds is not { Count: > 0 })
                return;

            try
            {
                var wordCache = await GetWordsWithCache(lookupIds, batchWordCache);
                var recoveredProcess = deconjugated
                    .Where(d => d.Process.Length > 0 &&
                                (d.Text.StartsWith(formHiragana, StringComparison.Ordinal) ||
                                 (extraProcessPrefix != null && d.Text.StartsWith(extraProcessPrefix, StringComparison.Ordinal))))
                    .MinBy(d => d.Text.Length)?.Process
                    ?.Where(p => !string.IsNullOrEmpty(p)).ToList() ?? [];
                // Imperatives are left out: godan 食べれ/起きれ is also ichidan ら抜き, and the deconjugator only reads the godan side.
                var verbClassTags = deconjugated
                    .Where(d => d.Process.Length > 0 && d.Text == formHiragana && !d.Process.Contains("imperative"))
                    .Select(d => PosMapper.GetLastValidatableDeconjTag(d.Tags))
                    .Where(t => t != null && t[0] == 'v')
                    .Select(t => t!)
                    .ToList();
                // Truncated godan forms read as ichidan (揺 of 揺られる, 帰ろ) and stretched vowels as volitional (やめろー), so neither is godan evidence.
                bool godanEvidence = verbClassTags.Count > 0
                                     && verbClassTags.All(IsGodanClassTag)
                                     && !wordInfo.Text.Contains('ー');
                foreach (var word in wordCache.Values)
                {
                    // Godan evidence rules out an ichidan-only entry: 癒り is 治る, not ichidan 癒る (いる).
                    if (godanEvidence && IsIchidanOnlyVerb(word.PartsOfSpeech))
                        continue;

                    if (word.CachedPOS.Contains(wordInfo.PartOfSpeech))
                    {
                        var form = new DeconjugationForm(formHiragana, wordInfo.Text,
                            new List<string>(), new HashSet<string>(), recoveredProcess);
                        matches.Add((word, form));
                    }
                }
            }
            catch
            {
            }
        }
    }
}

using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.Grammar;
using Jiten.Parser.Resolution;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        /// <summary>Splits Xして only when X completes a noun compound with preceding nouns (物々 + 交換して → 物々交換 + して).</summary>
        private static void SplitSuruInflectionsForNounCompounding(List<SentenceInfo> sentences)
        {
            static string? GetSuruSplitSuffixPrefix(string surface)
            {
                // Kept small to avoid standalone auxiliary chains; prefix match also covers trailing auxiliaries (交換しておかない).
                if (surface.StartsWith("して", StringComparison.Ordinal)) return "して";
                if (surface.StartsWith("した", StringComparison.Ordinal)) return "した";
                if (surface.StartsWith("し", StringComparison.Ordinal)) return "し";
                // Passive/causative chains (指名手配されている, 強制させる) recover their compound the same way.
                if (surface.StartsWith("され", StringComparison.Ordinal)) return "され";
                if (surface.StartsWith("させ", StringComparison.Ordinal)) return "させ";
                return null;
            }

            static bool HasLookup(string key, Dictionary<string, List<int>> lookups)
            {
                if (lookups.TryGetValue(key, out var ids) && ids.Count > 0)
                    return true;

                var hiraganaKey = KanaConverter.ToHiragana(key, convertLongVowelMark: false);
                return hiraganaKey != key &&
                       lookups.TryGetValue(hiraganaKey, out ids) &&
                       ids.Count > 0;
            }

            foreach (var sentence in sentences)
            {
                if (sentence.Words.Count < 2)
                    continue;

                for (int i = 1; i < sentence.Words.Count; i++)
                {
                    var (word, position, length) = sentence.Words[i];

                    if (string.IsNullOrEmpty(word.DictionaryForm))
                        continue;

                    string baseNoun;
                    if (word.DictionaryForm.EndsWith("する", StringComparison.Ordinal) && word.DictionaryForm.Length > 2)
                    {
                        baseNoun = word.DictionaryForm[..^2];
                    }
                    else if (word.HasPartOfSpeechSection(PartOfSpeechSection.PossibleSuru))
                    {
                        // CombineVerbDependantsSuru keeps the noun stem as DictionaryForm (交換してる → 交換).
                        baseNoun = word.DictionaryForm;
                    }
                    else
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(baseNoun))
                        continue;

                    if (!word.Text.StartsWith(baseNoun, StringComparison.Ordinal))
                        continue;

                    var suffixSurface = word.Text[baseNoun.Length..];
                    var allowedSuffix = GetSuruSplitSuffixPrefix(suffixSurface);
                    if (allowedSuffix == null)
                        continue;

                    // Longest window first: up to 4 preceding nouns + baseNoun.
                    int bestStart = -1;
                    for (int windowSize = Math.Min(5, i + 1); windowSize >= 2; windowSize--)
                    {
                        int nounCount = windowSize - 1;
                        int start = i - nounCount;
                        if (start < 0) continue;

                        bool allNouns = true;
                        for (int j = start; j < i; j++)
                        {
                            if (!PosMapper.IsNounForCompounding(sentence.Words[j].word.PartOfSpeech))
                            {
                                allNouns = false;
                                break;
                            }
                        }

                        if (!allNouns) continue;

                        var prefix = ConcatTokenTexts(sentence.Words, start, nounCount);
                        var combined = prefix + baseNoun;
                        if (HasLookup(combined, _lookups))
                        {
                            bestStart = start;
                            break;
                        }
                    }

                    if (bestStart == -1)
                        continue;

                    // Sudachi readings aren't preserved: merged tokens carry only the accumulator reading.
                    var nounWord = word.Recut(baseNoun, KanaConverter.ToHiragana(baseNoun, convertLongVowelMark: false),
                        pos: PartOfSpeech.Noun,
                        normalized: string.IsNullOrEmpty(word.NormalizedForm) ? baseNoun : word.NormalizedForm);

                    // The auxiliary chain (しておかない) stays one token.
                    var suruWord = WordInfo.Fresh(suffixSurface, KanaConverter.ToHiragana(suffixSurface, convertLongVowelMark: false),
                        PartOfSpeech.Verb, lemma: "する");
                    if (suffixSurface == "し")
                        suruWord.PinTo(1157170, 1);

                    int baseLen = nounWord.Text.Length;
                    int suffixLen = suruWord.Text.Length;

                    sentence.Words[i] = (nounWord, position, baseLen);
                    sentence.Words.Insert(i + 1, (suruWord, position + baseLen, suffixLen));
                    i++;
                }
            }
        }

        private static void CombineCompounds(List<SentenceInfo> sentences)
        {
            foreach (var sentence in sentences)
            {
                if (sentence.Words.Count < 2)
                    continue;

                var words = sentence.Words;
                var wordInfos = new List<WordInfo>(words.Count);
                for (int w = 0; w < words.Count; w++)
                    wordInfos.Add(words[w].word);

                var tokenHashes = new long[wordInfos.Count];
                for (int w = 0; w < wordInfos.Count; w++)
                    tokenHashes[w] = HiraRollingHash(wordInfos[w].Text);

                // Built right-to-left and only once a compound is found; untouched sentences keep their list.
                List<(WordInfo word, int position, int length)>? result = null;

                for (int i = wordInfos.Count - 1; i >= 0; i--)
                {
                    var word = wordInfos[i];

                    // Na-adjectives anchor expression windows only (見るも無残), like nouns; plain compounds would over-merge.
                    if (word.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.IAdjective or PartOfSpeech.Expression or PartOfSpeech.Suffix
                        or PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Name or PartOfSpeech.NaAdjective)
                    {
                        bool nounTrigger = word.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Name
                            or PartOfSpeech.NaAdjective;
                        var match = TryMatchCompounds(wordInfos, i, tokenHashes, forceExpressionOnly: nounTrigger);

                        // Hard pins are never swallowed (ぶん in ４分の１ ≠ ４分); soft pins stay absorbable (臆病風に吹かれる).
                        if (match.HasValue)
                        {
                            for (int j = match.Value.startIndex; j <= i && match.HasValue; j++)
                                if (wordInfos[j] is { HardPinned: true, PreMatchedWordId: not null })
                                    match = null;
                        }

                        if (match.HasValue && IsHomophoneOfExpression(sentence.Words, match.Value.startIndex,
                                wordInfos[match.Value.startIndex].Text, match.Value.dictionaryForm))
                            match = null;

                        if (match.HasValue)
                        {
                            var (startIndex, dictForm, wordId) = match.Value;

                            var startPosition = sentence.Words[startIndex].position;
                            int combinedLength = 0;
                            for (int j = startIndex; j <= i; j++)
                            {
                                combinedLength += sentence.Words[j].length;
                            }

                            var originalText = ConcatWordInfoTexts(wordInfos, startIndex, i - startIndex + 1);
                            var combinedReading = ConcatWordInfoReadings(wordInfos, startIndex, i - startIndex + 1);

                            List<string>? conjugations = null;
                            if (originalText != dictForm)
                            {
                                var hiraText = KanaConverter.ToHiragana(originalText);
                                var hiraDictForm = KanaConverter.ToHiragana(dictForm);
                                if (hiraText != hiraDictForm)
                                {
                                    var matchingForm = Deconjugator.Instance.Deconjugate(hiraText)
                                                                   .FirstOrDefault(d => d.Text == hiraDictForm);
                                    if (matchingForm != null)
                                        conjugations = matchingForm.Process.ToList();
                                }
                            }

                            var combinedWordInfo = WordInfo.Fresh(originalText, KanaConverter.ToHiragana(combinedReading),
                                PartOfSpeech.Expression, lemma: dictForm).PinTo(wordId, conjugations: conjugations);

                            if (result == null)
                            {
                                result = new List<(WordInfo word, int position, int length)>(sentence.Words.Count);
                                for (int j = wordInfos.Count - 1; j > i; j--)
                                    result.Add(sentence.Words[j]);
                            }
                            result.Add((combinedWordInfo, startPosition, combinedLength));
                            i = startIndex;
                            continue;
                        }
                    }

                    result?.Add(sentence.Words[i]);
                }

                if (result == null)
                    continue;
                result.Reverse();
                sentence.Words = result;
            }
        }

        // Curated: most particles over-merge (とは, には); しか only ever heads しかない/しかねぇ.
        private static readonly HashSet<string> ParticleExpressionOpeners = ["しか"];

        // Curated, not entry-derived: many X+に pairs are genuine case particles (それに気づいた, 外に出る).
        private static readonly HashSet<string> LexicalizedAdverbPairs = ["フルに", "無性に", "意地でも", "絶対に", "徐々に"];

        /// <summary>Merges X的+に, curated X+に pairs and lexicalized Noun+ほど (山ほど; 三日ほど stays split).</summary>
        private static void CombineLexicalAdverbs(List<SentenceInfo> sentences)
        {
            foreach (var sentence in sentences)
            {
                var words = sentence.Words;
                if (words.Count < 2)
                    continue;

                List<(WordInfo word, int position, int length)>? result = null;

                for (int i = 0; i < words.Count; i++)
                {
                    var (word, _, _) = words[i];

                    // としたら is suppositional (ためだとしたら) except after a volitional, where it's とする "try to" (押そうとしたら).
                    if (i + 1 < words.Count
                        && word is { Text: "と", PartOfSpeech: PartOfSpeech.Particle }
                        && words[i + 1].word.Text is "したら" or "すれば" or "すると"
                        && words[i + 1].word.DictionaryForm is "する" or "為る"
                        && !(i > 0 && IsVolitionalSurface(words[i - 1].word.Text))
                        && HasConjunctionEntry(word.Text + words[i + 1].word.Text))
                    {
                        var next = words[i + 1];
                        var combinedText = word.Text + next.word.Text;
                        var merged = word.Recut(combinedText, word.Reading + next.word.Reading, pos: PartOfSpeech.Conjunction,
                            end: next.word.EndOffset);
                        result ??= CopySentencePrefix(words, i);
                        result.Add((merged, words[i].position, words[i].length + next.length));
                        i++;
                        continue;
                    }

                    if (i + 1 < words.Count
                        && word.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                            or PartOfSpeech.NaAdjective or PartOfSpeech.NominalAdjective)
                    {
                        var next = words[i + 1];
                        bool isNiPair = next.word.Text == "に"
                                        && next.word.PartOfSpeech is PartOfSpeech.Particle or PartOfSpeech.Auxiliary
                                        && word.Text.EndsWith('的');
                        bool isCuratedPair = next.word.Text is "に" or "でも"
                                             && LexicalizedAdverbPairs.Contains(word.Text + next.word.Text);
                        bool isHodoPair = next.word.Text == "ほど"
                                          && next.word.PartOfSpeech == PartOfSpeech.Particle;
                        // 先に tails always merge (一足先に); には only clause-initially, since mid-clause it's case+topic (その時には).
                        bool isSakiNiPair = next.word.Text == "先に";
                        bool isNiwaPair = next.word.Text == "には"
                                          && next.word.PartOfSpeech == PartOfSpeech.Particle
                                          && (i == 0 || words[i - 1].word.PartOfSpeech
                                              is PartOfSpeech.Symbol or PartOfSpeech.SupplementarySymbol or PartOfSpeech.BlankSpace);

                        if ((isNiPair || isCuratedPair || isHodoPair || isSakiNiPair || isNiwaPair)
                            && HasLexicalAdverbEntry(word.Text + next.word.Text))
                        {
                            var combinedText = word.Text + next.word.Text;
                            var merged = word.Recut(combinedText, word.Reading + next.word.Reading, pos: PartOfSpeech.Adverb,
                                end: next.word.EndOffset);

                            result ??= CopySentencePrefix(words, i);
                            result.Add((merged, words[i].position, words[i].length + next.length));
                            i++;
                            continue;
                        }
                    }

                    result?.Add(words[i]);
                }

                if (result != null)
                    sentence.Words = result;
            }
        }

        // 雪の下: the botanical ユキノシタ must not swallow prose 雪+の+下 "under the snow".
        private static readonly HashSet<string> NounCompoundExclusions = ["おつもり", "ものたち", "雪の下", "さんち", "ネズミさん", "ねずみさん"];

        /// <summary>A predicate before わけ/せい/もん that only sounds like 言い訳, 内省 or 北門 (しなくてもいいわけだ).</summary>
        private static bool IsHomophoneOfNoun(List<(WordInfo word, int position, int length)> words, int start)
        {
            var combined = words[start].word.Text + words[start + 1].word.Text;
            if (combined is "ないせい" or "きたもん")
                return true;
            if (combined is not ("いいわけ" or "いいワケ"))
                return false;

            var previous = start > 0 && words[start - 1].word.PartOfSpeech != PartOfSpeech.SupplementarySymbol
                ? words[start - 1].word
                : null;
            var next = start + 2 < words.Count ? words[start + 2].word.Text : "";

            if (MorphologicalAnalyser.FreeWakeFollowers.Any(f => next.StartsWith(f, StringComparison.Ordinal)))
                return true;
            if (previous == null || MorphologicalAnalyser.ExcuseFollowers.Any(f => next.StartsWith(f, StringComparison.Ordinal)))
                return false;

            return MorphologicalAnalyser.FreeWakeLeads.Any(l => previous.Text.EndsWith(l, StringComparison.Ordinal))
                   || (next.StartsWith("じゃ", StringComparison.Ordinal) && previous.PartOfSpeech != PartOfSpeech.Particle);
        }

        // Sudachi emits ・/＝ as symbols (サン＝テグジュペリ); enumerations (リンゴ・ミカン) have no entry and never merge.
        private static bool IsNameConnectorSymbol(WordInfo w) =>
            w.PartOfSpeech == PartOfSpeech.SupplementarySymbol && w.Text is "・" or "＝";

        private static bool EndsOnNameHonorific(List<(WordInfo word, int position, int length)> words, int last) =>
            last >= 1 && IsNameHonorificPair(words[last - 1].word, words[last].word);

        /// <summary>A name's honorific stays outside any compound (シュウ|さん is not シュウさん 蓚酸 or 集散).</summary>
        private static bool IsNameHonorificPair(WordInfo head, WordInfo honorific)
        {
            return honorific.PartOfSpeech is PartOfSpeech.Suffix or PartOfSpeech.NounSuffix
                   && honorific.Text is "さん" or "くん" or "ちゃん" or "氏"
                   && (head.PartOfSpeech == PartOfSpeech.Name
                       || PosMapper.IsNameLikeSudachiNoun(head.PartOfSpeech, head.PartOfSpeechSection1,
                           head.PartOfSpeechSection2, head.PartOfSpeechSection3));
        }

        private static void CombineNounCompounds(List<SentenceInfo> sentences)
        {
            foreach (var sentence in sentences)
            {
                if (sentence.Words.Count < 2)
                    continue;

                var result = new List<(WordInfo word, int position, int length)>(sentence.Words.Count);
                int i = 0;

                while (i < sentence.Words.Count)
                {
                    var (word, position, length) = sentence.Words[i];

                    if (!PosMapper.IsNounForCompounding(word.PartOfSpeech))
                    {
                        // Sudachi splits でか|ぶつ, 飛び|道具, 一向|一揆 and mis-tagged kanji leads (偶|然); lookups gate the merge.
                        // Hiragana adverbs are excluded: そう+なん would hit 遭難 through its reading key.
                        bool misparsedKanjiLead = word.Text.Length == 1 && JapaneseTextHelper.IsKanji(word.Text[0]);
                        bool kanjiAdverbLead = word.PartOfSpeech == PartOfSpeech.Adverb &&
                                               word.Text.Any(c => JapaneseTextHelper.IsKanji(c) || JapaneseTextHelper.IsKatakana(c));
                        if ((word.PartOfSpeech is PartOfSpeech.IAdjective or PartOfSpeech.Verb || kanjiAdverbLead || misparsedKanjiLead) &&
                            i + 1 < sentence.Words.Count &&
                            PosMapper.IsNounForCompounding(sentence.Words[i + 1].word.PartOfSpeech) &&
                            !word.HardPinned && !sentence.Words[i + 1].word.HardPinned &&
                            !IsHomophoneOfNoun(sentence.Words, i) &&
                            !(sentence.Words[i + 1].word.Text == "よう" && word.Text == word.DictionaryForm
                              && word.Text.All(JapaneseTextHelper.IsKana)))
                        {
                            var combinedText = word.Text + sentence.Words[i + 1].word.Text;
                            // uk compounds key on hiragana (出べそ, not 出ベソ); DictionaryForm keeps the surface for form scoring.
                            if (TryLookupUsableCompound(combinedText, out var matchedKey))
                            {
                                var combinedReading = word.Reading + sentence.Words[i + 1].word.Reading;
                                int combinedLength = length + sentence.Words[i + 1].length;
                                var combinedWord = word.Recut(combinedText,
                                    KanaConverter.ToHiragana(combinedReading, convertLongVowelMark: false),
                                    pos: PartOfSpeech.Noun, normalized: matchedKey).PinTo(null);
                                result.Add((combinedWord, position, combinedLength));
                                i += 2;
                                continue;
                            }
                        }

                        result.Add(sentence.Words[i]);
                        i++;
                        continue;
                    }

                    // A prefix mustn't eat the head below it (お|母上, not お母|上), unless the whole span is a word (お手紙).
                    if (word.PartOfSpeech == PartOfSpeech.Prefix && i + 2 < sentence.Words.Count
                        && PrefixBreaksFollowingCompound(word, sentence.Words[i + 1].word, sentence.Words[i + 2].word))
                    {
                        result.Add(sentence.Words[i]);
                        i++;
                        continue;
                    }

                    int bestMatch = 1;
                    string? matchedNounText = null;
                    for (int windowSize = Math.Min(8, sentence.Words.Count - i); windowSize >= 2; windowSize--)
                    {
                        bool allValid = true;
                        bool hasNameLikeToken = false;
                        for (int j = 0; j < windowSize; j++)
                        {
                            var w = sentence.Words[i + j].word;
                            // Counters only continue a compound, prefixes only start one (さん+なん must not become 三男).
                            bool isNoun = (PosMapper.IsNounForCompounding(w.PartOfSpeech)
                                           && (j == 0 || w.PartOfSpeech != PartOfSpeech.Prefix)) ||
                                          (j > 0 && w.PartOfSpeech == PartOfSpeech.Counter);
                            bool isInnerConnector = j > 0 && j < windowSize - 1 &&
                                                    (w is { PartOfSpeech: PartOfSpeech.Particle, Text: "の" } ||
                                                     IsNameConnectorSymbol(w));
                            if (!isNoun && !isInnerConnector)
                            {
                                allValid = false;
                                break;
                            }

                            // Hard pins (三つ目's ordinal 目) are never re-absorbed; soft pins are.
                            if (w is { HardPinned: true, PreMatchedWordId: not null })
                            {
                                allValid = false;
                                break;
                            }

                            if (isNoun && PosMapper.IsNameLikeSudachiNoun(w.PartOfSpeech, w.PartOfSpeechSection1,
                                                                          w.PartOfSpeechSection2, w.PartOfSpeechSection3))
                                hasNameLikeToken = true;
                        }

                        if (!allValid)
                            continue;

                        if (EndsOnNameHonorific(sentence.Words, i + windowSize - 1))
                            continue;

                        var combinedText = ConcatTokenTexts(sentence.Words, i, windowSize);

                        if (NounCompoundExclusions.Contains(combinedText))
                            continue;

                        // Name-only matches need a name-like constituent; a fully-archaic entry can't absorb the span.
                        if (_lookups.TryGetValue(combinedText, out var wordIds) && wordIds.Count > 0 &&
                            (hasNameLikeToken || HasUsableCompoundEntry(wordIds)))
                        {
                            bestMatch = windowSize;
                            matchedNounText = combinedText;
                            break;
                        }

                        var hiraganaText = KanaConverter.ToHiragana(combinedText,
                                                                    convertLongVowelMark: false);
                        if (hiraganaText != combinedText &&
                            _lookups.TryGetValue(hiraganaText, out wordIds) && wordIds.Count > 0 &&
                            (hasNameLikeToken || HasUsableCompoundEntry(wordIds)))
                        {
                            bestMatch = windowSize;
                            matchedNounText = combinedText;
                            break;
                        }
                    }

                    if (bestMatch > 1)
                    {
                        int matchPriority = GetBestLookupPriority(matchedNounText!);
                        int afterMatchStart = i + bestMatch;
                        bool shouldSkip = false;

                        for (int overlap = 1; overlap < bestMatch && afterMatchStart - overlap >= i + 1; overlap++)
                        {
                            int altStart = afterMatchStart - overlap;
                            int remaining = sentence.Words.Count - altStart;
                            for (int altSize = Math.Min(8, remaining); altSize >= overlap + 1; altSize--)
                            {
                                if (altStart + altSize <= afterMatchStart)
                                    continue;

                                bool altAllValid = true;
                                for (int aj = 0; aj < altSize; aj++)
                                {
                                    var aw = sentence.Words[altStart + aj].word;
                                    bool altInnerConnector = aj > 0 && aj < altSize - 1 &&
                                                             (aw is { PartOfSpeech: PartOfSpeech.Particle, Text: "の" } ||
                                                              IsNameConnectorSymbol(aw));
                                    if (!PosMapper.IsNounForCompounding(aw.PartOfSpeech) &&
                                        !(aj > 0 && aw.PartOfSpeech == PartOfSpeech.Counter) && !altInnerConnector)
                                    {
                                        altAllValid = false;
                                        break;
                                    }
                                }
                                if (!altAllValid) continue;

                                var altText = ConcatTokenTexts(sentence.Words, altStart, altSize);
                                int altPriority = GetBestLookupPriority(altText);
                                if (altPriority <= 0)
                                {
                                    var altHiragana = KanaConverter.ToHiragana(altText, convertLongVowelMark: false);
                                    if (altHiragana != altText)
                                        altPriority = GetBestLookupPriority(altHiragana);
                                }

                                if (altPriority > matchPriority)
                                {
                                    bool orphanViable = true;
                                    for (int oi = i; oi < altStart; oi++)
                                    {
                                        if (GetBestLookupPriority(sentence.Words[oi].word.Text) <= 0)
                                        {
                                            orphanViable = false;
                                            break;
                                        }
                                    }
                                    if (orphanViable)
                                    {
                                        shouldSkip = true;
                                        break;
                                    }
                                }
                            }
                            if (shouldSkip) break;
                        }

                        if (shouldSkip)
                        {
                            result.Add(sentence.Words[i]);
                            i++;
                            continue;
                        }

                        var combinedText = matchedNounText!;
                        var combinedReading = ConcatTokenReadings(sentence.Words, i, bestMatch);
                        int combinedLength = 0;
                        for (int j = 0; j < bestMatch; j++)
                        {
                            combinedLength += sentence.Words[i + j].length;
                        }

                        // Sudachi splits proper names into parts; the merged token must stay name-like.
                        var sectionCarrier = sentence.Words[i].word;
                        for (int j = 0; j < bestMatch; j++)
                        {
                            var candidate = sentence.Words[i + j].word;
                            if (PosMapper.IsNameLikeSudachiNoun(candidate.PartOfSpeech, candidate.PartOfSpeechSection1,
                                                                candidate.PartOfSpeechSection2, candidate.PartOfSpeechSection3))
                            {
                                sectionCarrier = candidate;
                                break;
                            }

                            if (candidate.PartOfSpeechSection1 != PartOfSpeechSection.None ||
                                candidate.PartOfSpeechSection2 != PartOfSpeechSection.None ||
                                candidate.PartOfSpeechSection3 != PartOfSpeechSection.None)
                            {
                                sectionCarrier = candidate;
                                break;
                            }
                        }

                        var combinedWord = sectionCarrier.Recut(combinedText,
                            KanaConverter.ToHiragana(combinedReading, convertLongVowelMark: false),
                            pos: sentence.Words[i].word.PartOfSpeech).PinTo(null);

                        result.Add((combinedWord, position, combinedLength));
                        i += bestMatch;
                    }
                    else if (TryCombineNounVerbStemCompound(sentence.Words, i, word, length, out var nounVerbWord,
                                                            out var nounVerbLength))
                    {
                        result.Add((nounVerbWord, position, nounVerbLength));
                        i += 2;
                    }
                    else
                    {
                        result.Add(sentence.Words[i]);
                        i++;
                    }
                }

                sentence.Words = result;
            }
        }

        /// <summary>Rejoins noun + terminal 連用形 nominalizations Sudachi splits (目|眩まし, 気|晴らし) into a JMDict noun.</summary>
        private static bool TryCombineNounVerbStemCompound(List<(WordInfo word, int position, int length)> words, int i,
                                                           WordInfo word, int length,
                                                           out WordInfo combinedWord, out int combinedLength)
        {
            combinedWord = null!;
            combinedLength = 0;

            if (i + 1 >= words.Count || words[i + 1].word.PartOfSpeech != PartOfSpeech.Verb)
                return false;

            // A following auxiliary or verb means the stem is a real predicate (朝起き|た).
            if (i + 2 < words.Count &&
                words[i + 2].word.PartOfSpeech is PartOfSpeech.Auxiliary or PartOfSpeech.Verb)
                return false;

            var nextWord = words[i + 1].word;
            var combinedText = word.Text + nextWord.Text;
            if (!_lookups.TryGetValue(combinedText, out var ids) || ids.Count == 0 ||
                ids.All(id => _nameOnlyWordIds.Contains(id)) ||
                !ids.Any(id => WordMeta.TryGetValue(id, out var meta) && meta.Pos.Any(PosMapper.IsNounForCompounding)))
                return false;

            combinedLength = length + words[i + 1].length;
            combinedWord = word.Recut(combinedText,
                KanaConverter.ToHiragana(word.Reading + nextWord.Reading, convertLongVowelMark: false), pos: PartOfSpeech.Noun)
                .PinTo(null);
            return true;
        }

        private static string ConcatSlice<T>(List<T> list, int start, int count, Func<T, string> selector)
        {
            if (count == 1) return selector(list[start]);
            if (count == 2) return string.Concat(selector(list[start]), selector(list[start + 1]));
            if (count == 3) return string.Concat(selector(list[start]), selector(list[start + 1]), selector(list[start + 2]));
            if (count == 4) return string.Concat(selector(list[start]), selector(list[start + 1]), selector(list[start + 2]), selector(list[start + 3]));
            var parts = new string[count];
            for (int idx = 0; idx < count; idx++)
                parts[idx] = selector(list[start + idx]);
            return string.Concat(parts);
        }

        private static string ConcatTokenTexts(List<(WordInfo word, int position, int length)> tokens, int start, int count) =>
            ConcatSlice(tokens, start, count, static t => t.word.Text);

        private static string ConcatTokenReadings(List<(WordInfo word, int position, int length)> tokens, int start, int count) =>
            ConcatSlice(tokens, start, count, static t => t.word.Reading);

        private static string ConcatWordInfoTexts(List<WordInfo> wordInfos, int start, int count) =>
            ConcatSlice(wordInfos, start, count, static w => w.Text);

        private static string ConcatWordInfoReadings(List<WordInfo> wordInfos, int start, int count) =>
            ConcatSlice(wordInfos, start, count, static w => w.Reading);

        private static (int startIndex, string dictionaryForm, int wordId)? TryMatchCompounds(
            List<WordInfo> wordInfos,
            int wordIndex,
            long[] tokenHashes,
            int lastConsumedIndex = -1,
            bool forceExpressionOnly = false)
        {
            var verb = wordInfos[wordIndex];
            var dictForm = verb.DictionaryForm;

            int maxPrefixTokens = Math.Min(4, wordIndex);
            Span<long> prefCumHash = stackalloc long[maxPrefixTokens + 1];
            Span<int> prefCumLen = stackalloc int[maxPrefixTokens + 1];
            prefCumHash[0] = 0;
            prefCumLen[0] = 0;
            for (int k = 1; k <= maxPrefixTokens; k++)
            {
                int tokenIdx = wordIndex - k;
                int prevLen = prefCumLen[k - 1];
                if (prevLen >= _hashBasePowers!.Length)
                {
                    maxPrefixTokens = k - 1;
                    break;
                }
                unchecked
                {
                    prefCumHash[k] = tokenHashes[tokenIdx] * _hashBasePowers[prevLen] + prefCumHash[k - 1];
                }
                prefCumLen[k] = wordInfos[tokenIdx].Text.Length + prevLen;
            }
            prefCumHash = prefCumHash[..(maxPrefixTokens + 1)];
            prefCumLen = prefCumLen[..(maxPrefixTokens + 1)];

            if (string.IsNullOrEmpty(dictForm))
            {
                var deconjugated = Deconjugator.Instance.Deconjugate(KanaConverter.ToHiragana(verb.Text));
                if (deconjugated.Count == 0) return null;
                var selectedForm = deconjugated[0];
                for (int d = 1; d < deconjugated.Count; d++)
                {
                    var f = deconjugated[d];
                    if (f.Text.Length < selectedForm.Text.Length ||
                        (f.Text.Length == selectedForm.Text.Length && string.Compare(f.Text, selectedForm.Text, StringComparison.Ordinal) < 0))
                        selectedForm = f;
                }
                dictForm = string.IsNullOrEmpty(selectedForm.Text) ? verb.Text : selectedForm.Text;
                return TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, dictForm, forceExpressionOnly,
                    HiraRollingHash(dictForm), prefCumHash, prefCumLen);
            }

            long dictFormHash = HiraRollingHash(dictForm);
            var result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, dictForm, forceExpressionOnly,
                dictFormHash, prefCumHash, prefCumLen);
            // DictionaryForm may be an unreachable homograph (立って df=立てる → 役に立てる); deconjugation below finds 役に立つ.
            if (result.HasValue && dictForm != verb.Text && !DeconjBasesAllow(verb.Text, dictForm))
                result = null;
            if (result.HasValue) return result;

            if (verb.Text != dictForm)
            {
                result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, verb.Text, forceExpressionOnly,
                    tokenHashes[wordIndex], prefCumHash, prefCumLen);
                if (result.HasValue) return result;
            }

            // Classical 高き (df=高し) has the modern lemma only in NormalizedForm, which compounds use (気高い).
            if (verb.PartOfSpeech == PartOfSpeech.IAdjective
                && dictForm.EndsWith('し')
                && !string.IsNullOrEmpty(verb.NormalizedForm)
                && verb.NormalizedForm.EndsWith('い')
                && verb.NormalizedForm != dictForm)
            {
                result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, verb.NormalizedForm, forceExpressionOnly,
                    HiraRollingHash(verb.NormalizedForm), prefCumHash, prefCumLen);
                if (result.HasValue) return result;
            }

            if (dictForm is "する" or "ある" or "いく" or "行く" or "なる" or "くる" or "来る"
                && (verb.Text.Contains("ない") || verb.Text.Contains("なかっ") || verb.Text.Contains("なく")
                    || verb.Text.Contains("ねえ") || verb.Text.Contains("ねー") || verb.Text.Contains("ねぇ")
                    || verb.Text.Contains("ませ") || verb.Text.EndsWith('ん') || verb.Text.EndsWith('ず')))
            {
                // Idioms are keyed under ない, so 一筋縄では+いかん must be retried as いかない.
                var negForm = dictForm switch
                {
                    "する" => "しない",
                    "いく" => "いかない",
                    "行く" => "いかない",
                    "なる" => "ならない",
                    "くる" => "こない",
                    "来る" => "こない",
                    _ => "ない",
                };
                result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, negForm, forceExpressionOnly,
                    HiraRollingHash(negForm), prefCumHash, prefCumLen);
                if (result.HasValue) return result;
            }

            // ねぇ/ねー is never a key (ろくでも+ねぇ), so retry with ない; Sudachi normalizes these to 無い.
            if ((verb.PartOfSpeech == PartOfSpeech.IAdjective || verb.NormalizedForm is "無い" or "ない")
                && dictForm.Length >= 2
                && (dictForm.EndsWith("ねぇ", StringComparison.Ordinal)
                    || dictForm.EndsWith("ねえ", StringComparison.Ordinal)
                    || dictForm.EndsWith("ねー", StringComparison.Ordinal)))
            {
                var naiForm = dictForm[..^2] + "ない";
                result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, naiForm, forceExpressionOnly,
                    HiraRollingHash(naiForm), prefCumHash, prefCumLen);
                if (result.HasValue) return result;
            }

            if (dictForm != verb.Text && verb.Text.Length > dictForm.Length)
            {
                var deconj = Deconjugator.Instance.Deconjugate(verb.Text);
                var intermediates = _compoundScratchSet ??= new HashSet<string>(StringComparer.Ordinal);
                intermediates.Clear();
                foreach (var form in deconj)
                {
                    foreach (var seen in form.SeenText)
                    {
                        if (seen.Length > dictForm.Length && seen.Length < verb.Text.Length)
                            intermediates.Add(seen);
                    }
                }

                var sortedIntermediates = SortByLengthDescending(intermediates);
                foreach (var intermediate in sortedIntermediates)
                {
                    result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, intermediate, forceExpressionOnly,
                        HiraRollingHash(intermediate), prefCumHash, prefCumLen);
                    if (result.HasValue) return result;
                }

                var shortBaseForms = intermediates;
                shortBaseForms.Clear();
                foreach (var form in deconj)
                {
                    if (form.Text.Length >= 3 && form.Text.Length < dictForm.Length
                                              && MorphologicalAnalyser.DictionaryVerbEndings.Contains(form.Text[^1]))
                        shortBaseForms.Add(form.Text);
                }

                var sortedShort = SortByLengthDescending(shortBaseForms);
                foreach (var shortForm in sortedShort)
                {
                    result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, shortForm, forceExpressionOnly,
                        HiraRollingHash(shortForm), prefCumHash, prefCumLen);
                    if (result.HasValue) return result;
                }

                var altBaseForms = intermediates;
                altBaseForms.Clear();
                foreach (var form in deconj)
                {
                    if (!string.IsNullOrEmpty(form.Text) && form.Text != dictForm
                        && form.Text.Length <= dictForm.Length
                        && form.Text.Length >= 2
                        && MorphologicalAnalyser.DictionaryVerbEndings.Contains(form.Text[^1]))
                        altBaseForms.Add(form.Text);
                }

                var sortedAlt = SortByLengthDescending(altBaseForms);
                foreach (var altForm in sortedAlt)
                {
                    result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, altForm, forceExpressionOnly,
                        HiraRollingHash(altForm), prefCumHash, prefCumLen);
                    if (result.HasValue) return result;
                }
            }

            if (dictForm == verb.Text)
            {
                if (verb.PartOfSpeech == PartOfSpeech.Verb
                    && !string.IsNullOrEmpty(verb.NormalizedForm) && verb.NormalizedForm != dictForm)
                {
                    result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, verb.NormalizedForm, forceExpressionOnly,
                        HiraRollingHash(verb.NormalizedForm), prefCumHash, prefCumLen);
                    if (result.HasValue) return result;

                    var hiraganaNorm = KanaConverter.ToHiragana(verb.NormalizedForm, convertLongVowelMark: false);
                    if (hiraganaNorm != verb.NormalizedForm)
                    {
                        result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, hiraganaNorm, forceExpressionOnly,
                            HiraRollingHash(hiraganaNorm), prefCumHash, prefCumLen);
                        if (result.HasValue) return result;
                    }
                }

                if (verb.PartOfSpeech is not (PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Name))
                {
                    var verbKana = KanaConverter.ToHiragana(verb.Text, convertLongVowelMark: false);
                    bool hasKanji = false;
                    foreach (var c in verb.Text)
                        if (JapaneseTextHelper.IsKanji(c)) { hasKanji = true; break; }

                    if (hasKanji && !MorphologicalAnalyser.DictionaryVerbEndings.Contains(verbKana[^1]))
                    {
                        var deconj = Deconjugator.Instance.Deconjugate(KanaConverter.ToHiragana(verb.Text));
                        var uniqueTexts = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var d in deconj)
                        {
                            if (!string.IsNullOrEmpty(d.Text) && d.Text != dictForm)
                                uniqueTexts.Add(d.Text);
                        }

                        var sorted = SortByLengthAscending(uniqueTexts);
                        foreach (var form in sorted)
                        {
                            result = TryMatchCompoundWindow(wordInfos, wordIndex, lastConsumedIndex, form, forceExpressionOnly,
                                HiraRollingHash(form), prefCumHash, prefCumLen);
                            if (result.HasValue) return result;
                        }
                    }
                }
            }

            return null;
        }

        private static List<string> SortByLengthDescending(HashSet<string> set)
        {
            var list = new List<string>(set);
            list.Sort((a, b) => b.Length.CompareTo(a.Length));
            return list;
        }

        private static List<string> SortByLengthAscending(HashSet<string> set)
        {
            var list = new List<string>(set);
            list.Sort((a, b) =>
            {
                int cmp = a.Length.CompareTo(b.Length);
                return cmp != 0 ? cmp : string.Compare(a, b, StringComparison.Ordinal);
            });
            return list;
        }

        private static (int startIndex, string dictionaryForm, int wordId)? TryMatchCompoundWindow(
            List<WordInfo> wordInfos,
            int wordIndex,
            int lastConsumedIndex,
            string dictForm,
            bool forceExpressionOnly,
            long dictFormHash,
            Span<long> prefCumHash,
            Span<int> prefCumLen)
        {
            if (wordIndex > 0 && IsNameHonorificPair(wordInfos[wordIndex - 1], wordInfos[wordIndex]))
                return null;

            int dictFormLen = dictForm.Length;
            int maxKeyLen = _maxLookupKeyLength;
            Span<char> candidateBuf = maxKeyLen <= 256 ? stackalloc char[maxKeyLen] : new char[maxKeyLen];
            Span<char> hiraganaBuf = maxKeyLen <= 256 ? stackalloc char[maxKeyLen] : new char[maxKeyLen];

            for (int windowSize = Math.Min(5, wordIndex + 1); windowSize >= 2; windowSize--)
            {
                int startIndex = wordIndex - windowSize + 1;

                if (startIndex <= lastConsumedIndex)
                    continue;

                var firstWord = wordInfos[startIndex];
                // Particles over-merge as openers (とは); curated heads like しか (Vしか+ない) are expression-only.
                bool curatedParticleOpener = firstWord.PartOfSpeech == PartOfSpeech.Particle
                                             && ParticleExpressionOpeners.Contains(firstWord.Text);
                if (firstWord.PartOfSpeech is PartOfSpeech.Particle or PartOfSpeech.Interjection
                    && !curatedParticleOpener)
                    continue;
                if (firstWord is { PartOfSpeech: PartOfSpeech.Conjunction, Text.Length: 1 })
                    continue;
                if (firstWord.WasReclassifiedFromSuffix)
                    continue;
                // A name's honorific can't open a window (ヴァレリア様|に言わせれば ≠ ように言う).
                if (startIndex > 0 && TransitionRuleSets.HonorificSuffixes.Contains(firstWord.Text)
                    && wordInfos[startIndex - 1].PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                        or PartOfSpeech.Pronoun or PartOfSpeech.Name)
                    continue;

                bool hasPunctuation = false;
                for (int j = startIndex; j < wordIndex; j++)
                {
                    if (wordInfos[j].PartOfSpeech == PartOfSpeech.SupplementarySymbol)
                    {
                        hasPunctuation = true;
                        break;
                    }
                }

                if (hasPunctuation)
                    continue;

                int k = windowSize - 1;
                if (k >= prefCumLen.Length)
                    continue;
                int prefixLen = prefCumLen[k];
                int totalLen = prefixLen + dictFormLen;
                if (totalLen > maxKeyLen)
                    continue;

                long candidateHash = unchecked(prefCumHash[k] * _hashBasePowers![dictFormLen] + dictFormHash);
                if (!_compoundHashSet!.Contains(candidateHash))
                    continue;

                bool expressionOnly = forceExpressionOnly || curatedParticleOpener
                    || firstWord.PartOfSpeech is PartOfSpeech.Suffix or PartOfSpeech.Auxiliary or PartOfSpeech.Adverb;

                var candidateSpan = candidateBuf[..totalLen];
                int pos = 0;
                for (int j = startIndex; j < startIndex + windowSize - 1; j++)
                {
                    var text = wordInfos[j].Text;
                    text.AsSpan().CopyTo(candidateSpan[pos..]);
                    pos += text.Length;
                }
                dictForm.AsSpan().CopyTo(candidateSpan[pos..]);

                if (windowSize == 2 && wordInfos[startIndex].Text == dictForm && wordInfos[wordIndex].Text != dictForm)
                    continue;

                int? exprWordId = null, compWordId = null;

                if (_lookupsAlt.TryGetValue(candidateSpan, out var wordIds) && wordIds.Count > 0)
                {
                    // A kanji-numeral span is a number, never a JMnedict name (四万, 二十三).
                    bool numeralSpan = true;
                    foreach (var c in candidateSpan)
                        if (!NumeralKanji.Contains(c) && c is not ('万' or '億' or '兆')) { numeralSpan = false; break; }
                    if (numeralSpan)
                        wordIds = wordIds.Where(id => !(WordMeta.TryGetValue(id, out var m)
                                                        && m.Pos.Length > 0
                                                        && m.Pos.All(p => p is PartOfSpeech.Name or PartOfSpeech.Unknown)))
                                         .ToList();
                    if (wordIds.Count > 0)
                    {
                        bool isKana = true;
                        foreach (var c in candidateSpan)
                            if (c is not ((>= 'ぁ' and <= 'ゟ') or (>= '゠' and <= 'ヿ'))) { isKana = false; break; }
                        (exprWordId, compWordId) = CompoundWordSelector.FindCompoundWordIds(wordIds, WordMeta, isKana);
                    }
                }

                if (exprWordId == null && compWordId == null)
                {
                    bool hasKatakana = false;
                    for (int c = 0; c < totalLen; c++)
                        if (candidateSpan[c] is >= '゠' and <= 'ヿ') { hasKatakana = true; break; }

                    if (hasKatakana)
                    {
                        var hiraganaSpan = hiraganaBuf[..totalLen];
                        candidateSpan.CopyTo(hiraganaSpan);
                        for (int c = 0; c < totalLen; c++)
                        {
                            char ch = hiraganaSpan[c];
                            if (ch >= 'ァ' && ch <= 'ヶ') hiraganaSpan[c] = (char)(ch - 0x60);
                        }
                        if (_lookupsAlt.TryGetValue(hiraganaSpan, out var hiraWordIds) && hiraWordIds.Count > 0)
                        {
                            (exprWordId, compWordId) = CompoundWordSelector.FindCompoundWordIds(hiraWordIds, WordMeta, isKana: true);
                        }
                    }
                }

                var matchId = expressionOnly ? exprWordId : (exprWordId ?? compWordId);

                if (matchId.HasValue && ExpressionExclusionHashes.Contains(candidateHash))
                    continue;

                // A pronoun is never a suru-noun stem: 私+してない is not 私する "use for personal gain".
                if (matchId.HasValue && firstWord.PartOfSpeech == PartOfSpeech.Pronoun
                    && WordMeta.TryGetValue(matchId.Value, out var matchMeta)
                    && matchMeta.GetPrimaryPos() == PartOfSpeech.Verb)
                    continue;

                if (matchId.HasValue && startIndex > 0
                    && firstWord.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                    && MorphologicalAnalyser.IsPrenominalModifier(wordInfos[startIndex - 1])
                    && dictForm.EndsWith("する", StringComparison.Ordinal)
                    && WordMeta.TryGetValue(matchId.Value, out var nounVerbMeta)
                    && nounVerbMeta.GetPrimaryPos() == PartOfSpeech.Verb)
                    continue;

                if (matchId.HasValue)
                    return (startIndex, candidateSpan.ToString(), matchId.Value);
            }

            return null;
        }
    }
}

using System.Diagnostics;
using System.Text;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Diagnostics;
using Jiten.Parser.Grammar;
using Jiten.Parser.Resegmentation;
using Jiten.Parser.Resolution;
using Jiten.Parser.Scoring;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        private static (FormCandidate? best, int? margin) PickBestFormCandidate(
            List<FormCandidate> allCandidates,
            string surface,
            string? dictionaryForm,
            string? normalizedForm,
            bool isNameContext,
            ParserDiagnostics? diagnostics = null,
            string? sudachiReading = null,
            PartOfSpeech sudachiPOS = PartOfSpeech.Unknown,
            bool isSudachiPossibleDependant = false,
            bool isSudachiNameGuess = false)
        {
            var context = FormScoringContext.Create(
                                                    surface,
                                                    dictionaryForm,
                                                    normalizedForm,
                                                    isNameContext,
                                                    sudachiReading,
                                                    sudachiPOS: sudachiPOS,
                                                    isSudachiPossibleDependant: isSudachiPossibleDependant,
                                                    isSudachiNameGuess: isSudachiNameGuess);

            var result = FormCandidateSelector.PickTopCandidates(allCandidates, context, ArchaicPosTypes, diagnostics);
            return (result.Best, result.MarginToSecond);
        }

        // PreMatchedWordId and IsDiscoveredName are keyed: same-surface pins (帽子のツバ→鍔, ツバを飲む→唾) and a name beside its literal use (ミルク) must not share a resolution.
        private static WordDedupKey GetDedupKey(WordInfo wi) =>
            new(wi.Text, wi.PartOfSpeech, wi.DictionaryForm, wi.NormalizedForm, wi.Reading, wi.IsPersonNameContext,
                PosMapper.IsNameLikeSudachiNoun(wi.PartOfSpeech, wi.PartOfSpeechSection1,
                                                wi.PartOfSpeechSection2, wi.PartOfSpeechSection3),
                wi.IsImperative, wi.PreMatchedWordId, wi.IsDiscoveredName);

        /// <summary>Every token field first-pass resolution reads; tokens with equal keys share one resolution (もと as 下 and as 元 must not).</summary>
        private readonly record struct WordDedupKey(string Text, PartOfSpeech Pos, string DictionaryForm, string NormalizedForm,
                                                    string Reading, bool IsPersonNameContext, bool IsNameLike, bool IsImperative,
                                                    int? PreMatchedWordId, bool IsDiscoveredName);

        private static (DeckWord? word, int? margin) LookupResult(
            WordInfo wi,
            Dictionary<WordDedupKey, (DeckWord? word, int? margin)> resultLookup)
        {
            var key = GetDedupKey(wi);
            resultLookup.TryGetValue(key, out var result);
            return result;
        }

        /// <summary>Reading of the whole token from every hint inside it; unhinted characters keep their surface ({開'あ}く, {羚'かも}{羊'しか}). Hints must be sorted by offset.</summary>
        internal static FuriganaHint? FindMatchingHint(FuriganaHint[]? hints, WordInfo token)
        {
            if (hints == null || token.StartOffset < 0) return null;
            int tokenEnd = token.StartOffset + token.Text.Length;
            int cursor = token.StartOffset;
            StringBuilder? reading = null;

            int first = 0, afterLast = hints.Length;
            while (first < afterLast)
            {
                int mid = (first + afterLast) >>> 1;
                if (hints[mid].Offset < token.StartOffset) first = mid + 1;
                else afterLast = mid;
            }

            for (int hintIndex = first; hintIndex < hints.Length; hintIndex++)
            {
                var h = hints[hintIndex];
                if (h.Offset >= tokenEnd) break;
                if (h.Offset < cursor) continue;
                int hintEnd = h.Offset + h.Length;
                if (hintEnd > tokenEnd) continue;

                if (h.Length == token.Text.Length) return h;

                reading ??= new StringBuilder(token.Text.Length * 2);
                reading.Append(token.Text, cursor - token.StartOffset, h.Offset - cursor).Append(h.Reading);
                cursor = hintEnd;
            }

            if (reading == null) return null;

            reading.Append(token.Text, cursor - token.StartOffset, tokenEnd - cursor);
            return new FuriganaHint(token.StartOffset, token.Text.Length, reading.ToString());
        }

        private static async Task<List<DeckWord>> ApplyAdjacentScoring(
            List<SentenceInfo> sentences,
            List<(DeckWord? word, int? margin)> processedResults,
            ParserDiagnostics? diagnostics = null,
            FuriganaHint[]? relocatedHints = null)
        {
            int pos = 0;
            var sentencePairs = BuildSentencePairs(sentences, wi =>
            {
                if (pos >= processedResults.Count) return (null, null);
                var r = processedResults[pos++];
                return (r.word, r.margin);
            });
            return await ApplyAdjacentScoringCore(sentencePairs, diagnostics, relocatedHints);
        }

        private static async Task<List<DeckWord>> ApplyAdjacentScoring(
            List<SentenceInfo> sentences,
            Dictionary<WordDedupKey, (DeckWord? word, int? margin)> resultLookup,
            ParserDiagnostics? diagnostics = null,
            FuriganaHint[]? relocatedHints = null)
        {
            var sentencePairs = BuildSentencePairs(sentences, wi => LookupResult(wi, resultLookup));
            return await ApplyAdjacentScoringCore(sentencePairs, diagnostics, relocatedHints);
        }

        private readonly record struct RederivedToken(RederivationHelper.RederiveState? State, bool IsWsdTarget);

        // State stands in for the dedup key, normalised form included: pass 1 builds exactly one RederiveState per dedup key.
        private readonly record struct ScoredCandidatesKey(
            RederivationHelper.RederiveState State,
            bool IsPossibleDependant,
            bool IsArchaicSentence,
            bool IsSentenceInitial,
            bool IsSentenceFinal,
            bool NextIsCopula,
            bool AdmitCounters,
            bool FollowsClauseArgument);

        private sealed record ScoredCandidates(
            List<FormCandidate> Candidates,
            FormScoringContext Context,
            int ResultWordId,
            byte ResultReadingIndex,
            bool AllRefineToResult,
            bool InterjectionFlip)
        {
            /// <summary>True when no adjacent context can change the result: every candidate refines to it, or only the interjection override may apply and it does not fire.</summary>
            public bool IsStableFor(DeckWord current, bool onlyInterjectionAllowed) =>
                ResultWordId == current.WordId && ResultReadingIndex == current.ReadingIndex
                && (AllRefineToResult || (onlyInterjectionAllowed && !InterjectionFlip));
        }

        /// <summary>A case-marked phrase, te-form or adverb right before the last word of a sentence makes that word a predicate, not a bare exclamation.</summary>
        private static bool IsClauseArgument(WordInfo prev, DeckWord? prevResult, WordInfo current)
        {
            if (prev.EndOffset >= 0 && current.StartOffset >= 0 && prev.EndOffset != current.StartOffset)
                return false;

            if (ClauseArgumentParticles.Contains(prev.Text)
                || (prev.PartOfSpeech == PartOfSpeech.Particle
                    && (prev.HasPartOfSpeechSection(PartOfSpeechSection.CaseMarkingParticle)
                        || prev.HasPartOfSpeechSection(PartOfSpeechSection.BindingParticle)
                        || prev.HasPartOfSpeechSection(PartOfSpeechSection.AdverbialParticle))))
                return true;

            if (prev.PartOfSpeech == PartOfSpeech.Verb)
                return prev.Text.EndsWith('て') || prev.Text.EndsWith('で') || prev.Text.EndsWith("ずに");
            if (prev.PartOfSpeech == PartOfSpeech.IAdjective)
                return prev.Text.EndsWith('く');

            const uint adverbial = (1u << (int)PartOfSpeech.Adverb) | (1u << (int)PartOfSpeech.AdverbTo)
                                   | (1u << (int)PartOfSpeech.Pronoun) | (1u << (int)PartOfSpeech.Counter)
                                   | (1u << (int)PartOfSpeech.Numeral);
            return PosMask.Has(adverbial, PosMask.Bit(prev.PartOfSpeech))
                   || prev.HasPartOfSpeechSection(PartOfSpeechSection.PotentialAdverb)
                   || prev.HasPartOfSpeechSection(PartOfSpeechSection.Counter)
                   || (prevResult != null && PosMask.Has(adverbial, PosMask.FromList(prevResult.PartsOfSpeech)));
        }

        /// <summary>Matched by surface, not by tag: Sudachi tags the に of 完全に as an auxiliary.</summary>
        private static readonly HashSet<string> ClauseArgumentParticles =
            ["を", "に", "が", "は", "も", "で", "と", "へ", "から", "まで", "より", "だけ", "しか", "ばかり", "こそ", "さえ", "すら"];

        private static (int TargetWordId, int Bonus)? MinedCollocation(DeckWord? noun, WordInfo particle, int pickedVerbWordId) =>
            noun != null && TransitionRuleSets.CollocationParticle(particle.Text) is { } p
            && TransitionRuleSets.MinedNounVerbCollocations.TryGetValue((noun.WordId, p, pickedVerbWordId), out var row)
                ? row
                : null;

        private static bool AllCandidatesRefineTo(List<FormCandidate> candidates, FormScoringContext context, DeckWord current)
        {
            foreach (var c in candidates)
            {
                var refined = FormCandidateSelector.RefineBest(c, candidates, context);
                if (refined == null || refined.Word.WordId != current.WordId || refined.ReadingIndex != current.ReadingIndex)
                    return false;
            }
            return true;
        }

        private static Func<FormCandidate, int> BonusLookup(List<FormCandidate> candidates, int[] bonuses) =>
            c => IndexOfInstance(candidates, c) is var idx and >= 0 ? bonuses[idx] : 0;

        private static int IndexOfInstance(List<FormCandidate> candidates, FormCandidate candidate)
        {
            for (int k = 0; k < candidates.Count; k++)
                if (ReferenceEquals(candidates[k], candidate))
                    return k;
            return -1;
        }

        private static FormCandidate? FindCandidate(List<FormCandidate> candidates, int wordId, byte readingIndex)
        {
            foreach (var c in candidates)
                if (c.Word.WordId == wordId && c.ReadingIndex == readingIndex)
                    return c;
            return null;
        }

        private static bool IsInfinitiveResult(DeckWord? word) =>
            word?.LastConjugation is "(infinitive)" or "(unstressed infinitive)";

        private static List<List<(WordInfo word, DeckWord? result, int? margin)>> BuildSentencePairs(
            List<SentenceInfo> sentences,
            Func<WordInfo, (DeckWord? word, int? margin)> lookupResult)
        {
            var result = new List<List<(WordInfo, DeckWord?, int?)>>(sentences.Count);
            foreach (var sentence in sentences)
            {
                var pairs = new List<(WordInfo, DeckWord?, int?)>(sentence.Words.Count);
                var spans = new List<(int start, int end)>(sentence.Words.Count);
                foreach (var (wordInfo, position, length) in sentence.Words)
                {
                    if (wordInfo.PartOfSpeech == PartOfSpeech.SupplementarySymbol) continue;
                    var (word, margin) = lookupResult(wordInfo);
                    if (wordInfo.IsUnknownWordPiece)
                        (word, margin) = (null, null);
                    pairs.Add((wordInfo, word, margin));
                    spans.Add((position, position + length));
                }
                DropByProductsOfUnknownWords(pairs, spans);
                result.Add(pairs);
            }

            return result;
        }

        private enum RunScript { None, Kanji, Katakana }

        private static RunScript RunScriptOf(string text)
        {
            if (text.Length == 0) return RunScript.None;
            bool kanji = true, katakana = true;
            foreach (var c in text)
            {
                kanji &= JapaneseTextHelper.IsKanji(c) || c is '々' or 'ヶ' or '〆';
                katakana &= JapaneseTextHelper.IsKatakanaWordChar(c);
            }
            return kanji ? RunScript.Kanji : katakana ? RunScript.Katakana : RunScript.None;
        }

        /// <summary>Bare numerals never resolve by convention and sound marks are not words, so neither marks a run as unknown.</summary>
        private static bool IsExpectedUnresolved(string text)
        {
            bool numeral = true, soundMark = true;
            foreach (var c in text)
            {
                numeral &= NumeralKanji.Contains(c) || c is '万' or '億' or '兆';
                soundMark &= c is 'ー' or 'ッ' or 'ァ' or 'ィ' or 'ゥ' or 'ェ' or 'ォ' or 'ャ' or 'ュ' or 'ョ';
            }
            return numeral || soundMark;
        }

        /// <summary>Resolved pieces of an unknown word are by-products (シュバルト → バルト, 腐死 → 死), except a plausible loanword beside an unknown name (ガゾルニア|レベル).</summary>
        private static void DropByProductsOfUnknownWords(List<(WordInfo word, DeckWord? result, int? margin)> pairs,
                                                         List<(int start, int end)> spans)
        {
            bool IsResolved(int k) =>
                pairs[k].result is { } r && !ExcludedMisparses.Contains((r.WordId, r.ReadingIndex));

            int i = 0;
            while (i < pairs.Count)
            {
                var script = RunScriptOf(pairs[i].word.Text);
                int j = i + 1;
                if (script == RunScript.None)
                {
                    i = j;
                    continue;
                }

                while (j < pairs.Count && spans[j].start == spans[j - 1].end && RunScriptOf(pairs[j].word.Text) == script)
                    j++;

                if (j - i < 2)
                {
                    i = j;
                    continue;
                }

                bool IsByProduct(int k)
                {
                    if (!IsResolved(k))
                        return false;

                    var text = pairs[k].word.Text;
                    if (script == RunScript.Kanji)
                        return text.Length == 1 && !KanjiNameSuffixes.Contains(text[0]);

                    return !ResegmentationEngine.IsPlausibleKatakanaPiece(text, _lookups, WordMeta);
                }

                var unknown = new List<int>();
                for (int k = i; k < j; k++)
                    if (!IsResolved(k) && !IsExpectedUnresolved(pairs[k].word.Text))
                        unknown.Add(k);

                void Drop(int k)
                {
                    pairs[k].word.IsUnknownWordPiece = true;
                    pairs[k] = (pairs[k].word, null, null);
                }

                foreach (int k in unknown)
                {
                    int dropped = 0;
                    for (int left = k - 1; left >= i && IsByProduct(left); left--, dropped++)
                        Drop(left);
                    for (int right = k + 1; right < j && IsByProduct(right); right++, dropped++)
                        Drop(right);
                    if (dropped > 0)
                        pairs[k].word.IsUnknownWordPiece = true;
                }

                i = j;
            }
        }

        /// <summary>Kana なくなる is never 亡くなる "to die" (written in kanji); compounds like 耐え切れなくなった are untouched.</summary>
        private static List<FormCandidate>? DropImpossibleKanaReadingCandidates(List<FormCandidate>? candidates, WordInfo word)
        {
            if (candidates is not { Count: > 0 })
                return candidates;

            if (word.Text.StartsWith("なくな", StringComparison.Ordinal) && JapaneseTextHelper.IsAllHiragana(word.Text))
                return candidates.Where(c => c.Word.WordId != 1518540).ToList();

            return candidates;
        }

        private static DeckWord Choose(WordInfo token, DeckWord word, WordChoice choice)
        {
            token.ResolvedWordId = word.WordId;
            token.Choice = choice;
            return word;
        }

        private static WordChoice FirstPassChoice(WordInfo token, DeckWord word, int? margin)
        {
            if (token.IsDiscoveredName)
                return new WordChoice(WordChoiceKind.DiscoveredName);
            if (margin == int.MaxValue)
                return new WordChoice(WordChoiceKind.DeckName);
            if (token.Pin is not { } pin)
                return new WordChoice(WordChoiceKind.Scored);
            if (pin.CandidateWordIds != null)
                return new WordChoice(WordChoiceKind.Constrained, pin.Source);
            return pin.WordId == word.WordId
                ? new WordChoice(WordChoiceKind.Pinned, pin.Source)
                : new WordChoice(WordChoiceKind.Scored);
        }

        /// <summary>The bonus inputs that <see cref="AdjacentWordScorer"/> does not know about.</summary>
        private readonly record struct ContextBonusSources(
            List<FormCandidate> Candidates,
            FormScoringContext ScoringContext,
            Dictionary<int, int>? Collocations,
            Dictionary<int, int>? PrevNominals,
            WsdPrediction? Wsd,
            string? HintHiragana,
            string Surface,
            string? NextSurface);

        private static List<string> ListContextRules(FormCandidate candidate, in AdjacentWordScorer.AdjacentContext context,
                                                     in ContextBonusSources sources)
        {
            var rules = new List<string>();
            AdjacentWordScorer.CalculateContextBonus(candidate, context, rules);

            int wordId = candidate.Word.WordId;
            if (sources.Collocations != null && sources.Collocations.GetValueOrDefault(wordId) != 0)
                rules.Add(sources.PrevNominals != null && sources.PrevNominals.ContainsKey(wordId) ? "prev-nominal-boost"
                          : sources.NextSurface != null && TransitionRuleSets.ForwardAnchorBoosts.TryGetValue(wordId, out var anchor)
                                                        && Array.IndexOf(anchor.NextAnchors, sources.NextSurface) >= 0 ? "forward-anchor-boost"
                          : "noun-verb-collocation");
            if (sources.Wsd is { } wsd && WsdScorer.ComputePass2Bonus(wsd, candidate, sources.Candidates, sources.ScoringContext) > 0)
                rules.Add($"wsd-{(wsd.IsKanaHomophone ? "kana" : "kanji")}:{wsd.BestClass}@{wsd.BestProb:F2}");
            if (Scoring.FuriganaHintScorer.Score(candidate, sources.HintHiragana, sources.Surface) != 0)
                rules.Add($"furigana-hint:{sources.HintHiragana}");
            return rules;
        }

        /// <summary>Bonuses only the winner got and penalties only the first pick got; details after a colon vary per token and are cut so labels group.</summary>
        private static string DescribeOverride(List<string> winnerRules, List<string> firstPickRules, bool interjectionFlip, bool isArchaicSentence)
        {
            var reasons = winnerRules.Except(firstPickRules).Where(r => !TransitionRuleEngine.IsPenalty(r))
                                     .Concat(firstPickRules.Except(winnerRules).Where(TransitionRuleEngine.IsPenalty))
                                     .Select(r => r.Split(':')[0])
                                     .ToList();
            if (reasons.Count > 0)
                return string.Join('+', reasons);
            return interjectionFlip ? "sentence-final-interjection"
                : isArchaicSentence ? "archaic-sentence"
                : "rescored";
        }

        private static async Task<List<DeckWord>> ApplyAdjacentScoringCore(
            List<List<(WordInfo word, DeckWord? result, int? margin)>> sentencePairs,
            ParserDiagnostics? diagnostics = null,
            FuriganaHint[]? relocatedHints = null)
        {
            bool timing = ParserCounters.SectionTiming;
            long mark = timing ? Stopwatch.GetTimestamp() : 0;

            var allWordIds = new HashSet<int>();
            var rederiveStates = new RederivedToken[sentencePairs.Count][];
            var rederiveCache = new Dictionary<WordDedupKey, RederivationHelper.RederiveState?>();

            // Surface text is immutable across both passes.
            var isClassicalBySentence = new bool[sentencePairs.Count];
            for (int si = 0; si < sentencePairs.Count; si++)
                isClassicalBySentence[si] = IsClassicalSentence(sentencePairs[si]);

            for (int si = 0; si < sentencePairs.Count; si++)
            {
                var sentenceWords = sentencePairs[si];
                bool isArchaicPass1 = isClassicalBySentence[si];
                for (int i = 0; i < sentenceWords.Count; i++)
                {
                    var (currentInfo, currentResult, currentMargin) = sentenceWords[i];
                    if (currentResult == null) continue;
                    Interlocked.Increment(ref ParserCounters.AdjTokens);

                    WordInfo? nextInfo = i < sentenceWords.Count - 1 ? sentenceWords[i + 1].word : null;
                    bool nextIsCopula = nextInfo != null && TransitionRuleSets.CopulaForms.Contains(nextInfo.Text);
                    bool nextIsForwardAnchor = nextInfo != null && TransitionRuleSets.ForwardAnchorSurfaces.Contains(nextInfo.Text);
                    bool prevNominalTarget = i > 0 && TransitionRuleSets.PrevNominalBoostSurfaces.Contains(currentInfo.Text);

                    // A collocating noun (手を|ふる) must reach the boost even when the first pass was confident (降る's jiten priority).
                    bool prevCollocationNoun = false;
                    if (currentResult.PartsOfSpeech.Contains(PartOfSpeech.Verb))
                    {
                        for (int k = Math.Max(0, i - 3); k < i && !prevCollocationNoun; k++)
                            prevCollocationNoun = sentenceWords[k].result is { } kr
                                                  && TransitionRuleSets.NounVerbCollocations.ContainsKey(kr.WordId);
                        prevCollocationNoun |= i >= 2 && MinedCollocation(sentenceWords[i - 2].result, sentenceWords[i - 1].word,
                                                                          currentResult.WordId) != null;
                    }

                    // A counter homograph after a numeral (第二|話) stays rescorable; only pass 2 sees the numeral.
                    // A pick that is itself a numeral (ガンつく1|ワン) is already cohesive and must not reshuffle.
                    bool prevNumericCounter = i > 0
                        && AdjacentWordScorer.IsNumericSurface(sentenceWords[i - 1].word.Text)
                        && HasCounterLookup(currentInfo.Text)
                        && !currentResult.PartsOfSpeech.Contains(PartOfSpeech.Numeral);

                    var cachedHint = FindMatchingHint(relocatedHints, currentInfo);
                    bool hasHint = cachedHint != null;
                    bool isPreMatched = currentInfo.PreMatchedWordId.HasValue && currentInfo.PreMatchedCandidateWordIds == null;
                    if ((isPreMatched || currentInfo.IsDiscoveredName) && !hasHint) continue;

                    WordInfo? prevInfo = i > 0 ? sentenceWords[i - 1].word : null;
                    var prevResult = i > 0 ? sentenceWords[i - 1].result : null;
                    var nextResult = i < sentenceWords.Count - 1 ? sentenceWords[i + 1].result : null;

                    // An infinitive after の, a noun or another infinitive is suspect (群れ、群れ); chains cascade left to right.
                    bool infinitiveAfterNominal = IsInfinitiveResult(currentResult) && i > 0 &&
                        (prevInfo!.Text == "の"
                         || IsInfinitiveResult(prevResult)
                         || (prevResult != null && PosMask.Has(PosMask.NounLike, PosMask.FromList(prevResult.PartsOfSpeech))));

                    // A sentence-final verb may be an interjection homograph (来い "come!") the first pass can't see.
                    bool sentenceFinalVerb = i == sentenceWords.Count - 1
                        && currentResult.PartsOfSpeech.Contains(PartOfSpeech.Verb);

                    // A bound suffix with no noun before it (用事なら|探し) wins pass 1 unopposed; only pass 2 sees the missing host.
                    bool orphanDeverbalSuffix = TransitionRuleEngine.IsOrphanDeverbalSuffix(
                        currentResult.PartsOfSpeech, currentInfo.Text, prevResult?.PartsOfSpeech, prevInfo?.Text);

                    bool isWsdTarget = !isPreMatched && WsdScorer.HasContextualModel(currentInfo);

                    if (!isArchaicPass1 && !nextIsCopula && !nextIsForwardAnchor && !prevNominalTarget && !prevNumericCounter && !hasHint && !infinitiveAfterNominal && !sentenceFinalVerb
                        && !prevCollocationNoun && !orphanDeverbalSuffix && !isWsdTarget
                        && ScoringPolicy.IsHighConfidence(currentMargin))
                    {
                        Interlocked.Increment(ref ParserCounters.AdjHighConfidenceSkips);
                        continue;
                    }

                    bool forceRederive = hasHint || nextIsForwardAnchor || prevNominalTarget || prevNumericCounter || prevCollocationNoun
                                         || orphanDeverbalSuffix || isWsdTarget
                                         || ScoringPolicy.IsLowConfidence(currentMargin);

                    // infinitiveAfterNominal bypasses the prefilter: its context may turn nominal only in pass 2.
                    if (!forceRederive && !nextIsCopula && !isArchaicPass1 && !infinitiveAfterNominal
                        && !TransitionRuleEngine.CouldAnySoftRuleApply(
                         currentResult.PartsOfSpeech, currentInfo.Text,
                         prevResult?.PartsOfSpeech, prevInfo?.Text,
                         nextResult?.PartsOfSpeech, nextInfo?.Text))
                    {
                        Interlocked.Increment(ref ParserCounters.AdjSoftRuleSkips);
                        continue;
                    }

                    var dedupKey = GetDedupKey(currentInfo);

                    RederivationHelper.RederiveState? state;
                    if (orphanDeverbalSuffix)
                    {
                        state = RederivationHelper.CollectRederivationIds(currentInfo, _lookups, Deconjugator.Instance, asVerbStem: true);
                        if (state != null) allWordIds.UnionWith(state.CandidateIds);
                    }
                    else if (!rederiveCache.TryGetValue(dedupKey, out state))
                    {
                        long t0 = timing ? Stopwatch.GetTimestamp() : 0;
                        state = RederivationHelper.CollectRederivationIds(currentInfo, _lookups, Deconjugator.Instance);
                        rederiveCache[dedupKey] = state;
                        if (state != null) allWordIds.UnionWith(state.CandidateIds);
                        if (timing) ParserCounters.AddSection(ParserCounters.Section.AdjCollectIds, t0);
                    }
                    if (state == null) continue;

                    (rederiveStates[si] ??= new RederivedToken[sentenceWords.Count])[i] = new RederivedToken(state, isWsdTarget);
                    Interlocked.Increment(ref ParserCounters.AdjRederived);
                }
            }

            if (timing) ParserCounters.Lap(ParserCounters.Section.AdjPass1, ref mark);

            var wordCache = allWordIds.Count > 0
                ? await LoadWords(allWordIds)
                : new Dictionary<int, JmDictWord>();

            if (timing) ParserCounters.Lap(ParserCounters.Section.AdjWordFetch, ref mark);

            int tokenCount = 0;
            foreach (var sentenceWords in sentencePairs)
                tokenCount += sentenceWords.Count;
            var corrected = new List<DeckWord>(tokenCount);
            int globalPos = 0;
            var bonuses = new int[16];
            List<string>?[]? bonusRules = null;
            int[]? rubyBonuses = null;
            // Shareable because base scores are context-free and the copula flag clear is keyed; bonuses stay per token.
            var scoredMemo = new Dictionary<ScoredCandidatesKey, ScoredCandidates>();

            for (int si = 0; si < sentencePairs.Count; si++)
            {
                var sentenceWords = sentencePairs[si];
                bool isArchaicSentence = isClassicalBySentence[si];
                var resolvedResults = new DeckWord?[sentenceWords.Count];
                for (int ri = 0; ri < sentenceWords.Count; ri++)
                    resolvedResults[ri] = sentenceWords[ri].result;

                WsdToken[]? wsdTokens = null;
                int[]? wsdOrigToClean = null;

                for (int i = 0; i < sentenceWords.Count; i++)
                {
                    var (currentInfo, currentResult, currentMargin) = sentenceWords[i];
                    globalPos++;

                    if (currentResult == null)
                    {
                        diagnostics?.LogDroppedToken(currentInfo.Text, currentInfo.PartOfSpeech,
                            "Unresolved: no JMDict match found during lookup");
                        continue;
                    }

                    if (rederiveStates[si]?[i] is not { State: { } state } pass1)
                    {
                        corrected.Add(Choose(currentInfo, currentResult, FirstPassChoice(currentInfo, currentResult, currentMargin)));
                        continue;
                    }

                    FuriganaHint? matchingHint = FindMatchingHint(relocatedHints, currentInfo);
                    bool tokenHasHint = matchingHint != null;
                    WordInfo? nextInfo = i < sentenceWords.Count - 1 ? sentenceWords[i + 1].word : null;
                    bool nextIsCopula = nextInfo != null && TransitionRuleSets.CopulaForms.Contains(nextInfo.Text);

                    bool hasCollocationNoun = false;
                    if (currentResult.PartsOfSpeech.Contains(PartOfSpeech.Verb))
                    {
                        for (int k = Math.Max(0, i - 3); k < i && !hasCollocationNoun; k++)
                            hasCollocationNoun = resolvedResults[k] is { } kr
                                                 && TransitionRuleSets.NounVerbCollocations.ContainsKey(kr.WordId);
                        hasCollocationNoun |= i >= 2 && MinedCollocation(resolvedResults[i - 2], sentenceWords[i - 1].word,
                                                                         currentResult.WordId) != null;
                    }

                    bool isWsdTarget = pass1.IsWsdTarget;

                    // A confident sentence-final verb takes only the interjection override (行けよ), unless a collocating noun precedes it.
                    bool onlyInterjectionAllowed = i == sentenceWords.Count - 1
                        && ScoringPolicy.IsHighConfidence(currentMargin)
                        && currentResult.PartsOfSpeech.Contains(PartOfSpeech.Verb)
                        && !hasCollocationNoun
                        && !isWsdTarget;

                    bool followsClauseArgument = i == sentenceWords.Count - 1 && i > 0
                        && IsClauseArgument(sentenceWords[i - 1].word, resolvedResults[i - 1], currentInfo);

                    List<FormCandidate>? candidates = null;
                    bool memoHit = false;
                    bool hasMemoKey = false;
                    ScoredCandidatesKey memoKey = default;
                    FormScoringContext? memoContext = null;

                    // Kanji surfaces only: kana after a numeral is usually not a counter (何|か, not 箇/課).
                    bool admitCounters = i > 0
                        && AdjacentWordScorer.IsNumericSurface(sentenceWords[i - 1].word.Text)
                        && currentInfo.Text.Any(JapaneseTextHelper.IsKanji)
                        && HasCounterLookup(currentInfo.Text);

                    // Hinted tokens skip the memo: the hint changes the POS filter and is per position.
                    if (!tokenHasHint)
                    {
                        memoKey = new ScoredCandidatesKey(state,
                            currentInfo.HasPartOfSpeechSection(PartOfSpeechSection.PossibleDependant),
                            isArchaicSentence, i == 0, i == sentenceWords.Count - 1, nextIsCopula, admitCounters,
                            followsClauseArgument);
                        hasMemoKey = true;
                    }

                    if (hasMemoKey && scoredMemo.TryGetValue(memoKey, out var memo))
                    {
                        Interlocked.Increment(ref ParserCounters.AdjMemoHits);
                        if (diagnostics == null && !hasCollocationNoun && !isWsdTarget && memo.IsStableFor(currentResult, onlyInterjectionAllowed))
                        {
                            corrected.Add(Choose(currentInfo, currentResult, FirstPassChoice(currentInfo, currentResult, currentMargin)));
                            continue;
                        }
                        candidates = memo.Candidates;
                        memoContext = memo.Context;
                        memoHit = true;
                    }
                    else
                    {
                        long t0 = timing ? Stopwatch.GetTimestamp() : 0;
                        candidates = RederivationHelper.BuildCandidatesFromWords(state, wordCache, skipPosFilter: tokenHasHint,
                                                                                 allowCounterCandidates: admitCounters);
                        ParserCounters.Add(ref ParserCounters.AdjCandidatesBuilt, candidates.Count);
                        if (timing) ParserCounters.AddSection(ParserCounters.Section.AdjBuildCandidates, t0);
                    }

                    // A kana surface can't resolve to a kanji-only homograph (kana なくなる ≠ 亡くなる).
                    if (!memoHit)
                        candidates = DropImpossibleKanaReadingCandidates(candidates, currentInfo);

                    if (candidates == null || candidates.Count == 0)
                    {
                        corrected.Add(Choose(currentInfo, currentResult, FirstPassChoice(currentInfo, currentResult, currentMargin)));
                        continue;
                    }

                    long tCtx = timing ? Stopwatch.GetTimestamp() : 0;
                    WordInfo? prevInfo = i > 0 ? sentenceWords[i - 1].word : null;
                    var prevResult = i > 0 ? resolvedResults[i - 1] : null;
                    var nextResult = i < sentenceWords.Count - 1 ? sentenceWords[i + 1].result : null;

                    var scoringContext = memoContext ?? FormScoringContext.Create(
                        currentInfo.Text, currentInfo.DictionaryForm, currentInfo.NormalizedForm,
                        currentInfo.IsPersonNameContext, currentInfo.Reading,
                        isArchaicSentence,
                        isSentenceInitial: i == 0,
                        isSentenceFinal: i == sentenceWords.Count - 1,
                        sudachiPOS: currentInfo.PartOfSpeech,
                        isSudachiPossibleDependant: currentInfo.HasPartOfSpeechSection(PartOfSpeechSection.PossibleDependant),
                        followsClauseArgument: followsClauseArgument);

                    // 来い → int 2742070, not 来る's imperative; only this pass knows the token is sentence-final.
                    var sfInterjCurrent = scoringContext.IsSentenceFinal
                        ? FindCandidate(candidates, currentResult.WordId, currentResult.ReadingIndex)
                        : null;
                    bool interjectionFlip = sfInterjCurrent != null
                        && FormCandidateSelector.ApplySentenceFinalInterjection(sfInterjCurrent, candidates, scoringContext) != null;

                    // Copula follows nominals only, so nouns must be eligible for the noun-copula synergy.
                    if (nextIsCopula)
                        foreach (var c in candidates)
                            c.IsPosIncompatibleDirectSurface = false;

                    if (!memoHit)
                        foreach (var c in candidates)
                            c.SetScoreTrace(FormCandidateScorer.Score(c, scoringContext, ArchaicPosTypes));

                    if (hasMemoKey && !memoHit)
                    {
                        var entry = new ScoredCandidates(candidates, scoringContext,
                            currentResult.WordId, currentResult.ReadingIndex,
                            AllCandidatesRefineTo(candidates, scoringContext, currentResult), interjectionFlip);
                        scoredMemo[memoKey] = entry;
                        if (diagnostics == null && !hasCollocationNoun && !isWsdTarget && entry.IsStableFor(currentResult, onlyInterjectionAllowed))
                        {
                            corrected.Add(Choose(currentInfo, currentResult, FirstPassChoice(currentInfo, currentResult, currentMargin)));
                            continue;
                        }
                    }

                    Interlocked.Increment(ref ParserCounters.AdjTokensScored);
                    ParserCounters.Add(ref ParserCounters.AdjCandidatesScored, candidates.Count);
                    bool anyNonZeroBonus = false;

                    var context = AdjacentWordScorer.AdjacentContext.Create(
                                                                         prevResult?.PartsOfSpeech,
                                                                         prevInfo?.Text,
                                                                         nextResult?.PartsOfSpeech,
                                                                         nextInfo?.Text);

                    Dictionary<int, int>? collocMap = null;
                    for (int k = Math.Max(0, i - 3); k < i; k++)
                    {
                        var rr = resolvedResults[k];
                        if (rr == null)
                            continue;

                        if (TransitionRuleSets.NounVerbCollocations.TryGetValue(rr.WordId, out var collocations))
                        {
                            collocMap ??= new Dictionary<int, int>();
                            foreach (var cv in collocations)
                                collocMap[cv.TargetWordId] = collocMap.GetValueOrDefault(cv.TargetWordId) + cv.Bonus;
                        }

                    }

                    if (i >= 2 && MinedCollocation(resolvedResults[i - 2], sentenceWords[i - 1].word, currentResult.WordId) is { } mined)
                    {
                        collocMap ??= new Dictionary<int, int>();
                        collocMap[mined.TargetWordId] = collocMap.GetValueOrDefault(mined.TargetWordId) + mined.Bonus;
                    }

                    // The next surface (前/後) selects a homograph reading the priority scorer would miss.
                    if (nextInfo != null)
                    {
                        foreach (var (targetWordId, anchor) in TransitionRuleSets.ForwardAnchorBoosts)
                        {
                            if (Array.IndexOf(anchor.NextAnchors, nextInfo.Text) >= 0)
                            {
                                collocMap ??= new Dictionary<int, int>();
                                collocMap[targetWordId] = collocMap.GetValueOrDefault(targetWordId) + anchor.Bonus;
                            }
                        }
                    }

                    // A nominal on the left selects the enumerating homograph (NといいNといい).
                    Dictionary<int, int>? prevNominalMap = null;
                    if (prevResult != null
                        && TransitionRuleSets.PrevNominalBoostSurfaces.Contains(currentInfo.Text)
                        && PosMask.Has(PosMask.NounLike, PosMask.FromList(prevResult.PartsOfSpeech)))
                    {
                        foreach (var (targetWordId, boost) in TransitionRuleSets.PrevNominalBoosts)
                        {
                            if (boost.Surface != currentInfo.Text) continue;
                            collocMap ??= new Dictionary<int, int>();
                            prevNominalMap ??= new Dictionary<int, int>();
                            collocMap[targetWordId] = collocMap.GetValueOrDefault(targetWordId) + boost.Bonus;
                            prevNominalMap[targetWordId] = boost.Bonus;
                        }
                    }

                    WsdPrediction? wsdPrediction = null;
                    bool prevNumericCounterP2 = i > 0
                        && AdjacentWordScorer.IsNumericSurface(sentenceWords[i - 1].word.Text)
                        && HasCounterLookup(currentInfo.Text)
                        && !currentResult.PartsOfSpeech.Contains(PartOfSpeech.Numeral);
                    if (isWsdTarget && !tokenHasHint && collocMap == null && !prevNumericCounterP2)
                    {
                        if (wsdTokens == null)
                            (wsdTokens, wsdOrigToClean) = WsdScorer.BuildSentenceTokens(sentenceWords);
                        int cleanIdx = wsdOrigToClean![i];
                        if (cleanIdx >= 0)
                            wsdPrediction = WsdScorer.Predict(wsdTokens, cleanIdx);
                        if (wsdPrediction.HasValue
                            && FindCandidate(candidates, currentResult.WordId, currentResult.ReadingIndex) is { } firstPick
                            && !WsdScorer.MayOverrideKanaPick(wsdPrediction.Value, firstPick, candidates))
                            wsdPrediction = null;
                    }

                    bool wsdOverrode = false;
                    string? hintHiragana = matchingHint.HasValue
                        ? KanaScoringHelpers.ToNormalizedHiragana(matchingHint.Value.Reading, convertLongVowelMark: false)
                        : null;
                    if (timing) ParserCounters.AddSection(ParserCounters.Section.AdjContext, tCtx);
                    long tScore = timing ? Stopwatch.GetTimestamp() : 0;
                    if (bonuses.Length < candidates.Count)
                        bonuses = new int[Math.Max(candidates.Count, bonuses.Length * 2)];
                    if (diagnostics != null && (bonusRules == null || bonusRules.Length < candidates.Count))
                    {
                        bonusRules = new List<string>?[bonuses.Length];
                        rubyBonuses = new int[bonuses.Length];
                    }

                    var contextSources = new ContextBonusSources(candidates, scoringContext, collocMap, prevNominalMap, wsdPrediction,
                                                                 hintHiragana, currentInfo.Text, nextInfo?.Text);

                    for (int ci = 0; ci < candidates.Count; ci++)
                    {
                        var candidate = candidates[ci];
                        int rubyContextBonus = wsdPrediction.HasValue
                            ? WsdScorer.ComputePass2Bonus(wsdPrediction.Value, candidate, candidates, scoringContext)
                            : 0;
                        if (rubyContextBonus > 0) wsdOverrode = true;

                        int collocBonus = collocMap != null && collocMap.TryGetValue(candidate.Word.WordId, out var cb) ? cb : 0;
                        int furiganaBonus = Scoring.FuriganaHintScorer.Score(candidate, hintHiragana, currentInfo.Text);

                        int bonus = AdjacentWordScorer.CalculateContextBonus(candidate, context) + collocBonus + rubyContextBonus + furiganaBonus;
                        bonuses[ci] = bonus;
                        if (bonus != 0) anyNonZeroBonus = true;
                        if (diagnostics == null)
                            continue;

                        bonusRules![ci] = ListContextRules(candidate, context, contextSources);
                        rubyBonuses![ci] = rubyContextBonus;
                    }

                    if (timing) ParserCounters.AddSection(ParserCounters.Section.AdjScoreCandidates, tScore);

                    // Archaic context changes base scores and can flip the winner.
                    if (!anyNonZeroBonus && isArchaicSentence)
                    {
                        var phase2Best = candidates.MaxBy(c => c.TotalScore);
                        anyNonZeroBonus = phase2Best != null &&
                                          (phase2Best.Word.WordId != currentResult.WordId ||
                                           phase2Best.ReadingIndex != currentResult.ReadingIndex);
                    }

                    if (!interjectionFlip && (!anyNonZeroBonus || onlyInterjectionAllowed))
                    {
                        corrected.Add(Choose(currentInfo, currentResult, FirstPassChoice(currentInfo, currentResult, currentMargin)));
                        continue;
                    }

                    long tSel = timing ? Stopwatch.GetTimestamp() : 0;
                    var getBonusFunc = BonusLookup(candidates, bonuses);

                    var newBest = FormCandidateSelector.PickTopCandidatesWithBonus(candidates, getBonusFunc);
                    if (newBest != null)
                    {
                        if (wsdOverrode || tokenHasHint)
                        {
                            // Keep sentence-final interjection (来い!) and kana-form remap, but don't let Pass-1
                            // frequency/priority caps undo a confident WSD override or explicit furigana hint.
                            newBest = FormCandidateSelector.ApplySentenceFinalInterjection(newBest, candidates, scoringContext) ?? newBest;
                            newBest = FormCandidateSelector.ApplyKanaSurfaceKanjiFormRemap(newBest, candidates, scoringContext) ?? newBest;
                        }
                        else
                        {
                            newBest = FormCandidateSelector.RefineBest(newBest, candidates, scoringContext);
                        }
                    }
                    if (timing) ParserCounters.AddSection(ParserCounters.Section.AdjSelect, tSel);
                    int newBestBonus = newBest != null ? getBonusFunc(newBest) : 0;
                    int newBestAdjusted = newBest != null ? ScoringPolicy.EffectiveScore(newBest) + newBestBonus : int.MinValue;

                    bool changed = newBest != null &&
                                   (newBest.Word.WordId != currentResult.WordId || newBest.ReadingIndex != currentResult.ReadingIndex);

                    if (diagnostics != null && newBest != null
                        && IndexOfInstance(candidates, newBest) is var newBestIdx and >= 0
                        && (bonusRules![newBestIdx] is { Count: > 0 } || changed))
                    {
                        var dnb = (rules: bonusRules[newBestIdx], rubyBonus: rubyBonuses![newBestIdx]);
                        var firstPassCandidate = FindCandidate(candidates, currentResult.WordId, currentResult.ReadingIndex);
                        var firstPassScore = firstPassCandidate?.TotalScore ?? 0;
                        int firstPassRuby = firstPassCandidate != null && IndexOfInstance(candidates, firstPassCandidate) is var fpIdx and >= 0
                            ? rubyBonuses[fpIdx]
                            : 0;

                        diagnostics!.AdjacentScoring.Add(new AdjacentScoringEntry
                                                        {
                                                            Position = globalPos - 1, Surface = currentInfo.Text, LeftContext =
                                                                prevInfo != null
                                                                    ? new AdjacentTokenInfo
                                                                      {
                                                                          Text = prevInfo.Text, Pos = prevInfo.PartOfSpeech
                                                                      }
                                                                    : null,
                                                            RightContext = nextInfo != null
                                                                ? new AdjacentTokenInfo
                                                                  {
                                                                      Text = nextInfo.Text, Pos = nextInfo.PartOfSpeech
                                                                  }
                                                                : null,
                                                            RulesMatched = dnb.rules ?? [],
                                                            FirstPassWinner = new AdjacentCandidateInfo
                                                                              {
                                                                                  WordId = currentResult.WordId,
                                                                                  ReadingIndex = currentResult.ReadingIndex,
                                                                                  Score = firstPassScore, ContextBonus = 0,
                                                                                  AdjustedScore = firstPassScore,
                                                                                  RubyContextBonus = firstPassRuby
                                                                              },
                                                            AdjustedWinner = new AdjacentCandidateInfo
                                                                             {
                                                                                 WordId = newBest.Word.WordId,
                                                                                 ReadingIndex = newBest.ReadingIndex,
                                                                                 Score = newBest.TotalScore, ContextBonus = newBestBonus,
                                                                                 AdjustedScore = newBestAdjusted,
                                                                                 RubyContextBonus = dnb.rubyBonus
                                                                             },
                                                            Changed = changed
                                                        });
                    }

                    if (changed && newBest != null)
                    {
                        Interlocked.Increment(ref ParserCounters.AdjTokensChanged);
                        bool wordIdChanged = newBest.Word.WordId != currentResult.WordId;
                        var newResult = new DeckWord
                                        {
                                            WordId = newBest.Word.WordId, OriginalText = currentInfo.Text,
                                            ReadingIndex = newBest.ReadingIndex, Occurrences = currentResult.Occurrences, Conjugations =
                                                newBest.DeconjForm?.Process is ["casual kind request"] &&
                                                newBest.Word.PartsOfSpeech.Contains("adj-na")
                                                    ? []
                                                    : newBest.DeconjForm?.Process.ToList() ??
                                                      (wordIdChanged ? [] : currentResult.Conjugations),
                                            PartsOfSpeech = [..newBest.Word.CachedPOS], Origin = newBest.Word.Origin,
                                            SudachiReading = currentInfo.Reading, SudachiPartOfSpeech = currentInfo.PartOfSpeech
                                        };
                        var contextRules = ListContextRules(newBest, context, contextSources);
                        var firstPick = FindCandidate(candidates, currentResult.WordId, currentResult.ReadingIndex);
                        corrected.Add(Choose(currentInfo, newResult, new WordChoice(WordChoiceKind.Context,
                            DescribeOverride(contextRules, firstPick != null ? ListContextRules(firstPick, context, contextSources) : [],
                                             interjectionFlip, isArchaicSentence))));
                        resolvedResults[i] = newResult;
                    }
                    else
                    {
                        corrected.Add(Choose(currentInfo, currentResult, FirstPassChoice(currentInfo, currentResult, currentMargin)));
                    }
                }
            }

            if (timing) ParserCounters.Lap(ParserCounters.Section.AdjPass2, ref mark);
            return corrected;
        }

        private static Dictionary<(int sentenceIndex, int wordIndex), int?> BuildMarginMap(
            List<SentenceInfo> sentences,
            List<(DeckWord? word, int? margin)> processedWithMargins)
        {
            var map = new Dictionary<(int, int), int?>();
            int flatIndex = 0;
            for (int si = 0; si < sentences.Count; si++)
            {
                for (int wi = 0; wi < sentences[si].Words.Count; wi++)
                {
                    if (sentences[si].Words[wi].word.PartOfSpeech == PartOfSpeech.SupplementarySymbol)
                        continue;
                    if (flatIndex < processedWithMargins.Count)
                        map[(si, wi)] = processedWithMargins[flatIndex].margin;
                    flatIndex++;
                }
            }

            return map;
        }
    }
}

using System.Diagnostics;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.Diagnostics;
using Jiten.Parser.Grammar;
using Jiten.Parser.Resegmentation;
using Jiten.Parser.Scoring;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        private static void PreprocessSentences(List<SentenceInfo> sentences,
                                                ParserDiagnostics? diagnostics = null,
                                                HashSet<string>? protectedSurfaces = null,
                                                BenchmarkTimings? timings = null)
        {
            Stopwatch? sw = timings != null ? Stopwatch.StartNew() : null;

            void DbgDump(string label)
            {
                if (MorphologicalAnalyser.StageDebug)
                    Console.WriteLine($"[prep] {label}: " + string.Join("|", sentences.SelectMany(s => s.Words).Select(w => w.word.Text)));
            }

            CleanSentenceTokens(sentences);
            DbgDump("CleanSentenceTokens");
            SplitSuruInflectionsForNounCompounding(sentences);
            SplitUnknownNounTokens(sentences, protectedSurfaces, diagnostics);
            DbgDump("SplitUnknownNounTokens");

            if (sw != null) { timings!.PrepOtherMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            CombineNounCompounds(sentences);
            DbgDump("CombineNounCompounds");

            ReclassifyLeftoverPrefixChars(sentences);
            DbgDump("ReclassifyLeftoverPrefixChars");

            if (sw != null) { timings!.PrepNounCompoundsMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            CombineCompounds(sentences);
            DbgDump("CombineCompounds");

            if (sw != null) { timings!.PrepCompoundsMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            CombineExpressions(sentences);
            DbgDump("CombineExpressions");

            CombineLexicalAdverbs(sentences);
            DbgDump("CombineLexicalAdverbs");

            if (sw != null) { timings!.PrepExpressionsMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            RepairLongVowels(sentences);
            DbgDump("RepairLongVowels");

            if (sw != null) { timings!.PrepOtherMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            FilterOrphanedMisparses(sentences, diagnostics);
            ValidateGrammaticalSequences(sentences, diagnostics);
            StripTrailingParticles(sentences);

            if (sw != null) { timings!.PrepGrammarMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            PinCompoundVerbTails(sentences, diagnostics);

            ResegmentationEngine.TryImproveUncertainSpans(sentences, _lookups, _wordFrequencyRanks, WordMeta, protectedSurfaces,
                                                          diagnostics);

            if (sw != null) { timings!.PrepResegmentationMs += sw.Elapsed.TotalMilliseconds; sw.Restart(); }

            MarkPersonNameHonorificContexts(sentences);

            if (sw != null) { timings!.PrepOtherMs += sw.Elapsed.TotalMilliseconds; }
        }

        private static readonly HashSet<string> ArchaicPosTypes =
        [
            "v2a-s", "v2b-k", "v2b-s", "v2d-k", "v2d-s", "v2g-k", "v2g-s",
            "v2h-k", "v2h-s", "v2k-k", "v2k-s", "v2m-k", "v2m-s", "v2n-s",
            "v2r-k", "v2r-s", "v2s-s", "v2t-k", "v2t-s", "v2w-s", "v2y-k",
            "v2y-s", "v2z-s",
            "v4b", "v4g", "v4h", "v4k", "v4m", "v4n", "v4r", "v4s", "v4t",
            "adj-kari", "adj-ku", "adj-shiku"
        ];

        // Sentence-level archaic context markers; ぬ and べき are excluded as too common in modern formal prose.
        private static readonly HashSet<string> ClassicalMarkerSurfaces =
        [
            "けり", "けれ", // classical past/retrospective auxiliary
            "べし", "べく", // classical necessity/conjecture
            "ごとし", "ごとく", "ごとき", // classical similarity auxiliary
            "まほし", "まほしく", // classical desiderative
            "たまふ", "たまへ", "たまひ", // classical honorific verb (v4h)
            "汝", "なんじ", // archaic pronoun (literary/fantasy)
        ];

        private static bool IsClassicalSentence(
            IReadOnlyList<(WordInfo word, DeckWord? result, int? margin)> sentenceWords)
            => sentenceWords.Any(w => ClassicalMarkerSurfaces.Contains(w.word.Text));

        private static List<(WordInfo word, int position, int length)> CopySentencePrefix(
            List<(WordInfo word, int position, int length)> words, int upToExclusive)
        {
            var copy = new List<(WordInfo word, int position, int length)>(words.Count);
            for (int j = 0; j < upToExclusive; j++)
                copy.Add(words[j]);
            return copy;
        }

        private static void FilterOrphanedMisparses(List<SentenceInfo> sentences, ParserDiagnostics? diagnostics = null)
        {
            foreach (var sentence in sentences)
            {
                var words = sentence.Words;
                bool anyFiltered = false;
                var result = new List<(WordInfo word, int position, int length)>(words.Count);

                for (int i = words.Count - 1; i >= 0; i--)
                {
                    var word = words[i].word;

                    bool nextIsLongVowel = result.Count > 0 && result[^1].word.Text == "ー";

                    // A pin is a repair stage's word decision, never noise (ソ in 親ソ; す as する, not すんだ=済んだ).
                    bool shouldFilter = MisparsesRemove.Contains(word.Text) &&
                                        word.PreMatchedWordId == null &&
                                        !(nextIsLongVowel && word.Text.Length == 1 && JapaneseTextHelper.IsAllKana(word.Text)) &&
                                        !word.Text.EndsWith('ー');

                    bool isSingleKanaStutter = !nextIsLongVowel && word.Text.Length == 1 && JapaneseTextHelper.IsAllKana(word.Text)
                                               && word.PreMatchedWordId == null;
                    if (shouldFilter ||
                        word.PartOfSpeech == PartOfSpeech.Noun && !nextIsLongVowel && (
                            isSingleKanaStutter ||
                            word.Text is "エナ" or "えな"
                        ) ||
                        word.PartOfSpeech == PartOfSpeech.Symbol && isSingleKanaStutter)
                    {
                        // The shard may be a cut-off first mora (１つ|ま|ねた → 真似た), so try joining before deleting.
                        if (result.Count > 0 && TryJoinShredWithFollowing(word, result[^1].word, out var joinedDictForm))
                        {
                            var following = result[^1];
                            var joined = following.word.Recut(word.Text + following.word.Text,
                                word.Reading + following.word.Reading, pos: PartOfSpeech.Verb, lemma: joinedDictForm,
                                start: word.StartOffset >= 0 ? word.StartOffset : following.word.StartOffset);
                            result[^1] = (joined, words[i].position, words[i].length + following.length);
                            diagnostics?.LogParserEvent(
                                "FilterOrphanedMisparses", "join", [word.Text, following.word.Text],
                                [joined.Text], $"shred joined to following token (dict form {joinedDictForm})");
                            anyFiltered = true;
                            continue;
                        }

                        diagnostics?.LogParserEvent(
                            "FilterOrphanedMisparses", "remove", [word.Text], null,
                            shouldFilter ? "in MisparsesRemove list" : "single-kana stutter / noise noun");
                        anyFiltered = true;
                        continue;
                    }

                    result.Add(words[i]);
                }

                if (anyFiltered)
                {
                    result.Reverse();
                    sentence.Words = result;
                }
            }
        }

        /// <summary>The join must deconjugate to a verb/adjective (まねた → 真似る); noun keys bring back collisions.</summary>
        private static bool TryJoinShredWithFollowing(WordInfo shred, WordInfo following, out string dictForm)
        {
            dictForm = "";

            if (!JapaneseTextHelper.IsAllKana(shred.Text) || following.Text.Length == 0 || !JapaneseTextHelper.IsAllKana(following.Text))
                return false;
            if (following.PartOfSpeech is PartOfSpeech.SupplementarySymbol or PartOfSpeech.Symbol
                or PartOfSpeech.Particle or PartOfSpeech.Auxiliary or PartOfSpeech.BlankSpace)
                return false;

            string joined;
            try
            {
                joined = KanaConverter.ToHiragana(shred.Text + following.Text, convertLongVowelMark: false);
            }
            catch
            {
                return false;
            }

            foreach (var form in Deconjugator.Instance.Deconjugate(joined))
            {
                if (form.Process.Length == 0 || form.Tags.Length == 0) continue;
                var lastTag = form.Tags[^1];
                if (!lastTag.StartsWith('v') && lastTag != "adj-i") continue;
                if (!_lookups.TryGetValue(form.Text, out var ids)) continue;
                // The entry must be a verb/adjective (not ひむ "hymn"), uk or prioritized (真似る is ichi1), never archaic.
                if (!ids.Any(id => WordMeta.TryGetValue(id, out var meta)
                                   && !meta.IsTrueName
                                   && Array.Exists(meta.Pos, p => p is PartOfSpeech.Verb or PartOfSpeech.IAdjective)
                                   && meta.GetPriorityScore(true) > (IsKanaAppropriateId(id) ? ArchaicOnlyPriorityFloor : 0)))
                    continue;

                dictForm = form.Text;
                return true;
            }

            return false;
        }

        private static void ValidateGrammaticalSequences(List<SentenceInfo> sentences,
                                                         ParserDiagnostics? diagnostics = null)
        {
            foreach (var sentence in sentences)
                TransitionRuleEngine.ApplyHardRules(sentence.Words, HasNonNameLookup, diagnostics);
        }

        /// <summary>Shatters lookup-less nouns so CombineNounCompounds can re-cut them (各党 + 幹部 → 各 + 党幹部).</summary>
        private static void SplitUnknownNounTokens(List<SentenceInfo> sentences, HashSet<string>? protectedSurfaces = null,
                                                   ParserDiagnostics? diagnostics = null)
        {
            foreach (var sentence in sentences)
            {
                if (sentence.Words.Count == 0)
                    continue;

                bool anySplit = false;
                var result = new List<(WordInfo word, int position, int length)>(sentence.Words.Count);

                for (int w = 0; w < sentence.Words.Count; w++)
                {
                    var (word, position, length) = sentence.Words[w];
                    if (protectedSurfaces != null && protectedSurfaces.Contains(word.Text))
                    {
                        result.Add((word, position, length));
                        continue;
                    }

                    if (TrySplitDigitsFromUnits(word, position, result, diagnostics)
                        || TrySplitKanjiNumber(word, position, w + 1 < sentence.Words.Count ? sentence.Words[w + 1].word.Text : "",
                                               result, diagnostics))
                    {
                        anySplit = true;
                        continue;
                    }

                    // 母性的な → 母性 + 的な when only the base has a lookup.
                    if (word.Text.Length >= 3 &&
                        (word.Text.EndsWith('的') || word.Text.EndsWith("的な", StringComparison.Ordinal)) &&
                        !HasLookup(word.Text))
                    {
                        var suffixLen = word.Text.EndsWith("的な", StringComparison.Ordinal) ? 2 : 1;
                        var baseText = word.Text[..^suffixLen];
                        var suffixText = word.Text[^suffixLen..];
                        if (HasLookup(baseText))
                        {
                            var splitNa = suffixLen == 2 && !HasLookup(baseText + "的");
                            if (splitNa)
                                (suffixText, suffixLen) = ("的", 1);
                            var baseWord = word.Recut(baseText, word.Reading);
                            var suffixWord = word.Recut(suffixText, suffixLen == 2 ? "テキナ" : "テキ", pos: PartOfSpeech.Suffix);
                            diagnostics?.LogParserEvent(
                                "SplitUnknownNounTokens", "split", [word.Text], [baseText, suffixText],
                                "的-suffix split: full form has no lookup, base does");
                            result.Add((baseWord, position, baseText.Length));
                            result.Add((suffixWord, position + baseText.Length, suffixLen));
                            if (splitNa)
                            {
                                var na = word.Recut("な", "ナ", pos: PartOfSpeech.Auxiliary, lemma: "だ");
                                result.Add((na, position + baseText.Length + 1, 1));
                            }

                            anySplit = true;
                            continue;
                        }
                    }

                    if (TrySplitOrdinalPerson(word, position, result, diagnostics))
                    {
                        anySplit = true;
                        continue;
                    }

                    // Digit runs (四十七) stay whole or the tail bleeds into a counter (四十 + 七分); 五万 shatters to keep 万.
                    if (word.Text.Length >= 2 &&
                        PosMapper.IsNounForCompounding(word.PartOfSpeech) &&
                        word.Text.All(JapaneseTextHelper.IsKanji) &&
                        !word.Text.All(c => NumeralKanji.Contains(c)) &&
                        !(_lookups.TryGetValue(word.Text, out var ids) && ids.Count > 0))
                    {
                        diagnostics?.LogParserEvent(
                            "SplitUnknownNounTokens", "split", [word.Text],
                            word.Text.Select(c => c.ToString()).ToArray(),
                            "kanji-only noun without lookup split to single chars for recombination");

                        for (int j = 0; j < word.Text.Length; j++)
                        {
                            var charText = word.Text[j].ToString();
                            var splitWord = word.Recut(charText, "");
                            if (j == 0 && charText == "何" && HasCounterSenseAvailable(word.Text[1..]))
                                splitWord.PinTo(2846738, 0);
                            result.Add((splitWord, position + j, 1));
                        }

                        anySplit = true;
                    }
                    else
                    {
                        result.Add((word, position, length));
                    }
                }

                if (anySplit)
                    sentence.Words = result;
            }
        }

        /// <summary>A number with no entry (２万, 五千) splits at its unit, pinned so ２万|人 never reads 万人 and 五千 never 五線.</summary>
        private static bool TrySplitDigitsFromUnits(WordInfo word, int position,
                                                    List<(WordInfo word, int position, int length)> result,
                                                    ParserDiagnostics? diagnostics)
        {
            var text = word.Text;
            bool unlistedDigitUnit = text.Length == 2 && "一二三四五六七八九".Contains(text[0]) && NumberUnitWordIds.ContainsKey(text[1]);
            if (text.Length < 2 || !(char.IsDigit(text[0]) || text.Contains('〇') || unlistedDigitUnit)
                || (unlistedDigitUnit ? HasNonNameLookup(text) : HasLookup(text)))
                return false;

            bool hasUnit = false;
            foreach (var c in text)
            {
                if (NumberUnitWordIds.ContainsKey(c))
                    hasUnit = true;
                else if (!char.IsDigit(c) && c != '．' && !NumeralKanji.Contains(c))
                    return false;
            }

            if (!hasUnit)
                return false;

            for (int start = 0; start < text.Length;)
            {
                int end = start + 1;
                bool isUnit = NumberUnitWordIds.TryGetValue(text[start], out var unitId);
                while (!isUnit && end < text.Length && !NumberUnitWordIds.ContainsKey(text[end]))
                    end++;

                var piece = text[start..end];
                var pieceWord = word.Recut(piece, "")
                    .PinTo(isUnit ? unitId : null, 0, guards: PinGuards.Compounds | PinGuards.MisparseGates);
                result.Add((pieceWord, position + start, piece.Length));
                start = end;
            }

            diagnostics?.LogParserEvent("SplitUnknownNounTokens", "split", [text], text.Select(c => c.ToString()).ToArray(),
                                        "number with no entry split from its unit");
            return true;
        }

        /// <summary>三人目 with no entry is 三人 and 目; cut into characters it would join as 人目 "public eye".</summary>
        private static bool TrySplitOrdinalPerson(WordInfo word, int position,
                                                  List<(WordInfo word, int position, int length)> result,
                                                  ParserDiagnostics? diagnostics)
        {
            var text = word.Text;
            if (text.Length < 3 || !text.EndsWith("人目", StringComparison.Ordinal)
                || !AdjacentWordScorer.IsNumericSurface(text[..^2]) || HasNonNameLookup(text))
                return false;

            int people = text.Length - 1;
            if (HasNonNameLookup(text[..people]))
                result.Add((word.Recut(text[..people], ""), position, people));
            else
            {
                result.Add((word.Recut(text[..(people - 1)], "", pos: PartOfSpeech.Numeral), position, people - 1));
                result.Add((word.Recut("人", "ニン", pos: PartOfSpeech.Counter)
                                .PinTo(2149890, guards: PinGuards.Compounds), position + people - 1, 1));
            }
            result.Add((word.Recut("目", "メ", pos: PartOfSpeech.Suffix).PinTo(1604890, guards: PinGuards.Compounds), position + people, 1));

            diagnostics?.LogParserEvent("SplitUnknownNounTokens", "split", [text], [text[..people], "目"], "ordinal person with no entry");
            return true;
        }

        /// <summary>A kanji number with no entry (二十一, 三百五十) splits into its largest listed numbers, pinned so 一|日 never joins across the cut; 四五人 is "four or five" and stays free.</summary>
        private static bool TrySplitKanjiNumber(WordInfo word, int position, string nextText,
                                                List<(WordInfo word, int position, int length)> result,
                                                ParserDiagnostics? diagnostics)
        {
            var text = word.Text;
            if (text.Length < 2 || !text.Any(c => c is '十' or '百' or '千')
                || !text.All(c => NumeralKanji.Contains(c) && c is not ('〇' or '零') || c is '万' or '億' or '兆')
                || nextText.Length > 0 && HasNonNameLookup(text + nextText))
                return false;

            if (HasNonNameLookup(text))
            {
                if (text.Length > 2 && word.PreMatchedWordId == null && TryFindNumberWord(text, out var wholeId))
                    word.PinTo(wholeId);
                return false;
            }

            var pieces = new List<(int start, int length, int wordId)>();
            for (int start = 0; start < text.Length;)
            {
                int length = FindNumberLength(text, start, keepTens: true, out int wordId);
                if (length == 0)
                    length = FindNumberLength(text, start, keepTens: false, out wordId);
                if (length == 0)
                    return false;
                pieces.Add((start, length, wordId));
                start += length;
            }

            foreach (var (start, length, wordId) in pieces)
                result.Add((word.Recut(text.Substring(start, length), "")
                                .PinTo(wordId, guards: PinGuards.Compounds | PinGuards.MisparseGates), position + start, length));

            diagnostics?.LogParserEvent("SplitUnknownNounTokens", "split", [text],
                                        pieces.Select(p => text.Substring(p.start, p.length)).ToArray(), "kanji number with no entry");
            return true;
        }

        /// <summary>With <paramref name="keepTens"/>, 百八十 is never cut into 百八 and 十.</summary>
        private static int FindNumberLength(string text, int start, bool keepTens, out int wordId)
        {
            wordId = 0;
            for (int end = text.Length; end > start; end--)
            {
                if (keepTens && end < text.Length && "十百千".Contains(text[end]) && "一二三四五六七八九".Contains(text[end - 1]))
                    continue;
                if (TryFindNumberWord(text[start..end], out wordId))
                    return end - start;
            }
            return 0;
        }

        /// <summary>The oldest numeral entry is the plain one; later ones are mahjong and dialect readings (五 ウー).</summary>
        private static bool TryFindNumberWord(string text, out int wordId)
        {
            wordId = 0;
            if (!_lookups.TryGetValue(text, out var ids)) return false;

            foreach (var id in ids)
                if ((wordId == 0 || id < wordId) && !_nameOnlyWordIds.Contains(id)
                    && WordMeta.TryGetValue(id, out var meta) && meta.Pos.Contains(PartOfSpeech.Numeral))
                    wordId = id;
            return wordId != 0;
        }

        // Curated: free-noun kanji also carry n-pref entries yet read as the noun (前準備 → まえ, not ぜん).
        private static readonly HashSet<char> BoundPrefixKanji =
            ['総', '諸', '各', '準', '副', '反', '超', '非', '未', '汎', '准', '旧'];

        /// <summary>A leftover bound-prefix kanji before a noun takes its prefix reading (総本部: 総 そう, not ふさ).</summary>
        private static void ReclassifyLeftoverPrefixChars(List<SentenceInfo> sentences)
        {
            foreach (var sentence in sentences)
            {
                var words = sentence.Words;
                for (int i = 0; i < words.Count - 1; i++)
                {
                    var word = words[i].word;
                    if (word.PartOfSpeech is not (PartOfSpeech.Noun or PartOfSpeech.CommonNoun)
                        || word.Text.Length != 1
                        || !BoundPrefixKanji.Contains(word.Text[0]))
                        continue;

                    var next = words[i + 1].word;
                    if (next.PartOfSpeech is not (PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                        or PartOfSpeech.NaAdjective or PartOfSpeech.NominalAdjective))
                        continue;

                    if (!_lookups.TryGetValue(word.Text, out var ids))
                        continue;

                    int? prefixId = null;
                    foreach (var id in ids)
                        if (WordMeta.TryGetValue(id, out var meta) && meta.GetPrimaryPos() == PartOfSpeech.Prefix)
                        { prefixId = id; break; }

                    if (prefixId == null)
                        continue;

                    word.PartOfSpeech = PartOfSpeech.Prefix;
                    word.PinTo(prefixId);
                }
            }
        }

        // Other nouns after a bare 連用形 usually start a new clause (緩み周りの, 向け呪いを), so only productive V2 heads qualify.
        private static readonly HashSet<string> CompoundVerbHeads =
        [
            "回す", "回る", "合う", "合わせる", "切る", "切れる", "掛ける", "掛かる", "始める", "出す",
            "続ける", "終える", "終わる", "過ぎる", "直す", "返す", "込む", "尽くす", "通す", "抜く",
            "忘れる", "損なう", "損ねる", "残す", "遅れる", "慣れる", "飽きる"
        ];

        /// <summary>A noun-tagged V2 stem glued to a bare 連用形 is a verb (呼び回し → 回す, not the sumo belt 回し).</summary>
        private static void PinCompoundVerbTails(List<SentenceInfo> sentences, ParserDiagnostics? diagnostics)
        {
            foreach (var sentence in sentences)
            {
                var words = sentence.Words;
                for (int i = 1; i < words.Count; i++)
                {
                    var (word, position, _) = words[i];
                    var (prev, prevPosition, prevLength) = words[i - 1];
                    if (word.PartOfSpeech is not (PartOfSpeech.Noun or PartOfSpeech.CommonNoun)
                        || word.PreMatchedWordId != null
                        || prevPosition + prevLength != position
                        || !IsBareRenyoukei(prev))
                        continue;

                    if (VerbStemLookup.Find(word.Text, word.Reading, _lookups, WordMeta, _wordFrequencyRanks) is not { } verb
                        || !CompoundVerbHeads.Contains(verb.DictionaryForm))
                        continue;

                    VerbStemLookup.Pin(word, verb);
                    diagnostics?.LogParserEvent("PinCompoundVerbTails", "pin", [prev.Text, word.Text], [word.Text],
                                                $"verb stem after 連用形 (WordId={verb.WordId})");
                }
            }
        }

        private static bool IsBareRenyoukei(WordInfo word) =>
            word.PartOfSpeech == PartOfSpeech.Verb
            && (MorphologicalAnalyser.TryGodanDictForm(word.Text) == word.DictionaryForm
                || word.Text + "る" == word.DictionaryForm);

        private static readonly HashSet<char> TrailingParticles =
        [
            'か', 'よ', 'ね', 'な', 'ぞ', 'ぜ', 'わ', 'さ', 'の', 'に', 'と', 'も', 'で', 'は', 'が'
        ];

        private static void StripTrailingParticles(List<SentenceInfo> sentences)
        {
            foreach (var sentence in sentences)
            {
                bool anySplit = false;
                var result = new List<(WordInfo word, int position, int length)>(sentence.Words.Count);

                foreach (var (word, position, length) in sentence.Words)
                {
                    if (word.Text.Length < 3 ||
                        word.PreMatchedWordId != null ||
                        word.PartOfSpeech is PartOfSpeech.Particle or PartOfSpeech.Auxiliary or
                            PartOfSpeech.Verb or PartOfSpeech.IAdjective or PartOfSpeech.SupplementarySymbol or
                            PartOfSpeech.Symbol or PartOfSpeech.Conjunction or PartOfSpeech.Adnominal or
                            PartOfSpeech.Prefix or PartOfSpeech.BlankSpace or PartOfSpeech.Name or
                            PartOfSpeech.Suffix or PartOfSpeech.NounSuffix or PartOfSpeech.Counter or
                            PartOfSpeech.Numeral or PartOfSpeech.Filler)
                    {
                        result.Add((word, position, length));
                        continue;
                    }

                    if (HasLookup(word.Text))
                    {
                        result.Add((word, position, length));
                        continue;
                    }

                    // MA-merged tokens (遠慮しないで) aren't lookup keys but deconjugate fine in ProcessWord.
                    if (word.DictionaryForm != word.Text &&
                        !string.IsNullOrEmpty(word.DictionaryForm) &&
                        HasLookup(word.DictionaryForm))
                    {
                        result.Add((word, position, length));
                        continue;
                    }

                    var text = word.Text;
                    string textHira;
                    try
                    {
                        textHira = KanaConverter.ToNormalizedHiragana(text);
                    }
                    catch
                    {
                        result.Add((word, position, length));
                        continue;
                    }

                    // A name-only remainder doesn't count: ブリタニカ is not ブリタニ+か.
                    char lastChar = textHira[^1];
                    bool hasTrailingParticle = textHira.Length >= 3 && TrailingParticles.Contains(lastChar);
                    bool remainderKnown = hasTrailingParticle &&
                                          (HasNonNameLookup(text[..^1]) ||
                                           (textHira.Length >= 5 &&
                                            Deconjugator.Instance.Deconjugate(textHira[..^1])
                                                       .Any(f => HasNonNameLookup(f.Text))));
                    if (remainderKnown)
                    {
                        var remainder = text[..^1];
                        var particleStr = text[^1..];
                        result.Add((word.Recut(remainder, word.Reading),
                                    position, length - 1));
                        result.Add((WordInfo.Fresh(particleStr, "", PartOfSpeech.Particle, normalized: ""),
                                    position + length - 1, 1));
                        anySplit = true;
                        continue;
                    }

                    result.Add((word, position, length));
                }

                if (anySplit)
                    sentence.Words = result;
            }
        }

        private static void CleanSentenceTokens(List<SentenceInfo> sentences)
        {
            foreach (var sentence in sentences)
            {
                foreach (var (word, _, _) in sentence.Words)
                {
                    // Symbols stay as boundary markers.
                    if (word.PartOfSpeech == PartOfSpeech.SupplementarySymbol)
                        continue;

                    word.Text = StripNonTokenChars(word.Text).Replace("ッー", "");
                }

                sentence.Words.RemoveAll(w => string.IsNullOrWhiteSpace(w.word.Text) &&
                                              w.word.PartOfSpeech != PartOfSpeech.SupplementarySymbol);
            }
        }

        /// <summary>Compared per UTF-16 code unit, so surrogate halves are never token chars.</summary>
        internal static bool IsTokenChar(char c) =>
            c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9')
                or (>= '\u3040' and <= '\u30FF') or (>= '\u4E00' and <= '\u9FAF')
                or (>= '\uFF21' and <= '\uFF3A') or (>= '\uFF41' and <= '\uFF5A') or (>= '\uFF10' and <= '\uFF19')
                or (>= '\u3005' and <= '\u3007') or '．';

        private static int CountTokenChars(ReadOnlySpan<char> text)
        {
            int count = 0;
            foreach (var c in text)
            {
                if (IsTokenChar(c))
                    count++;
            }

            return count;
        }

        internal static string StripNonTokenChars(string text)
        {
            int firstDropped = 0;
            while (firstDropped < text.Length && IsTokenChar(text[firstDropped]))
                firstDropped++;
            if (firstDropped == text.Length)
                return text;

            Span<char> kept = text.Length <= 256 ? stackalloc char[text.Length] : new char[text.Length];
            text.AsSpan(0, firstDropped).CopyTo(kept);
            int length = firstDropped;
            for (int i = firstDropped + 1; i < text.Length; i++)
            {
                if (IsTokenChar(text[i]))
                    kept[length++] = text[i];
            }

            return new string(kept[..length]);
        }
    }
}

using Jiten.Core.Data;
using Jiten.Parser.Grammar;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        private static void BuildCompoundHashSet()
        {
            var set = new FilteredHashSet(_lookups.Count);
            int maxLen = 0;
            foreach (var key in _lookups.Keys)
            {
                set.Add(HiraRollingHash(key));
                if (key.Length > maxLen) maxLen = key.Length;
            }
            _compoundHashSet = set;
            _maxLookupKeyLength = maxLen;
            _hashBasePowers = new long[maxLen + 1];
            _hashBasePowers[0] = 1;
            for (int i = 1; i <= maxLen; i++)
                _hashBasePowers[i] = unchecked(_hashBasePowers[i - 1] * HASH_BASE);
        }

        private static long HiraRollingHash(string s)
        {
            unchecked
            {
                long h = 0;
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c >= 'ァ' && c <= 'ヶ') c = (char)(c - 0x60);
                    h = h * HASH_BASE + c;
                }
                return h;
            }
        }

        private static readonly HashSet<string> ExpressionExclusions =
            ["このように", "そのように", "あのように", "どのように", "のように",
             "この様に", "その様に", "あの様に", "どの様に", "の様に",
             "何だと", "なんだと",
             // Their JMDict interjection/discourse senses rarely apply.
             "それが", "それは", "これが", "これは", "あれが", "あれは",
             // The temper idiom is rare; fiction means literal insect-killing (小の虫を殺す).
             "虫を殺す", "むしをころす", "虫を殺し", "むしをころし",
             // こと is almost always the nominalizer (関与することを好まない).
             "ことを好む", "事を好む", "ことをこのむ",
             // The idiom is rare; prose means "know that man" (この男を知っているか).
             "男を知る", "男を知って", "男を知った", "男を知ってる", "男を知っている",
             "男を知らない", "男を知り"];

        /// <summary>Kana 空にする needs a noun marker before it (コップをからにする); elsewhere から is the particle (食べてからにする).</summary>
        private static bool IsHomophoneOfExpression(
            List<(WordInfo word, int position, int length)> words, int start, string surface, string dictForm)
        {
            return dictForm switch
            {
                "からにする" or "からになる" => start == 0 || words[start - 1].word.Text is not ("を" or "が" or "は" or "も"),
                "そうとする" => true,
                "はいになる" or "ハイになる" => surface.StartsWith("ハイ", StringComparison.Ordinal),
                _ => false
            };
        }

        /// <summary>Curated: JMDict also lists compositional pairs (のです, それを, 外に) that must stay split.</summary>
        private static readonly HashSet<string> TwoTokenExpressionWhitelist =
        [
            "どちらも", "どっちも", "いつでも", "何時でも", "一人で", "ひとりで", "独りで",
            "ものか", "もんか", "たまるか", "堪るか", "それとも", "至るまで", "いたるまで",
            "史上初", "綺麗さっぱり", "きれいさっぱり", "とはいえ", "とは言え", "あいよ", "いいや"
        ];

        /// <summary>Idioms with elided を; curated because compositional 〜を〜 entries (服を着る) must stay split.</summary>
        private static readonly Dictionary<(string, string), string> TwoTokenNounVerbIdioms = new()
        {
            [("カマ", "かける")] = "カマをかける",
            [("かま", "かける")] = "かまをかける",
            [("鎌", "かける")] = "鎌をかける",
            [("鎌", "掛ける")] = "鎌を掛ける",
        };

        private static readonly string[] TwoTokenIdiomVerbs = [.. TwoTokenNounVerbIdioms.Keys.Select(k => k.Item2).Distinct()];

        private static void CombineExpressions(List<SentenceInfo> sentences)
        {
            foreach (var sentence in sentences)
                CombineExpressionsInSentence(sentence);
        }

        /// <summary>Hash fold (c - 0x60) matches ToHiragana here, so a hash miss proves a lookup miss; ヶ/ゎ go slow.</summary>
        private static bool IsHashFoldSafeChar(char c) =>
            (c >= 'ぁ' && c <= 'ゔ' && c != 'ゎ') ||
            (c >= 'ァ' && c <= 'ヴ' && c != 'ヮ') ||
            c == 'ー' || c == '々' ||
            (c >= '一' && c <= '鿿');                     // CJK unified ideographs

        private static bool IsHashFoldSafe(string s)
        {
            for (int i = 0; i < s.Length; i++)
                if (!IsHashFoldSafeChar(s[i]))
                    return false;
            return true;
        }

        /// <summary>False only when the hash proves no lookup key equals prefix + tail; unsafe chars always pass.</summary>
        private static bool PrefixTailMayMatch(bool prefixSafe, bool prefixLenOk, long prefixHash, int prefixLen, string tail)
        {
            if (!prefixSafe || !IsHashFoldSafe(tail))
                return true;

            return prefixLenOk
                   && tail.Length <= _maxLookupKeyLength
                   && prefixLen + tail.Length <= _maxLookupKeyLength
                   && _compoundHashSet!.Contains(unchecked(prefixHash * _hashBasePowers![tail.Length] + HiraRollingHash(tail)));
        }

        private static readonly HashSet<long> ExpressionExclusionHashes = BuildExpressionExclusionHashes();

        private static HashSet<long> BuildExpressionExclusionHashes()
        {
            var set = new HashSet<long>();
            foreach (var text in ExpressionExclusions)
                set.Add(HiraRollingHash(text));
            return set;
        }

        private static readonly HashSet<long> TwoTokenExpressionWhitelistHashes = BuildTwoTokenWhitelistHashes();

        private static HashSet<long> BuildTwoTokenWhitelistHashes()
        {
            var set = new HashSet<long>();
            foreach (var text in TwoTokenExpressionWhitelist)
                set.Add(HiraRollingHash(text));
            return set;
        }

        private static void CombineExpressionsInSentence(SentenceInfo sentence)
        {
            {
                if (sentence.Words.Count < 3)
                    return;

                var words = sentence.Words;
                var tokenHashes = new long[words.Count];
                var tokenLens = new int[words.Count];
                var tokenSafe = new bool[words.Count];
                for (int w = 0; w < words.Count; w++)
                {
                    var text = words[w].word.Text;
                    tokenHashes[w] = HiraRollingHash(text);
                    tokenLens[w] = text.Length;
                    tokenSafe[w] = IsHashFoldSafe(text);
                }

                Span<long> cumHash = stackalloc long[9];
                Span<int> cumLen = stackalloc int[9];
                Span<bool> cumLenOk = stackalloc bool[9];

                List<(WordInfo word, int position, int length)>? result = null;
                int i = 0;

                while (i < sentence.Words.Count)
                {
                    int bestMatch = 1;
                    string? matchedText = null;

                    int maxWindow = Math.Min(8, sentence.Words.Count - i);
                    int firstParticle = int.MaxValue;
                    for (int j = 0; j < maxWindow; j++)
                    {
                        var pos = sentence.Words[i + j].word.PartOfSpeech;
                        if (pos == PartOfSpeech.SupplementarySymbol
                            || sentence.Words[i + j].word is { KeptOutOfExpressions: true, PreMatchedWordId: not null })
                        {
                            maxWindow = j;
                            break;
                        }

                        if (pos == PartOfSpeech.Particle && firstParticle == int.MaxValue)
                            firstParticle = j;
                    }

                    int cumBuilt = 0;
                    int safeUpTo = 0;
                    cumHash[0] = 0;
                    cumLen[0] = 0;
                    cumLenOk[0] = true;

                    for (int windowSize = maxWindow; windowSize >= 2; windowSize--)
                    {
                        // Whitelist-only: no POS gate separates compositional pairs (すると) from units (どちらも).
                        if (windowSize == 2)
                        {
                            // A hash miss proves a whitelist miss, skipping the concat allocation.
                            string? pairText = null;
                            if (tokenLens[i + 1] >= _hashBasePowers!.Length ||
                                TwoTokenExpressionWhitelistHashes.Contains(
                                    unchecked(tokenHashes[i] * _hashBasePowers[tokenLens[i + 1]] + tokenHashes[i + 1])))
                                pairText = ConcatTokenTexts(sentence.Words, i, 2);

                            if (pairText != null && TwoTokenExpressionWhitelist.Contains(pairText))
                            {
                                // The conjunction とはいえ never continues into ない (とは言えない).
                                bool blockedByNegation = pairText is "とはいえ" or "とは言え"
                                    && i + 2 < sentence.Words.Count
                                    && sentence.Words[i + 2].word.Text is "ない" or "ません" or "ん" or "なかった";
                                // いいや = "nope" only clause-initially; 天気もいいや is いい+や.
                                bool blockedNonInitial = pairText == "いいや" && i > 0;
                                // Rhetorical ものか follows a predicate (負ける、ものか); after a nominal it's もの+か (どのようなものか).
                                bool blockedMonoKa = false;
                                if (pairText is "ものか" or "もんか")
                                {
                                    int p = i - 1;
                                    while (p >= 0 && sentence.Words[p].word.PartOfSpeech
                                           is PartOfSpeech.SupplementarySymbol or PartOfSpeech.Symbol
                                              or PartOfSpeech.BlankSpace)
                                        p--;
                                    blockedMonoKa = !(p >= 0 && sentence.Words[p].word.PartOfSpeech
                                        is PartOfSpeech.Verb or PartOfSpeech.IAdjective or PartOfSpeech.Auxiliary);
                                }

                                if (!blockedByNegation && !blockedNonInitial && !blockedMonoKa
                                    && !IsExpressionBoundaryTheft(sentence.Words, i, 2))
                                {
                                    bestMatch = 2;
                                    matchedText = pairText;
                                    break;
                                }
                            }
                            else if (sentence.Words[i + 1].word.DictionaryForm is { } idiomVerb
                                     && Array.IndexOf(TwoTokenIdiomVerbs, idiomVerb) >= 0
                                     && TwoTokenNounVerbIdioms.TryGetValue((sentence.Words[i].word.Text, idiomVerb),
                                                                           out var idiomDictForm)
                                     && !IsExpressionBoundaryTheft(sentence.Words, i, 2))
                            {
                                bestMatch = 2;
                                matchedText = idiomDictForm;
                                break;
                            }

                            continue;
                        }

                        if (firstParticle >= windowSize)
                            continue;

                        if (cumBuilt < windowSize)
                        {
                            for (int k = cumBuilt + 1; k <= windowSize; k++)
                            {
                                int t = i + k - 1;
                                cumLen[k] = cumLen[k - 1] + tokenLens[t];
                                bool ok = cumLenOk[k - 1] && cumLen[k] <= _maxLookupKeyLength;
                                cumLenOk[k] = ok;
                                cumHash[k] = ok
                                    ? unchecked(cumHash[k - 1] * _hashBasePowers[tokenLens[t]] + tokenHashes[t])
                                    : 0;
                                if (safeUpTo == k - 1 && tokenSafe[t]) safeUpTo = k;
                            }

                            cumBuilt = windowSize;
                        }

                        bool windowSafe = safeUpTo >= windowSize;
                        bool surfaceMayMatch = !windowSafe ||
                                               (cumLenOk[windowSize] &&
                                                (_compoundHashSet!.Contains(cumHash[windowSize]) ||
                                                 ExpressionExclusionHashes.Contains(cumHash[windowSize])));

                        bool matched = false;
                        string? combinedText = null;

                        if (surfaceMayMatch)
                        {
                            combinedText = ConcatTokenTexts(sentence.Words, i, windowSize);

                            // Katakana variants too (コレは → これは).
                            if (ExpressionExclusions.Contains(combinedText) ||
                                ExpressionExclusions.Contains(KanaConverter.ToHiragana(combinedText, convertLongVowelMark: false)))
                                continue;

                            matched = IsExpressionLookupMatch(combinedText);

                            if (!matched)
                                matched = IsMultiWordAdverbMatch(combinedText);

                            // Clusters tagged conj/prt/aux, not exp (それ|と|も), which the gates above miss.
                            if (!matched && windowSize == 3)
                                matched = IsFunctionClusterMatch(combinedText);
                        }

                        if (!matched)
                        {
                            var lastWord = sentence.Words[i + windowSize - 1].word;
                            if (lastWord.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.IAdjective
                                && !string.IsNullOrEmpty(lastWord.DictionaryForm)
                                && lastWord.DictionaryForm != lastWord.Text)
                            {
                                var dictForm = lastWord.DictionaryForm;
                                bool prefixSafe = safeUpTo >= windowSize - 1;
                                bool prefixLenOk = cumLenOk[windowSize - 1];
                                long prefixHash = cumHash[windowSize - 1];
                                int prefixLen = cumLen[windowSize - 1];

                                if (PrefixTailMayMatch(prefixSafe, prefixLenOk, prefixHash, prefixLen, dictForm))
                                {
                                    var prefix = ConcatTokenTexts(sentence.Words, i, windowSize - 1);
                                    var dictCandidate = prefix + dictForm;
                                    if (IsExpressionLookupMatch(dictCandidate))
                                    {
                                        matched = true;
                                        combinedText = dictCandidate;
                                    }
                                }

                                // DictionaryForm skips to the base (取られ → 取る), missing entries like 呆気に取られる.
                                if (!matched && windowSize <= 4)
                                {
                                    string? prefix = null;
                                    foreach (var form in Deconjugator.Instance.Deconjugate(lastWord.Text))
                                    {
                                        if (form.Process.Length > 2 || form.Text == lastWord.Text || form.Text == dictForm)
                                            continue;
                                        if (!PrefixTailMayMatch(prefixSafe, prefixLenOk, prefixHash, prefixLen, form.Text))
                                            continue;
                                        prefix ??= ConcatTokenTexts(sentence.Words, i, windowSize - 1);
                                        var candidate = prefix + form.Text;
                                        if (IsExpressionLookupMatch(candidate))
                                        {
                                            matched = true;
                                            combinedText = candidate;
                                            break;
                                        }
                                    }
                                }
                            }
                            // Sudachi lexicalises なくなる as its own verb, so 元も子もなくなる needs its ない tail rebuilt.
                            else if (lastWord.PartOfSpeech == PartOfSpeech.Verb && lastWord.DictionaryForm == "なくなる")
                            {
                                var naiCandidate = ConcatTokenTexts(sentence.Words, i, windowSize - 1) + "ない";
                                if (IsExpressionLookupMatch(naiCandidate))
                                {
                                    matched = true;
                                    combinedText = naiCandidate;
                                }
                            }
                        }

                        // The completion paths rebuild combinedText (好まない → ことを好む) past the surface exclusion check.
                        if (matched
                            && (ExpressionExclusions.Contains(combinedText!)
                                || ExpressionExclusions.Contains(KanaConverter.ToHiragana(combinedText!, convertLongVowelMark: false))))
                            continue;

                        if (matched && (IsExpressionBoundaryTheft(sentence.Words, i, windowSize)
                                        || IsHomophoneOfExpression(sentence.Words, i, sentence.Words[i].word.Text, combinedText!)))
                            continue;

                        if (matched)
                        {
                            bestMatch = windowSize;
                            matchedText = combinedText;
                            break;
                        }
                    }

                    if (bestMatch == 1 && i + 1 < sentence.Words.Count)
                    {
                        var nextW = sentence.Words[i + 1].word;
                        if (nextW is { Text: "と", PartOfSpeech: PartOfSpeech.Particle }
                            && !(i > 0 && sentence.Words[i - 1].word.Text.Length >= 2
                                 && IsNameHonorificPair(sentence.Words[i - 1].word, sentence.Words[i].word)))
                        {
                            bool advMayMatch = true;
                            if (tokenSafe[i])
                            {
                                int advLen = tokenLens[i] + 1;
                                advMayMatch = tokenLens[i] <= _maxLookupKeyLength &&
                                              advLen <= _maxLookupKeyLength &&
                                              _compoundHashSet!.Contains(
                                                  unchecked(tokenHashes[i] * HASH_BASE + 'と'));
                            }

                            if (advMayMatch)
                            {
                                var adverbCandidate = sentence.Words[i].word.Text + "と";
                                var adverbHiragana = KanaConverter.ToHiragana(adverbCandidate, convertLongVowelMark: false);
                                List<int>? advWordIds = null;
                                if ((_lookups.TryGetValue(adverbCandidate, out advWordIds) || _lookups.TryGetValue(adverbHiragana, out advWordIds))
                                    && advWordIds.Count > 0
                                    && AnyWithPos(advWordIds, PartOfSpeech.Adverb))
                                {
                                    bestMatch = 2;
                                    matchedText = adverbCandidate;
                                }
                            }
                        }
                    }

                    if (bestMatch > 1)
                    {
                        var dictForm = matchedText!;
                        var originalText = ConcatTokenTexts(sentence.Words, i, bestMatch);
                        var combinedReading = ConcatTokenReadings(sentence.Words, i, bestMatch);
                        int combinedLength = 0;
                        for (int j = 0; j < bestMatch; j++)
                            combinedLength += sentence.Words[i + j].length;

                        var combinedWord = WordInfo.Fresh(originalText,
                            KanaConverter.ToHiragana(combinedReading, convertLongVowelMark: false), PartOfSpeech.Expression,
                            lemma: dictForm);

                        result ??= CopySentencePrefix(sentence.Words, i);
                        result.Add((combinedWord, sentence.Words[i].position, combinedLength));
                        i += bestMatch;
                    }
                    else
                    {
                        result?.Add(sentence.Words[i]);
                        i++;
                    }
                }

                if (result != null)
                    sentence.Words = result;
            }
        }

        private static bool IsExpressionLookupMatch(string text) =>
            HasLookupWhere(text, KanaFallback.ToHiraganaKeepLongVowelMark,
                           static ids => ids.Exists(static id => _expressionWordIds.Contains(id)));

        private static bool IsMultiWordAdverbMatch(string text) =>
            HasLookupWhere(text, KanaFallback.ToHiraganaKeepLongVowelMark,
                           static ids => AnyWithPos(ids, PartOfSpeech.Adverb));

        /// <summary>Clusters JMDict tags prt/conj/aux rather than exp (それとも, ものか).</summary>
        private static bool IsFunctionClusterMatch(string text) =>
            HasLookupWhere(text, KanaFallback.ToHiraganaKeepLongVowelMark,
                           static ids => AnyWithPos(ids, PartOfSpeech.Particle)
                                         || AnyWithPos(ids, PartOfSpeech.Conjunction)
                                         || AnyWithPos(ids, PartOfSpeech.Auxiliary));

        /// <summary>Rejects merges stealing a neighbour's token: a name's honorific (ヴァレリア様|に言わせれば) or だ of だろう.</summary>
        private static bool IsExpressionBoundaryTheft(
            List<(WordInfo word, int position, int length)> words, int start, int windowSize)
        {
            var first = words[start].word;
            if (start > 0 && TransitionRuleSets.HonorificSuffixes.Contains(first.Text)
                && words[start - 1].word.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Pronoun)
                return true;

            int nextIdx = start + windowSize;
            if (nextIdx < words.Count)
            {
                var next = words[nextIdx].word;
                if (next.PartOfSpeech is not (PartOfSpeech.Particle or PartOfSpeech.Auxiliary
                    or PartOfSpeech.SupplementarySymbol))
                {
                    var concat = words[start + windowSize - 1].word.Text + next.Text;
                    if (IsCohesiveFunctionWord(concat))
                        return true;
                }
            }

            return false;
        }

        private static bool IsCohesiveFunctionWord(string text) =>
            HasLookupWhere(text, KanaFallback.ToHiraganaKeepLongVowelMark,
                           static ids => AnyWithPos(ids, PartOfSpeech.Auxiliary)
                                         || AnyWithPos(ids, PartOfSpeech.Adverb)
                                         || AnyWithPos(ids, PartOfSpeech.Conjunction)
                                         || AnyWithPos(ids, PartOfSpeech.Particle)
                                         || AnyWithPos(ids, PartOfSpeech.Expression));
    }
}

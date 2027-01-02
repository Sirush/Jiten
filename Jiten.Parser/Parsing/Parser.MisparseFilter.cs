using Jiten.Core.Data;
using Jiten.Parser.Diagnostics;
using Jiten.Parser.Misparse;
using Jiten.Parser.Scoring;

namespace Jiten.Parser
{
    public static partial class Parser
    {
        // Removed after repair stages, not in MorphologicalAnalyser: RepairLongVowelMisparses needs them for backward merges.
        private static readonly HashSet<string> MisparsesRemove =
        [
            "そ", "る", "ま", "ふ", "ち", "ほ", "す", "じ", "なさ", "い", "ぴ", "ふあ", "ぷ", "ちゅ", "にっ", "じら", "タ", "け", "イ", "イッ", "ほっ", "そっ",
            "ウー", "うー", "ううう", "うう", "ウウウウ", "ウウ", "ううっ", "かー", "ぐわー", "違", "タ", "ッ", "ニヒヒ",
            "にゃ", "ニャ", "ス"
        ];

        private static readonly HashSet<(int WordId, byte ReadingIndex)> ExcludedMisparses =
        [
            (1291070, 1), (1587980, 1), (1443970, 5), (2029660, 0), (1177490, 5), (2029000, 1),
            (1244950, 1), (1243940, 1), (2747970, 1), (2029680, 0), (1193570, 6), (1796500, 2),
            (1811220, 1), (2654270, 0), (2439040, 3), (2861095, 0), (2836250, 0),
            (1595910, 4), (2577750, 0), (1365520, 1), (1310720, 1), (1528180, 1), (2866457, 1),
            (2394370, 4), (1203250, 2), (1537250, 2), (2783750, 1), (2654250, 0), (2609820, 1),
            (1333240, 2), (2035220, 2), (5616612, 5), (2249020, 1), (2783700, 1),
            (2411420, 0), (1604890, 2), (2602280, 1), (1407450, 1), (1595120, 1), (2083370, 1),
            (2862482, 0), (2849996, 0), (1266970, 2), (2574180, 2), (2574180, 1), (1550770, 1),
            (5626489, 28), (5045509, 3), (2029780, 0), (5430309, 1), (1496170, 2), (2564800, 1),
            (2026870, 1), (1585310, 4), (1585310, 5), (2252690, 1), (2835861, 0), (1223130, 1),
            (1246880, 1), (1246880, 2), (1461140, 8), (1461140, 6), (2029700, 0), (2594040, 2),
            (1324950, 1), (1949190, 1), (1344210, 1), (2029730, 0), (5612068, 1), (1370270,3), (1581200,2), (1332670,2), (1150090,1),
            (1533340,3), (5050910,0), (2406530,0), (1243650,2), (1158500,1), (2759530,0),
            (1689970,3), (5257597,0), (1446210, 2), (2416380,1), (1244220,1),
            (1578010,2), (2028930,1), (2028930,2), (1579350, 6), (2821500, 2), (2821500, 3),
            (1592150, 2), (1467040, 6), (1311350, 1), (1175280, 1), (1578150, 4), (2029650, 0),
            (1154770, 1), (1401940, 2), (1323350, 2), (1950890, 2),
            (1429010, 1), (2871946, 0), (2871946, 1), (2872080, 0), (2872080, 1),
            (1583240, 5), (2619520, 0), (1319210, 8),
            // Rare kana forms that surface only as fragments: うほー (禹歩), はむっ (鱧), や (矢), お (尾), ハハッ, だもの (駄物), てし (手四)
            (2545990, 1), (1575020, 2), (1537760, 2), (1485770, 1), (2029740, 0), (1753980, 1), (2847163, 1),
            // Readings that only ever appear as misparses: 離 as the I Ching trigram, bare 癒 as archaic 癒る, dialect わだ (私) as 海
            (2232330, 0), (2729170, 0), (1201190, 4)
        ];

        private static async Task<List<DeckWord>> ApplyMisparseGates(
            List<SentenceInfo> sentences, List<DeckWord> corrected, List<int> lineBreaks, ParserDiagnostics? diagnostics = null)
        {
            if (corrected.Count == 0) return corrected;

            var wordIds = corrected.Select(w => w.WordId).Distinct();
            var wordData = await LoadWords(wordIds);

            var flatTokens = new List<WordInfo>();
            var sentenceInitial = new List<bool>();
            // Symbols in the gap before each token, so gates see its frame; whitespace is transparent, sentence ends are hard.
            var symbolsBefore = new List<string>();
            string pendingSymbols = "";
            foreach (var sentence in sentences)
            {
                bool first = true;
                // After an opening quote the next content token is initial, even after a speaker tag (【テオドール】「ああ).
                bool afterOpeningQuote = false;
                foreach (var (word, _, _) in sentence.Words)
                {
                    if (word.PartOfSpeech == PartOfSpeech.SupplementarySymbol)
                    {
                        if (word.Text.Length > 0 && OpeningQuoteChars.Contains(word.Text[^1]))
                            afterOpeningQuote = true;
                        pendingSymbols += word.Text;
                        continue;
                    }
                    if (word.PartOfSpeech == PartOfSpeech.BlankSpace)
                    {
                        // Whitespace keeps no gap of its own, or neighbour walks would double-count symbols.
                        flatTokens.Add(word);
                        sentenceInitial.Add(first || afterOpeningQuote);
                        symbolsBefore.Add("");
                        continue;
                    }
                    flatTokens.Add(word);
                    sentenceInitial.Add(first || afterOpeningQuote);
                    symbolsBefore.Add(pendingSymbols);
                    pendingSymbols = "";
                    first = false;
                    afterOpeningQuote = false;
                }
                pendingSymbols += "\n";
            }
            string trailingSymbols = pendingSymbols;

            var droppedByGate = new Dictionary<int, string>();
            int ci = 0;

            // A stutter-dedup drop's surviving twin is vocabulary (はいはい), not burst material.
            bool IsGateDropped(int idx) => idx >= 0 && idx < flatTokens.Count
                                           && droppedByGate.TryGetValue(idx, out var gate)
                                           && gate != "kana-stutter-before-word";

            // pi/ni are the neighbours whose drop state the decision read; -1 when it read none.
            MisparseDecision EvaluateAt(int i, DeckWord deckWord, out int pi, out int ni)
            {
                var token = flatTokens[i];
                pi = ni = -1;

                // Rewrite-rule pins (え|っつった) are never SFX; PreMatchedWordId alone isn't enough (ぐすっ → 具す would return).
                if (token.PinnedByRewriteRule && token.PreMatchedWordId != null)
                    return default;

                if (!MisparseGates.MayBeKanaFragment(token.Text)
                    && (deckWord.OriginalText.Length == 0
                        || !MisparseGates.MayBeKanaFragment(deckWord.OriginalText)))
                    return default;

                wordData.TryGetValue(deckWord.WordId, out var jmWord);
                var (isUk, hasKanji, readingIsIchi, attestsForm, attestsLiterally) = MisparseGates.GetWordFlags(
                    jmWord, deckWord.ReadingIndex,
                    deckWord.OriginalText.Length > 0 ? deckWord.OriginalText : token.Text);

                // Empty remnants are skipped as neighbours, but their symbol gaps still count.
                pi = i - 1;
                bool spaceBefore = false;
                while (pi >= 0 && (flatTokens[pi].Text.Length == 0
                                   || flatTokens[pi].PartOfSpeech == PartOfSpeech.BlankSpace))
                {
                    if (flatTokens[pi].PartOfSpeech == PartOfSpeech.BlankSpace) spaceBefore = true;
                    pi--;
                }
                var prev = pi >= 0 ? flatTokens[pi] : null;

                ni = i + 1;
                string symAfter = "";
                bool spaceAfter = false;
                while (ni < flatTokens.Count)
                {
                    symAfter += symbolsBefore[ni];
                    bool niIsBlank = flatTokens[ni].PartOfSpeech == PartOfSpeech.BlankSpace;
                    if (niIsBlank) spaceAfter = true;
                    if (flatTokens[ni].Text.Length > 0 && !niIsBlank) break;
                    ni++;
                }
                if (ni >= flatTokens.Count) symAfter += trailingSymbols;
                var next = ni < flatTokens.Count ? flatTokens[ni] : null;

                bool prevDropped = IsGateDropped(pi);
                bool nextDropped = IsGateDropped(ni);

                // Scraps flanking a token form one blob (ず|がんっ); a non-word blob has no word fragments.
                // Symbols split blobs (って、くっさ), and a vowel after a verb is its elongation (わかる|う).
                bool prevIsShard = (MisparseGates.IsKanaShardNeighbour(prev) || prevDropped)
                                   && symbolsBefore[i].Length == 0 && !spaceBefore;
                bool nextIsShard = (MisparseGates.IsKanaShardNeighbour(next) || nextDropped)
                                   && symAfter.Length == 0 && !spaceAfter;
                if (nextIsShard && next != null
                    && token.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.IAdjective
                    && next.Text.All(c => "あいうえおぁぃぅぇぉーっッ".Contains(c)))
                    nextIsShard = false;
                bool blobUnattested = false;
                if (prevIsShard || nextIsShard)
                {
                    string blob = (prevIsShard ? prev!.Text : "")
                                  + (deckWord.OriginalText.Length > 0 ? deckWord.OriginalText : token.Text)
                                  + (nextIsShard ? next!.Text : "");
                    blobUnattested = !_lookups.ContainsKey(blob);
                }

                var ctx = new MisparseGateContext(token, deckWord, prev, next, isUk, hasKanji, readingIsIchi,
                    sentenceInitial[i],
                    symbolsBefore[i],
                    symAfter,
                    attestsForm,
                    attestsLiterally,
                    blobUnattested,
                    prevDropped,
                    nextDropped,
                    KanaScoringHelpers.HasFrequencyMarker(jmWord?.Priorities, includeJiten: false),
                    symbolsBefore[i].Length > 0 || spaceBefore || lineBreaks.BinarySearch(token.StartOffset) >= 0);

                return MisparseGates.Evaluate(in ctx);
            }

            var kept = new List<(int flatIdx, DeckWord word, int pi, int ni, bool prevDropped, bool nextDropped)>(corrected.Count);
            for (int i = 0; i < flatTokens.Count && ci < corrected.Count; i++)
            {
                if (flatTokens[i].ResolvedWordId == null) continue;

                var deckWord = corrected[ci++];
                var decision = EvaluateAt(i, deckWord, out int pi, out int ni);
                if (decision.IsMisparsed)
                {
                    droppedByGate[i] = decision.GateId ?? "";
                    diagnostics?.LogDroppedToken(flatTokens[i].Text, flatTokens[i].PartOfSpeech,
                        $"misparsed:{decision.GateId}");
                    continue;
                }

                kept.Add((i, deckWord, pi, ni, IsGateDropped(pi), IsGateDropped(ni)));
            }

            // A drop can orphan its neighbour (ず|がんっ: がん falls, then ず), so re-check until stable.
            for (int pass = 0; pass < 3; pass++)
            {
                bool changed = false;
                for (int k = kept.Count - 1; k >= 0; k--)
                {
                    var (i, deckWord, pi, ni, prevDropped, nextDropped) = kept[k];
                    // Gates read other decisions only through these two flags; unchanged flags repeat the keep.
                    if (IsGateDropped(pi) == prevDropped && IsGateDropped(ni) == nextDropped)
                        continue;

                    var decision = EvaluateAt(i, deckWord, out pi, out ni);
                    if (!decision.IsMisparsed)
                    {
                        kept[k] = (i, deckWord, pi, ni, IsGateDropped(pi), IsGateDropped(ni));
                        continue;
                    }

                    droppedByGate[i] = decision.GateId ?? "";
                    diagnostics?.LogDroppedToken(flatTokens[i].Text, flatTokens[i].PartOfSpeech,
                        $"misparsed:{decision.GateId}");
                    kept.RemoveAt(k);
                    changed = true;
                }
                if (!changed) break;
            }

            var result = new List<DeckWord>(corrected.Count);
            foreach (var (i, deckWord, _, _, _, _) in kept)
            {
                flatTokens[i].KeptForm = (deckWord.WordId, deckWord.ReadingIndex);
                result.Add(deckWord);
            }

            while (ci < corrected.Count)
                result.Add(corrected[ci++]);

            return result;
        }

        private static List<ParsedOccurrence> ListOccurrences(List<SentenceInfo> sentences, HashSet<(int, byte)> keptForms)
        {
            var occurrences = new List<ParsedOccurrence>();
            foreach (var sentence in sentences)
                foreach (var (token, _, _) in sentence.Words)
                    if (token.KeptForm is { } form && keptForms.Contains(form))
                        occurrences.Add(new ParsedOccurrence(form.WordId, form.ReadingIndex, token.Text, token.Choice ?? default, token.ShapedBy));
            return occurrences;
        }

        private static List<DeckWord> ExcludeFinalMisparses(IEnumerable<DeckWord> words, ParserDiagnostics? diagnostics = null)
        {
            if (ExcludedMisparses.Count == 0)
                return words.ToList();

            var kept = new List<DeckWord>();
            foreach (var w in words)
            {
                if (ExcludedMisparses.Contains((w.WordId, w.ReadingIndex)))
                {
                    diagnostics?.LogParserEvent(
                        "ExcludeFinalMisparses", "remove", [w.OriginalText], null,
                        $"(WordId={w.WordId}, ReadingIndex={w.ReadingIndex}) in ExcludedMisparses");
                    continue;
                }
                kept.Add(w);
            }

            return kept;
        }
    }
}

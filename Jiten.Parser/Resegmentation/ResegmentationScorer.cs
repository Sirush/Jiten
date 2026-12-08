using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.Data;

namespace Jiten.Parser.Resegmentation;

internal static class ResegmentationScorer
{
    private const int MaxSpanLength      = 14;
    private const int MaxEdgeLength      = 10;
    private const int MaxEdgesPerStart   = 10;
    private const int BeamWidth          = 16;
    private const int KanaReadingFragmentMaxRank = 10000;

    private static readonly bool ResegDebug = Environment.GetEnvironmentVariable("JITEN_RESEG_DEBUG") != null;

    /// <summary>Single-kana particles valid in katakana-styled text (オマエガ来イ); other single kana are shred noise.</summary>
    internal static bool IsKatakanaParticleChar(char c) =>
        c is 'ガ' or 'ヲ' or 'ニ' or 'ハ' or 'ヘ' or 'デ' or 'ト' or 'モ' or 'カ' or 'ノ';

    private static bool IsKatakanaRunChar(char c) => JapaneseTextHelper.IsKatakanaWordChar(c);

    public static List<SpanTokenCandidate> BuildEdges(
        string spanText,
        int startPos,
        Dictionary<string, List<int>> lookups)
    {
        var result = new List<SpanTokenCandidate>(MaxEdgesPerStart);
        int maxLen = Math.Min(MaxEdgeLength, spanText.Length - startPos);

        for (int len = maxLen; len >= 1 && result.Count < MaxEdgesPerStart; len--)
        {
            // Single-kana noise (リ/ン) crowds correct paths out of the beam; mirrors the engine's HasBadSingleKana gate.
            if (len == 1 && JapaneseTextHelper.IsKana(spanText[startPos])
                         && !(startPos == 0 && spanText[startPos] is 'お' or 'ご')
                         && !IsKatakanaParticleChar(spanText[startPos]))
                continue;

            if (CutsNumber(spanText, startPos) || CutsNumber(spanText, startPos + len))
                continue;

            var slice = spanText.Substring(startPos, len);
            List<int>? wordIds = null;

            if (lookups.TryGetValue(slice, out var direct) && direct.Count > 0)
            {
                wordIds = direct;
            }
            else
            {
                try
                {
                    var hira = KanaConverter.ToNormalizedHiragana(slice);
                    if (hira != slice && lookups.TryGetValue(hira, out var hiraIds) && hiraIds.Count > 0)
                        wordIds = hiraIds;

                }
                catch { }
            }

            if (wordIds != null)
                result.Add(new SpanTokenCandidate(startPos, len, wordIds));
        }

        return result;
    }

    // Verb-only matches (スク→空く) are never components; suffix-only (ディ→デー) only close a span, prefix-only only open one.
    private static bool IsPlausibleSegment(SpanTokenCandidate edge,
        Dictionary<int, JmDictWordMeta> wordMeta, bool isFirst, bool isFinal)
    {
        foreach (var id in edge.WordIds)
        {
            if (!wordMeta.TryGetValue(id, out var meta)) return true;
            foreach (var p in meta.Pos)
            {
                switch (p)
                {
                    case PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.NaAdjective
                        or PartOfSpeech.Adverb or PartOfSpeech.Pronoun or PartOfSpeech.Name
                        or PartOfSpeech.Counter or PartOfSpeech.Numeral or PartOfSpeech.IAdjective
                        or PartOfSpeech.Expression or PartOfSpeech.Interjection:
                        return true;
                    case PartOfSpeech.Suffix or PartOfSpeech.NounSuffix or PartOfSpeech.Particle
                        or PartOfSpeech.Auxiliary when isFinal:
                        return true;
                    case PartOfSpeech.Prefix when isFirst:
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>No resegmentation cut may fall inside a written number (十四日 must not become 十|四日).</summary>
    private static bool CutsNumber(string text, int at) =>
        at > 0 && at < text.Length && IsNumeral(text[at - 1]) && IsNumeral(text[at]);

    private static bool IsNumeral(char c) => char.IsDigit(c) || "一二三四五六七八九十百千〇".Contains(c);

    public static SpanPath? FindBestPath(
        string spanText,
        Dictionary<string, List<int>> lookups,
        Dictionary<int, int>? frequencyRanks = null,
        int beamWidth = BeamWidth,
        bool forbidFullSpanEdge = false,
        Dictionary<int, JmDictWordMeta>? wordMeta = null)
    {
        if (spanText.Length == 0 || spanText.Length > MaxSpanLength)
            return null;

        // partialScore must track ScorePath's per-segment additive terms.
        var beamByPos = new Dictionary<int, List<(int segCount, int lastLen, int partialScore, List<SpanTokenCandidate> segs)>>();
        beamByPos[0] = [(0, 0, 0, [])];

        bool filterKatakanaFragments = wordMeta != null && JapaneseTextHelper.IsAllKatakana(spanText);

        for (int pos = 0; pos < spanText.Length; pos++)
        {
            if (!beamByPos.TryGetValue(pos, out var states) || states.Count == 0)
                continue;

            var edges = BuildEdges(spanText, pos, lookups);
            // For a name-only span the whole-span edge just re-finds the bad name.
            if (forbidFullSpanEdge && pos == 0)
                edges.RemoveAll(e => e.Length == spanText.Length);
            // A katakana fragment attested only via a rare kanji word's reading (アンブ → 安否) is coincidence.
            if (filterKatakanaFragments && frequencyRanks != null)
                edges.RemoveAll(e => e.Length < spanText.Length
                                     && !lookups.ContainsKey(spanText.Substring(e.StartChar, e.Length))
                                     && !e.WordIds.Exists(id => frequencyRanks.TryGetValue(id, out var r)
                                                                && r <= KanaReadingFragmentMaxRank));
            // Pure-katakana only: kana-normalised lookup invents verb/suffix readings (テラバイトディスク → ディ|スク).
            if (filterKatakanaFragments)
                edges.RemoveAll(e => e.Length <= 2 && e.Length < spanText.Length
                                     && !(e.Length == 1 && IsKatakanaParticleChar(spanText[e.StartChar]))
                                     && !(e.Length == 1 && pos == 0 && spanText[0] == 'ド')
                                     && !IsPlausibleSegment(e, wordMeta!, pos == 0,
                                         pos + e.Length == spanText.Length));
            // Mixed spans never cut inside a katakana run (ポンコツ車 → ポンコツ|車); pure katakana may (テラバイト|ディスク).
            if (!JapaneseTextHelper.IsAllKatakana(spanText))
                edges.RemoveAll(e => pos + e.Length < spanText.Length
                                     && IsKatakanaRunChar(spanText[pos + e.Length - 1])
                                     && IsKatakanaRunChar(spanText[pos + e.Length]));
            if (ResegDebug)
                Console.WriteLine($"[reseg] '{spanText}' pos={pos} states={states.Count} edges: " +
                                  string.Join(", ", edges.Select(e => $"{spanText.Substring(e.StartChar, e.Length)}({e.WordIds.Count})")));
            if (edges.Count == 0)
                continue;

            foreach (var state in states)
            {
                foreach (var edge in edges)
                {
                    int nextPos   = pos + edge.Length;
                    int nextCount = state.segCount + 1;

                    int edgeFreqBonus = 0;
                    if (frequencyRanks != null)
                    {
                        int bestRank = int.MaxValue;
                        foreach (int wordId in edge.WordIds)
                        {
                            if (frequencyRanks.TryGetValue(wordId, out int rank) && rank < bestRank)
                                bestRank = rank;
                        }
                        edgeFreqBonus = bestRank switch
                        {
                            <= 5000  => 30,
                            <= 15000 => 15,
                            <= 30000 => 5,
                            _        => 0
                        };
                    }

                    int edgeLengthBonus = edge.Length switch { >= 5 => 40, >= 4 => 25, >= 3 => 10, _ => 0 };
                    int nextPartial = state.partialScore + edgeFreqBonus + edgeLengthBonus - 15;

                    if (!beamByPos.TryGetValue(nextPos, out var nextStates))
                    {
                        nextStates = new List<(int, int, int, List<SpanTokenCandidate>)>(beamWidth);
                        beamByPos[nextPos] = nextStates;
                    }

                    var newSegs = new List<SpanTokenCandidate>(state.segs) { edge };
                    nextStates.Add((nextCount, edge.Length, nextPartial, newSegs));
                }
            }

            foreach (var (p, bucket) in beamByPos)
            {
                if (bucket.Count > beamWidth)
                {
                    if (frequencyRanks != null)
                    {
                        bucket.Sort((a, b) => b.partialScore.CompareTo(a.partialScore));
                    }
                    else
                    {
                        bucket.Sort((a, b) =>
                        {
                            int c = a.segCount.CompareTo(b.segCount);
                            return c != 0 ? c : b.lastLen.CompareTo(a.lastLen);
                        });
                    }
                    bucket.RemoveRange(beamWidth, bucket.Count - beamWidth);
                }
            }
        }

        if (!beamByPos.TryGetValue(spanText.Length, out var completeStates) || completeStates.Count == 0)
            return null;

        // A final single kana is allowed since it is usually a particle (ガ/ニ/ヲ).
        int maxSegments = (spanText.Length + 1) / 2;
        var validStates = completeStates
            .Where(s => s.segCount <= maxSegments && !HasNonTerminalSingleCharKana(s.segs, spanText))
            .ToList();
        if (validStates.Count == 0)
            validStates = completeStates.Where(s => s.segCount <= maxSegments).ToList();
        if (validStates.Count == 0)
            validStates = completeStates;

        // 3+ short katakana fragments (コーポ|レイ|テッド) are an OOV loanword; two-piece splits (テラバイト|ディスク) stay.
        if (filterKatakanaFragments && spanText.Length >= 5)
        {
            validStates.RemoveAll(s => s.segs.Count >= 3
                                       && s.segs.All(seg => seg.Length < 4)
                                       && !s.segs.Any(seg => seg.Length == 1
                                           && IsKatakanaParticleChar(spanText[seg.StartChar])));
            if (validStates.Count == 0)
                return null;
        }

        if (frequencyRanks != null)
        {
            // ScorePath adds structural bonuses the partial score omits.
            return validStates
                .Select(s => new SpanPath(s.segs))
                .MaxBy(p => ScorePath(p, frequencyRanks, spanText));
        }

        validStates.Sort((a, b) =>
        {
            int c = a.segCount.CompareTo(b.segCount);
            return c != 0 ? c : b.lastLen.CompareTo(a.lastLen);
        });

        return new SpanPath(validStates[0].segs);
    }

    internal static int ScorePath(SpanPath path, Dictionary<int, int> frequencyRanks, string? spanText = null)
    {
        int score = 0;
        int totalLength = 0;

        score -= 15 * path.Segments.Count;

        bool noWeakSingleCharSegments = true;
        // A single Latin char is noise only in an all-Latin span (ＤＡＴＡ → Ｄ+ＡＴＡ), not before a word (Ｂ+メロ).
        bool spanAllLatin = spanText != null && JapaneseTextHelper.IsAllLatin(spanText);
        foreach (var seg in path.Segments)
        {
            totalLength += seg.Length;
            if (seg.Length < 2)
            {
                if (spanText == null || JapaneseTextHelper.IsKana(spanText[seg.StartChar])
                                     || (spanAllLatin && JapaneseTextHelper.IsLatinLetter(spanText[seg.StartChar])))
                {
                    if (!(seg.StartChar == 0 && spanText != null && spanText[seg.StartChar] is 'お' or 'ご'))
                        noWeakSingleCharSegments = false;
                }
            }

            int bestRank = int.MaxValue;
            foreach (int wordId in seg.WordIds)
            {
                if (frequencyRanks.TryGetValue(wordId, out int rank) && rank < bestRank)
                    bestRank = rank;
            }

            score += bestRank switch
            {
                <= 5000  => 30,
                <= 15000 => 15,
                <= 30000 => 5,
                _        => 0
            };

            score += seg.Length switch { >= 5 => 40, >= 4 => 25, >= 3 => 10, _ => 0 };
        }

        if (noWeakSingleCharSegments)
            score += 50;

        if (path.Segments.Count > 0 && totalLength / path.Segments.Count >= 3)
            score += 20;

        if (spanText != null && path.Segments.Count >= 2
            && path.Segments[0] is { StartChar: 0, Length: 1 }
            && spanText[0] is 'お' or 'ご')
            score += 35;

        return score;
    }

    internal static int ScorePosTransitions(
        SpanPath path,
        Dictionary<int, PartOfSpeech> wordPosByWordId,
        PartOfSpeech? prevNeighborPos,
        PartOfSpeech? nextNeighborPos,
        Dictionary<int, int>? frequencyRanks = null)
    {
        int score = 0;

        var firstPos = ResolveSegmentPos(path.Segments[0], wordPosByWordId, frequencyRanks);
        var lastPos  = ResolveSegmentPos(path.Segments[^1], wordPosByWordId, frequencyRanks);

        if (lastPos.HasValue && IsNounLike(lastPos.Value) && nextNeighborPos == PartOfSpeech.Particle)
            score += 20;

        if (lastPos.HasValue && IsPredicateHost(lastPos.Value) && nextNeighborPos == PartOfSpeech.Auxiliary)
            score += 15;

        if (prevNeighborPos == PartOfSpeech.Numeral && firstPos == PartOfSpeech.Counter)
            score += 30;

        if (firstPos == PartOfSpeech.Counter && prevNeighborPos.HasValue && !IsNumericLike(prevNeighborPos.Value))
            score -= 15;

        if (prevNeighborPos == PartOfSpeech.Particle && firstPos.HasValue && IsNounLike(firstPos.Value))
            score += 10;

        if (prevNeighborPos == PartOfSpeech.Particle && firstPos.HasValue && !IsNounLike(firstPos.Value))
            score -= 15;

        bool allNounLike = path.Segments.All(s => ResolveSegmentPos(s, wordPosByWordId, frequencyRanks) is { } p && IsNounLike(p));
        if (allNounLike && path.Segments.Count > 1)
            score += 10;

        for (int i = 0; i < path.Segments.Count - 1; i++)
        {
            var a = ResolveSegmentPos(path.Segments[i],     wordPosByWordId, frequencyRanks);
            var b = ResolveSegmentPos(path.Segments[i + 1], wordPosByWordId, frequencyRanks);
            if (a == PartOfSpeech.Particle && b == PartOfSpeech.Particle)
                score -= 20;
        }

        return score;
    }

    private static PartOfSpeech? ResolveSegmentPos(
        SpanTokenCandidate seg,
        Dictionary<int, PartOfSpeech> wordPosByWordId,
        Dictionary<int, int>? frequencyRanks)
    {
        int bestRank = int.MaxValue;
        PartOfSpeech? bestPos = null;

        foreach (int id in seg.WordIds)
        {
            if (!wordPosByWordId.TryGetValue(id, out var pos)) continue;
            int rank = frequencyRanks != null && frequencyRanks.TryGetValue(id, out int r) ? r : int.MaxValue - 1;
            if (rank < bestRank)
            {
                bestRank = rank;
                bestPos  = pos;
            }
        }

        return bestPos;
    }

    private static bool IsNounLike(PartOfSpeech pos) =>
        pos is PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.NaAdjective
            or PartOfSpeech.NominalAdjective or PartOfSpeech.Pronoun or PartOfSpeech.Expression;

    private static bool IsPredicateHost(PartOfSpeech pos) =>
        pos is PartOfSpeech.Verb or PartOfSpeech.IAdjective or PartOfSpeech.NaAdjective or PartOfSpeech.Auxiliary;

    private static bool IsNumericLike(PartOfSpeech pos) =>
        pos is PartOfSpeech.Numeral or PartOfSpeech.Prefix
            or PartOfSpeech.Noun or PartOfSpeech.CommonNoun
            or PartOfSpeech.Pronoun or PartOfSpeech.Name;

    private static bool HasNonTerminalSingleCharKana(List<SpanTokenCandidate> segs, string spanText)
    {
        for (int i = 0; i < segs.Count - 1; i++)
        {
            var seg = segs[i];
            if (seg.Length != 1) continue;
            char c = spanText[seg.StartChar];
            if (seg.StartChar == 0 && c is '\u304A' or '\u3054') continue;
            if (c is >= '\u3041' and <= '\u3096' || c is >= '\u30A1' and <= '\u30F6')
                return true;
        }
        return false;
    }
}

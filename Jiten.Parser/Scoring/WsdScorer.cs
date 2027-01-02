using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Text;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;

namespace Jiten.Parser.Scoring;

internal readonly record struct WsdToken(string Surface, string NormDict, string ReadingHiragana, PartOfSpeech Pos);

internal readonly record struct WsdPrediction(string BestClass, float BestProb, bool IsKanaHomophone, WsdHeadwordModel? Model = null);

/// <summary>
/// Zero-allocation pure-C# SIMD scorer for the unified M1+DirectDense (128d) WSD model.
/// Replaces RubyReadingPriors / RubyPriorsScorer with:
/// - Pass 1: O(1) debiased base-rate prior lookup for multi-reading kanji
/// - Pass 2: Confidence-gated (P >= DefaultTau) contextual disambiguation for both
///           kanji homographs and non-uk kana homophones.
/// </summary>
internal static class WsdScorer
{
    public const int KanjiOverrideBonus = 200;
    public const int KanaOverrideBonus = 180;
    public const float KanaOverrideTau = 0.85f;
    public const float UsuallyKanaOverrideTau = 0.95f;

    private const string BosToken = "<BOS>";
    private const string EosToken = "<EOS>";
    private const string NumToken = "<NUM>";

    private static readonly string[] PosNames = BuildPosNames();

    private static string[] BuildPosNames()
    {
        var values = Enum.GetValues<PartOfSpeech>();
        int max = 0;
        foreach (var v in values)
            if ((int)v > max) max = (int)v;
        var arr = new string[max + 1];
        foreach (var v in values)
            arr[(int)v] = v.ToString();
        return arr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string GetPosName(PartOfSpeech pos)
    {
        int i = (int)pos;
        return (uint)i < (uint)PosNames.Length ? PosNames[i] : pos.ToString();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSkipPos(PartOfSpeech pos) =>
        pos is PartOfSpeech.Symbol or PartOfSpeech.SupplementarySymbol or PartOfSpeech.BlankSpace;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWsdContentPos(PartOfSpeech pos) =>
        pos is PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Name or PartOfSpeech.Verb
            or PartOfSpeech.IAdjective or PartOfSpeech.NaAdjective or PartOfSpeech.Adverb or PartOfSpeech.AdverbTo
            or PartOfSpeech.Pronoun or PartOfSpeech.Expression or PartOfSpeech.Counter
            or PartOfSpeech.Prefix or PartOfSpeech.Suffix;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsPass1ContentPos(PartOfSpeech pos) =>
        pos is not (PartOfSpeech.Particle or PartOfSpeech.Auxiliary or PartOfSpeech.Conjunction
            or PartOfSpeech.Symbol or PartOfSpeech.SupplementarySymbol or PartOfSpeech.BlankSpace
            or PartOfSpeech.Filler);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsCaseParticle(string s) =>
        s is "を" or "に" or "が" or "で" or "の" or "は" or "も" or "と" or "へ" or "から" or "まで" or "より";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string? GetCoarsePos(PartOfSpeech pos) => pos switch
    {
        PartOfSpeech.Verb => "V",
        PartOfSpeech.IAdjective => "ADJ",
        PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.NaAdjective => "N",
        _ => null
    };

    private static WsdHeadwordModel? FindKanaModel(WsdModel model, string surface, string dictForm, PartOfSpeech pos)
    {
        var cp = GetCoarsePos(pos);
        if (cp == null) return null;

        if (!string.IsNullOrEmpty(dictForm) && JapaneseTextHelper.IsAllKana(dictForm)
            && FindKanaModelForText(model, dictForm, cp) is { } hw)
            return hw;

        return FindKanaModelForText(model, surface, cp);
    }

    private static WsdHeadwordModel? FindKanaModelForText(WsdModel model, string text, string coarsePos)
    {
        const int maxStackChars = 128;
        int keyLength = text.Length + 1 + coarsePos.Length;
        Span<char> key = keyLength <= maxStackChars ? stackalloc char[maxStackChars] : new char[keyLength];
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            key[i] = c >= 'ァ' && c <= 'ヶ' ? (char)(c - 0x60) : c;
        }
        key[text.Length] = '|';
        coarsePos.AsSpan().CopyTo(key[(text.Length + 1)..]);

        var lookup = model.KanaModels.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(key[..keyLength], out var hw))
            return hw;
        lookup.TryGetValue(key[..text.Length], out hw);
        return hw;
    }

    /// <summary>True when Pass 2 should keep this token eligible for contextual WSD scoring.</summary>
    public static bool HasContextualModel(WordInfo wordInfo)
    {
        var model = WsdModel.Current;
        if (model == null) return false;
        if (!IsPass1ContentPos(wordInfo.PartOfSpeech)) return false;

        var surface = wordInfo.Text;
        if (string.IsNullOrEmpty(surface)) return false;

        if (!JapaneseTextHelper.IsAllKana(surface))
        {
            var dict = !string.IsNullOrEmpty(wordInfo.DictionaryForm) ? wordInfo.DictionaryForm : surface;
            return model.KanjiModels.ContainsKey(dict) || model.KanjiModels.ContainsKey(surface);
        }

        // Kana homophone: only trigger when (hiragana lemma, coarse POS) has a clean homophone model.
        var dictForm = !string.IsNullOrEmpty(wordInfo.DictionaryForm) ? wordInfo.DictionaryForm : surface;
        return FindKanaModel(model, surface, dictForm, wordInfo.PartOfSpeech) != null;
    }

    /// <summary>Pass 1 context-free debiased base-rate score for multi-reading kanji.</summary>
    public static int ScorePass1(FormCandidate candidate, FormScoringContext context)
    {
        var model = WsdModel.Current;
        if (model == null) return 0;
        if (context.IsKanaSurface || !IsPass1ContentPos(context.SudachiPOS)) return 0;

        var reading = candidate.RubyReading;
        if (reading == null) return 0;

        var kanjiKey = FindKanjiModelKey(model, candidate.Word, context.Surface);
        if (kanjiKey != null && model.KanjiModels.TryGetValue(kanjiKey, out var hw))
        {
            for (int c = 0; c < hw.Classes.Length; c++)
                if (hw.Classes[c] == reading)
                    return hw.Pass1Scores[c];
            return 0;
        }

        var uniKey = FindUnigramKey(model, candidate.Word, context.Surface);
        if (uniKey != null && model.LongTailUnigrams.TryGetValue(uniKey, out var pairs))
        {
            for (int p = 0; p < pairs.Length; p++)
                if (pairs[p].Reading == reading)
                    return pairs[p].Score;
        }

        return 0;
    }

    private static string? FindKanjiModelKey(WsdModel model, JmDictWord word, string? surface)
    {
        if (word.Forms == null) return null;
        if (surface != null)
        {
            foreach (var f in word.Forms)
                if (f.FormType == JmDictFormType.KanjiForm && f.Text == surface && model.KanjiModels.ContainsKey(f.Text))
                    return f.Text;
        }
        foreach (var f in word.Forms)
            if (f.FormType == JmDictFormType.KanjiForm && model.KanjiModels.ContainsKey(f.Text))
                return f.Text;
        return null;
    }

    private static string? FindUnigramKey(WsdModel model, JmDictWord word, string? surface)
    {
        if (word.Forms == null) return null;
        if (surface != null)
        {
            foreach (var f in word.Forms)
                if (f.FormType == JmDictFormType.KanjiForm && f.Text == surface && model.LongTailUnigrams.ContainsKey(f.Text))
                    return f.Text;
        }
        foreach (var f in word.Forms)
            if (f.FormType == JmDictFormType.KanjiForm && model.LongTailUnigrams.ContainsKey(f.Text))
                return f.Text;
        return null;
    }

    /// <summary>
    /// Builds the cleaned per-sentence token array (skipping symbols/blank spaces, normalizing numerals to &lt;NUM&gt;)
    /// and a map from original sentence index to cleaned index (-1 if skipped).
    /// </summary>
    public static (WsdToken[] CleanTokens, int[] OrigToClean) BuildSentenceTokens(
        List<(WordInfo word, DeckWord? result, int? margin)> sentenceWords)
    {
        var origToClean = new int[sentenceWords.Count];
        var clean = new List<WsdToken>(sentenceWords.Count);

        for (int i = 0; i < sentenceWords.Count; i++)
        {
            var w = sentenceWords[i].word;
            if (IsSkipPos(w.PartOfSpeech))
            {
                origToClean[i] = -1;
                continue;
            }

            origToClean[i] = clean.Count;
            string normDict = w.PartOfSpeech == PartOfSpeech.Numeral
                ? NumToken
                : (!string.IsNullOrEmpty(w.DictionaryForm) ? w.DictionaryForm : w.Text);
            string rd = !string.IsNullOrEmpty(w.Reading) ? JapaneseTextHelper.KatakanaToHiragana(w.Reading) : "";
            clean.Add(new WsdToken(w.Text, normDict, rd, w.PartOfSpeech));
        }

        return (clean.ToArray(), origToClean);
    }

    /// <summary>
    /// Runs contextual M1+DirectDense (128d) inference for a target token in a cleaned sentence.
    /// Returns null if no contextual model applies.
    /// </summary>
    public static WsdPrediction? Predict(WsdToken[] ctoks, int posIdx)
    {
        var model = WsdModel.Current;
        if (model == null || (uint)posIdx >= (uint)ctoks.Length) return null;

        ref readonly var tok = ref ctoks[posIdx];
        if (!IsPass1ContentPos(tok.Pos)) return null;

        bool isKanaSurface = JapaneseTextHelper.IsAllKana(tok.Surface);
        WsdHeadwordModel? hw = null;
        bool isKanaHomophone = false;

        if (!isKanaSurface)
        {
            if (!model.KanjiModels.TryGetValue(tok.NormDict, out hw))
                model.KanjiModels.TryGetValue(tok.Surface, out hw);
        }
        else
        {
            // Skip auxiliary-verb constructions like てみる / でみる / ていく
            if (tok.Pos == PartOfSpeech.Verb && posIdx > 0 && ctoks[posIdx - 1].NormDict is "て" or "で")
                return null;
            hw = FindKanaModel(model, tok.Surface, tok.NormDict, tok.Pos);
            isKanaHomophone = hw != null;
        }

        if (hw == null) return null;

        Span<float> logits = hw.Classes.Length <= 32
            ? stackalloc float[hw.Classes.Length]
            : new float[hw.Classes.Length];

        ComputeLogits(model, hw, ctoks, posIdx,
            includeSudachi: !isKanaHomophone,
            includeSurface: !isKanaHomophone,
            logits);

        // Softmax to get top class probability
        float maxL = logits[0];
        int bestIdx = 0;
        for (int c = 1; c < logits.Length; c++)
        {
            if (logits[c] > maxL)
            {
                maxL = logits[c];
                bestIdx = c;
            }
        }

        double sumExp = 0.0;
        for (int c = 0; c < logits.Length; c++)
            sumExp += Math.Exp(logits[c] - maxL);
        float bestProb = (float)(1.0 / sumExp);

        return new WsdPrediction(hw.Classes[bestIdx], bestProb, isKanaHomophone, hw);
    }

    /// <summary>
    /// Computes the Pass 2 candidate score bonus for a confident WSD prediction (P >= DefaultTau).
    /// Returns 0 if below threshold or if the winning class is not present among licensed candidates.
    /// </summary>
    public static int ComputePass2Bonus(
        WsdPrediction prediction,
        FormCandidate candidate,
        List<FormCandidate> allCandidates,
        FormScoringContext context,
        float? tauOverride = null)
    {
        var model = WsdModel.Current;
        if (model == null) return 0;

        float tau = tauOverride ?? (prediction.IsKanaHomophone ? MathF.Max(model.DefaultTau, KanaOverrideTau) : model.DefaultTau);
        if (prediction.BestProb < tau) return 0;

        if (!prediction.IsKanaHomophone)
        {
            // Kanji homograph: only boost if at least one candidate in allCandidates matches the predicted reading
            // and candidates actually disagree on reading.
            var candReading = candidate.RubyReading;
            if (candReading == null) return 0;

            bool bestExists = false;
            foreach (var c in allCandidates)
                if (c.RubyReading == prediction.BestClass) { bestExists = true; break; }
            if (!bestExists) return 0;

            // Remove Pass 1 unigram contribution so Pass 2 contextual score stands cleanly without double-counting.
            int baseDelta = -candidate.RubyPriorsScore;
            return candReading == prediction.BestClass ? baseDelta + KanjiOverrideBonus : baseDelta;
        }
        else
        {
            // Kana homophone: do not override katakana-exact loanwords.
            if (JapaneseTextHelper.IsAllKatakana(context.Surface)
                && allCandidates.Exists(c => c.Word.Forms.Any(f => f.Text == context.Surface)))
                return 0;

            bool bestExists = false;
            foreach (var c in allCandidates)
            {
                if (HasKanjiForm(c.Word, prediction.BestClass))
                {
                    bestExists = true;
                    break;
                }
            }
            if (!bestExists) return 0;

            return HasKanjiForm(candidate.Word, prediction.BestClass) ? KanaOverrideBonus : 0;
        }
    }

    /// <summary>
    /// Whether a kana prediction may compete with the first-pass pick. The contexts it learned from are kanji spellings, so
    /// a usually-kana pick needs near certainty to lose, and a word it has no class for cannot be judged at all.
    /// </summary>
    public static bool MayOverrideKanaPick(WsdPrediction prediction, FormCandidate pick, List<FormCandidate> allCandidates)
    {
        if (!prediction.IsKanaHomophone || prediction.Model is not { } model || HasKanjiForm(pick.Word, prediction.BestClass))
            return true;

        if (!HasKanaReading(pick.Word, model.Headword))
            return !pick.Word.PartsOfSpeech.Contains("exp") && !pick.Word.PartsOfSpeech.Contains("prt");

        if (!Array.Exists(model.Classes, c => HasKanjiForm(pick.Word, c)))
            return false;

        return prediction.BestProb >= UsuallyKanaOverrideTau
               || !pick.Word.PartsOfSpeech.Contains("uk")
               || allCandidates.Exists(c => c.Word.PartsOfSpeech.Contains("uk") && HasKanjiForm(c.Word, prediction.BestClass));
    }

    private static bool HasKanaReading(JmDictWord word, string hiragana)
    {
        if (word.Forms == null) return false;
        foreach (var f in word.Forms)
            if (f.FormType == JmDictFormType.KanaForm && JapaneseTextHelper.KatakanaToHiragana(f.Text) == hiragana)
                return true;
        return false;
    }

    private static bool HasKanjiForm(JmDictWord word, string kanjiForm)
    {
        if (word.Forms == null) return false;
        foreach (var f in word.Forms)
            if (f.FormType == JmDictFormType.KanjiForm && f.Text == kanjiForm)
                return true;
        return false;
    }

    /// <summary>Exposed internally so unit tests can assert exact floating-point parity against Python.</summary>
    internal static void ComputeLogits(
        WsdModel model,
        WsdHeadwordModel hw,
        WsdToken[] ctoks,
        int posIdx,
        bool includeSudachi,
        bool includeSurface,
        Span<float> logits)
    {
        int nCls = hw.Classes.Length;
        hw.Bias.AsSpan().CopyTo(logits);

        // 1. Collect unique 64-bit FNV-1a sparse feature hashes on stack (zero heap allocations).
        Span<ulong> hashes = stackalloc ulong[64];
        int hCount = ExtractFeatureHashes(ctoks, posIdx, includeSudachi, includeSurface, hashes);

        for (int i = 0; i < hCount; i++)
        {
            int row = hw.FindSparseRow(hashes[i]);
            if (row < 0) continue;
            int offset = row * nCls;
            var sw = hw.SparseWeights;
            for (int c = 0; c < nCls; c++)
                logits[c] += (float)sw[offset + c];
        }

        // 2. Build 128d left/right static context vectors on stack and SIMD dot-product.
        int dim = model.EmbDim;
        Span<float> vL = stackalloc float[dim];
        Span<float> vR = stackalloc float[dim];
        ExtractContextVectors(model, ctoks, posIdx, vL, vR);

        int denseStride = dim * 2;
        ReadOnlySpan<float> dense = hw.DenseWeights;
        for (int c = 0; c < nCls; c++)
        {
            int cOff = c * denseStride;
            logits[c] += TensorPrimitives.Dot(vL, dense.Slice(cOff, dim))
                       + TensorPrimitives.Dot(vR, dense.Slice(cOff + dim, dim));
        }
    }

    private static int ExtractFeatureHashes(
        WsdToken[] ctoks,
        int posIdx,
        bool includeSudachi,
        bool includeSurface,
        Span<ulong> hashes)
    {
        int n = ctoks.Length;
        int count = 0;

        static void AddUnique(Span<ulong> buf, ref int cnt, ulong h)
        {
            for (int i = 0; i < cnt; i++)
                if (buf[i] == h) return;
            if (cnt < buf.Length)
                buf[cnt++] = h;
        }

        string GetDf(int j) => j < 0 ? BosToken : (j >= n ? EosToken : ctoks[j].NormDict);
        string GetPos(int j) => j < 0 ? "BOS" : (j >= n ? "EOS" : GetPosName(ctoks[j].Pos));

        string l1 = GetDf(posIdx - 1), l2 = GetDf(posIdx - 2), l3 = GetDf(posIdx - 3);
        string r1 = GetDf(posIdx + 1), r2 = GetDf(posIdx + 2), r3 = GetDf(posIdx + 3);

        AddUnique(hashes, ref count, Hash1("L1=", l1));
        AddUnique(hashes, ref count, Hash1("L2=", l2));
        AddUnique(hashes, ref count, Hash1("L3=", l3));
        AddUnique(hashes, ref count, Hash1("R1=", r1));
        AddUnique(hashes, ref count, Hash1("R2=", r2));
        AddUnique(hashes, ref count, Hash1("R3=", r3));
        AddUnique(hashes, ref count, Hash2("L1R1=", l1, '|', r1));
        AddUnique(hashes, ref count, Hash2("L2L1=", l2, '|', l1));
        AddUnique(hashes, ref count, Hash2("R1R2=", r1, '|', r2));

        AddUnique(hashes, ref count, Hash1("LP1=", GetPos(posIdx - 1)));
        AddUnique(hashes, ref count, Hash1("LP2=", GetPos(posIdx - 2)));
        AddUnique(hashes, ref count, Hash1("RP1=", GetPos(posIdx + 1)));
        AddUnique(hashes, ref count, Hash1("RP2=", GetPos(posIdx + 2)));
        AddUnique(hashes, ref count, Hash1("TP=", GetPosName(ctoks[posIdx].Pos)));

        if (posIdx > 0)
        {
            var ls = ctoks[posIdx - 1].Surface;
            AddUnique(hashes, ref count, Hash1("L1S=", ls));
            AddUnique(hashes, ref count, Hash1("L1INFL=", ls != ctoks[posIdx - 1].NormDict ? "1" : "0"));
        }
        if (posIdx + 1 < n)
        {
            var rs = ctoks[posIdx + 1].Surface;
            AddUnique(hashes, ref count, Hash1("R1S=", rs));
            AddUnique(hashes, ref count, Hash1("R1INFL=", rs != ctoks[posIdx + 1].NormDict ? "1" : "0"));
        }

        if (includeSurface)
            AddUnique(hashes, ref count, Hash1("SF=", ctoks[posIdx].Surface));
        if (includeSudachi && ctoks[posIdx].ReadingHiragana.Length > 0)
            AddUnique(hashes, ref count, Hash1("SD=", ctoks[posIdx].ReadingHiragana));

        string? prtL = null;
        int minL = Math.Max(0, posIdx - 5);
        for (int j = posIdx - 1; j >= minL; j--)
        {
            var df = ctoks[j].NormDict;
            var pos = ctoks[j].Pos;
            if (prtL == null && IsCaseParticle(df))
                prtL = df;
            else if (IsWsdContentPos(pos) && df != NumToken)
            {
                AddUnique(hashes, ref count, Hash1("CL=", df));
                if (prtL != null)
                    AddUnique(hashes, ref count, Hash2("CLP=", df, ':', prtL));
                break;
            }
        }

        string? prtR = null;
        int maxR = Math.Min(n, posIdx + 6);
        for (int j = posIdx + 1; j < maxR; j++)
        {
            var df = ctoks[j].NormDict;
            var pos = ctoks[j].Pos;
            if (prtR == null && IsCaseParticle(df))
                prtR = df;
            else if (IsWsdContentPos(pos) && df != NumToken)
            {
                AddUnique(hashes, ref count, Hash1("CR=", df));
                if (prtR != null)
                    AddUnique(hashes, ref count, Hash2("CRP=", prtR, ':', df));
                break;
            }
        }

        int bwLo = Math.Max(0, posIdx - 6);
        int bwHi = Math.Min(n, posIdx + 7);
        for (int j = bwLo; j < bwHi; j++)
        {
            if (j == posIdx) continue;
            var df = ctoks[j].NormDict;
            if (IsWsdContentPos(ctoks[j].Pos) && df != NumToken)
                AddUnique(hashes, ref count, Hash1("BW=", df));
        }

        return count;
    }

    private static void ExtractContextVectors(
        WsdModel model,
        WsdToken[] ctoks,
        int posIdx,
        Span<float> vL,
        Span<float> vR)
    {
        vL.Clear();
        vR.Clear();
        int n = ctoks.Length;
        var vocab = model.VocabToIndex;

        bool foundL = false;
        int lo = Math.Max(0, posIdx - 6);
        for (int j = posIdx - 1; j >= lo; j--)
        {
            var df = ctoks[j].NormDict;
            if (!IsWsdContentPos(ctoks[j].Pos) || df == NumToken) continue;
            if (!vocab.TryGetValue(df, out int vi)) continue;
            float w = 1.0f / (1.0f + 0.35f * (posIdx - j));
            if (!foundL) { w *= 1.5f; foundL = true; }
            TensorPrimitives.MultiplyAdd(model.GetEmbeddingSpan(vi), w, vL, vL);
        }

        bool foundR = false;
        int hi = Math.Min(n, posIdx + 7);
        for (int j = posIdx + 1; j < hi; j++)
        {
            var df = ctoks[j].NormDict;
            if (!IsWsdContentPos(ctoks[j].Pos) || df == NumToken) continue;
            if (!vocab.TryGetValue(df, out int vi)) continue;
            float w = 1.0f / (1.0f + 0.35f * (j - posIdx));
            if (!foundR) { w *= 1.5f; foundR = true; }
            TensorPrimitives.MultiplyAdd(model.GetEmbeddingSpan(vi), w, vR, vR);
        }

        float normL = TensorPrimitives.Norm(vL);
        if (normL > 1e-8f) TensorPrimitives.Divide(vL, normL, vL);
        float normR = TensorPrimitives.Norm(vR);
        if (normR > 1e-8f) TensorPrimitives.Divide(vR, normR, vR);
    }

    private const ulong FnvOffset = 0xCBF29CE484222325UL;
    private const ulong FnvPrime = 0x100000001B3UL;

    /// <summary>Feeds the UTF-8 bytes of the text without transcoding; text holding a surrogate takes the encoder so invalid pairs hash as its replacement bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong FnvFeedUtf8(ulong h, ReadOnlySpan<char> text)
    {
        ulong start = h;
        foreach (char c in text)
        {
            if (c < 0x80)
            {
                h = (h ^ c) * FnvPrime;
            }
            else if (c < 0x800)
            {
                h = (h ^ (uint)(0xC0 | (c >> 6))) * FnvPrime;
                h = (h ^ (uint)(0x80 | (c & 0x3F))) * FnvPrime;
            }
            else if (char.IsSurrogate(c))
            {
                return FnvFeedUtf8Encoded(start, text);
            }
            else
            {
                h = (h ^ (uint)(0xE0 | (c >> 12))) * FnvPrime;
                h = (h ^ (uint)(0x80 | ((c >> 6) & 0x3F))) * FnvPrime;
                h = (h ^ (uint)(0x80 | (c & 0x3F))) * FnvPrime;
            }
        }
        return h;
    }

    private static ulong FnvFeedUtf8Encoded(ulong h, ReadOnlySpan<char> text)
    {
        int maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        Span<byte> buf = maxBytes <= 256 ? stackalloc byte[256] : new byte[maxBytes];
        int written = Encoding.UTF8.GetBytes(text, buf);
        for (int i = 0; i < written; i++)
        {
            h ^= buf[i];
            h *= FnvPrime;
        }
        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Hash1(string prefix, string a)
    {
        ulong h = FnvFeedUtf8(FnvOffset, prefix);
        return FnvFeedUtf8(h, a);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Hash2(string prefix, string a, char sep, string b)
    {
        ulong h = FnvFeedUtf8(FnvOffset, prefix);
        h = FnvFeedUtf8(h, a);
        h ^= (byte)sep;
        h *= FnvPrime;
        return FnvFeedUtf8(h, b);
    }

    public static string? GetKanaReading(JmDictWord word, byte candidateReadingIndex)
    {
        if (word.Forms == null) return null;

        int kanaFormCount = 0;
        JmDictWordForm? firstKanaForm = null;
        JmDictWordForm? candidateForm = null;

        foreach (var form in word.Forms)
        {
            if (form.ReadingIndex == candidateReadingIndex)
                candidateForm = form;
            if (form.FormType == JmDictFormType.KanaForm)
            {
                kanaFormCount++;
                firstKanaForm ??= form;
            }
        }

        if (kanaFormCount == 0) return null;
        if (kanaFormCount == 1) return JapaneseTextHelper.KatakanaToHiragana(firstKanaForm!.Text);

        if (candidateForm != null && candidateForm.FormType == JmDictFormType.KanaForm)
            return JapaneseTextHelper.KatakanaToHiragana(candidateForm.Text);

        return JapaneseTextHelper.KatakanaToHiragana(firstKanaForm!.Text);
    }
}

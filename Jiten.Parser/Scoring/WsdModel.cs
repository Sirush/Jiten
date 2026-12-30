using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Runtime.InteropServices;
using System.Text;

namespace Jiten.Parser.Scoring;

/// <summary>
/// Per-headword M1+DirectDense (128d) linear model:
///   logit[c] = Bias[c] + sum_{f in sparse} SparseWeights[f, c] + Dot(vL, DenseL[c]) + Dot(vR, DenseR[c])
/// Feature hashes are 64-bit FNV-1a over UTF-8 feature strings, stored sorted for L1-cache binary search.
/// </summary>
internal sealed class WsdHeadwordModel
{
    /// <summary>Headword without its "|V" / "|ADJ" / "|N" scope; the hiragana reading for kana models.</summary>
    public readonly string Headword;
    public readonly string[] Classes;
    public readonly float[] Bias;
    public readonly int[] Pass1Scores;
    /// <summary>Widened once on load: layout [c * 2 * EmbDim .. (c+1) * 2 * EmbDim], with DenseScale pre-baked.</summary>
    public readonly float[] DenseWeights;
    public readonly ulong[] FeatureHashes;
    /// <summary>Compact Half[FeatureHashes.Length * Classes.Length]; only hit ~15-25 times per token.</summary>
    public readonly Half[] SparseWeights;

    public WsdHeadwordModel(
        string key,
        string[] classes,
        float[] bias,
        int[] pass1Scores,
        float[] denseWeights,
        ulong[] featureHashes,
        Half[] sparseWeights)
    {
        Headword = key.Split('|')[0];
        Classes = classes;
        Bias = bias;
        Pass1Scores = pass1Scores;
        DenseWeights = denseWeights;
        FeatureHashes = featureHashes;
        SparseWeights = sparseWeights;
    }

    public int FindSparseRow(ulong hash) => Array.BinarySearch(FeatureHashes, hash);
}

/// <summary>
/// Loads Shared/resources/wsd_model.bin (JWSD v1, CC BY-SA 4.0) containing:
/// - Top 100k lemma PCA-128d embeddings (derived from Meta fastText cc.ja.300, CC BY-SA 3.0)
/// - Per-headword contextual Kanji Homograph models (debiased via dense/full-furigana EPUBs)
/// - Per-headword contextual Kana Homophone models (trained on masked unambiguous non-uk kanji)
/// - Long-tail JMDict-valid unigram base priors for Pass 1
/// </summary>
internal sealed class WsdModel
{
    private static readonly Lazy<WsdModel?> Instance =
        new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static bool Enabled = true;

    public static WsdModel? Current => Enabled ? Instance.Value : null;

    public readonly int EmbDim;
    public readonly float DefaultTau;
    public readonly FrozenDictionary<string, int> VocabToIndex;
    /// <summary>Contiguous float[VocabCount * EmbDim], widened once on load for zero-conversion SIMD TensorPrimitives.Dot.</summary>
    public readonly float[] Embeddings;
    public readonly FrozenDictionary<string, WsdHeadwordModel> KanjiModels;
    public readonly FrozenDictionary<string, WsdHeadwordModel> KanaModels;
    public readonly FrozenDictionary<string, (string Reading, int Score)[]> LongTailUnigrams;

    private WsdModel(
        int embDim,
        float defaultTau,
        FrozenDictionary<string, int> vocabToIndex,
        float[] embeddings,
        FrozenDictionary<string, WsdHeadwordModel> kanjiModels,
        FrozenDictionary<string, WsdHeadwordModel> kanaModels,
        FrozenDictionary<string, (string Reading, int Score)[]> longTailUnigrams)
    {
        EmbDim = embDim;
        DefaultTau = defaultTau;
        VocabToIndex = vocabToIndex;
        Embeddings = embeddings;
        KanjiModels = kanjiModels;
        KanaModels = kanaModels;
        LongTailUnigrams = longTailUnigrams;
    }

    public ReadOnlySpan<float> GetEmbeddingSpan(int vocabIndex) =>
        Embeddings.AsSpan(vocabIndex * EmbDim, EmbDim);

    internal static WsdModel? LoadFromPath(string path)
    {
        if (!File.Exists(path)) return null;
        var bytes = File.ReadAllBytes(path);
        return Parse(bytes);
    }

    private static WsdModel? Load()
    {
        var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "wsd_model.bin");
        if (!File.Exists(path))
        {
            path = Path.Combine("Shared", "resources", "wsd_model.bin");
            if (!File.Exists(path))
            {
                path = Path.Combine("..", "Shared", "resources", "wsd_model.bin");
                if (!File.Exists(path)) return null;
            }
        }

        return LoadFromPath(path);
    }

    private static WsdModel Parse(byte[] bytes)
    {
        ReadOnlySpan<byte> span = bytes;
        int pos = 0;

        if (span.Length < 32 || span[0] != (byte)'J' || span[1] != (byte)'W' || span[2] != (byte)'S' || span[3] != (byte)'D')
            throw new InvalidDataException("Invalid wsd_model.bin magic header.");
        pos += 4;

        ushort version = ReadUInt16(span, ref pos);
        if (version != 1)
            throw new InvalidDataException($"Unsupported wsd_model.bin version {version}.");

        int embDim = ReadUInt16(span, ref pos);
        int vocabCount = (int)ReadUInt32(span, ref pos);
        int kanjiCount = (int)ReadUInt32(span, ref pos);
        int kanaCount = (int)ReadUInt32(span, ref pos);
        int unigramCount = (int)ReadUInt32(span, ref pos);
        float defaultTau = ReadSingle(span, ref pos);
        _ = ReadSingle(span, ref pos); // dense_scale (pre-baked into weights)

        // Section 1: Vocab strings + Half[vocabCount * embDim]
        var vocabDict = new Dictionary<string, int>(vocabCount, StringComparer.Ordinal);
        for (int i = 0; i < vocabCount; i++)
        {
            string word = ReadUtf8String(span, ref pos);
            vocabDict[word] = i;
        }

        int totalEmbFloats = vocabCount * embDim;
        var embeddings = new float[totalEmbFloats];
        ReadHalfArrayAsFloats(span, ref pos, embeddings);

        // Section 2: Kanji Homograph Contextual Models
        var kanjiDict = ReadModelSection(span, ref pos, kanjiCount, embDim);

        // Section 3: Kana Homophone Contextual Models
        var kanaDict = ReadModelSection(span, ref pos, kanaCount, embDim);

        // Section 4: Long-tail Unigram Base Priors
        var unigramDict = new Dictionary<string, (string, int)[]>(unigramCount, StringComparer.Ordinal);
        for (int i = 0; i < unigramCount; i++)
        {
            string key = ReadUtf8String(span, ref pos);
            int nPairs = span[pos++];
            var pairs = new (string, int)[nPairs];
            for (int p = 0; p < nPairs; p++)
            {
                string rd = ReadUtf8String(span, ref pos);
                float sc = ReadSingle(span, ref pos);
                pairs[p] = (rd, (int)MathF.Round(sc));
            }
            unigramDict[key] = pairs;
        }

        return new WsdModel(
            embDim,
            defaultTau,
            vocabDict.ToFrozenDictionary(StringComparer.Ordinal),
            embeddings,
            kanjiDict.ToFrozenDictionary(StringComparer.Ordinal),
            kanaDict.ToFrozenDictionary(StringComparer.Ordinal),
            unigramDict.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static Dictionary<string, WsdHeadwordModel> ReadModelSection(
        ReadOnlySpan<byte> span, ref int pos, int count, int embDim)
    {
        var dict = new Dictionary<string, WsdHeadwordModel>(count, StringComparer.Ordinal);
        int densePerClass = embDim * 2;

        for (int m = 0; m < count; m++)
        {
            string key = ReadUtf8String(span, ref pos);
            int nCls = span[pos++];
            var classes = new string[nCls];
            for (int c = 0; c < nCls; c++)
                classes[c] = ReadUtf8String(span, ref pos);

            var bias = new float[nCls];
            ReadFloatArray(span, ref pos, bias);

            var pass1Raw = new float[nCls];
            ReadFloatArray(span, ref pos, pass1Raw);
            var pass1Scores = new int[nCls];
            for (int c = 0; c < nCls; c++)
                pass1Scores[c] = (int)MathF.Round(pass1Raw[c]);

            var denseWeights = new float[nCls * densePerClass];
            ReadHalfArrayAsFloats(span, ref pos, denseWeights);

            int numSparse = (int)ReadUInt32(span, ref pos);
            var featureHashes = new ulong[numSparse];
            var sparseWeights = new Half[numSparse * nCls];
            if (numSparse > 0)
            {
                ReadUInt64Array(span, ref pos, featureHashes);
                ReadHalfArray(span, ref pos, sparseWeights);
            }

            dict[key] = new WsdHeadwordModel(key, classes, bias, pass1Scores, denseWeights, featureHashes, sparseWeights);
        }

        return dict;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> span, ref int pos)
    {
        ushort val = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos, 2));
        pos += 2;
        return val;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> span, ref int pos)
    {
        uint val = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos, 4));
        pos += 4;
        return val;
    }

    private static float ReadSingle(ReadOnlySpan<byte> span, ref int pos)
    {
        float val = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(pos, 4));
        pos += 4;
        return val;
    }

    private static string ReadUtf8String(ReadOnlySpan<byte> span, ref int pos)
    {
        int len = ReadUInt16(span, ref pos);
        string s = Encoding.UTF8.GetString(span.Slice(pos, len));
        pos += len;
        return s;
    }

    private static void ReadFloatArray(ReadOnlySpan<byte> span, ref int pos, float[] dst)
    {
        int byteLen = dst.Length * 4;
        if (BitConverter.IsLittleEndian)
            MemoryMarshal.Cast<byte, float>(span.Slice(pos, byteLen)).CopyTo(dst);
        else
            for (int i = 0; i < dst.Length; i++)
                dst[i] = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(pos + i * 4, 4));
        pos += byteLen;
    }

    private static void ReadUInt64Array(ReadOnlySpan<byte> span, ref int pos, ulong[] dst)
    {
        int byteLen = dst.Length * 8;
        if (BitConverter.IsLittleEndian)
            MemoryMarshal.Cast<byte, ulong>(span.Slice(pos, byteLen)).CopyTo(dst);
        else
            for (int i = 0; i < dst.Length; i++)
                dst[i] = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(pos + i * 8, 8));
        pos += byteLen;
    }

    private static void ReadHalfArray(ReadOnlySpan<byte> span, ref int pos, Half[] dst)
    {
        int byteLen = dst.Length * 2;
        if (BitConverter.IsLittleEndian)
            MemoryMarshal.Cast<byte, Half>(span.Slice(pos, byteLen)).CopyTo(dst);
        else
            for (int i = 0; i < dst.Length; i++)
                dst[i] = BinaryPrimitives.ReadHalfLittleEndian(span.Slice(pos + i * 2, 2));
        pos += byteLen;
    }

    private static void ReadHalfArrayAsFloats(ReadOnlySpan<byte> span, ref int pos, float[] dst)
    {
        int byteLen = dst.Length * 2;
        if (BitConverter.IsLittleEndian)
        {
            var halves = MemoryMarshal.Cast<byte, Half>(span.Slice(pos, byteLen));
            for (int i = 0; i < halves.Length; i++)
                dst[i] = (float)halves[i];
        }
        else
        {
            for (int i = 0; i < dst.Length; i++)
                dst[i] = (float)BinaryPrimitives.ReadHalfLittleEndian(span.Slice(pos + i * 2, 2));
        }
        pos += byteLen;
    }
}

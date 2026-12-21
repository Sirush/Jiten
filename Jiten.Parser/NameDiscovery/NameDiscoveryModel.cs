using System.Globalization;
using System.Numerics.Tensors;
using System.Text.Json;
using Jiten.Core;

namespace Jiten.Parser.NameDiscovery;

public enum NameCandidateClass : int
{
    UnlistedKatakana = 0,
    KanjiRun = 1,
    KanaReadKatakana = 2,
    ExactKataCommon = 3,
}

/// <summary>Walks the trees exactly as LightGBM does, missing values included; --name-discovery-parity holds the two within 1e-6.</summary>
public sealed class NameDiscoveryModel
{
    private const string ResourceFileName = "name_discovery_model.json";

    private static readonly Lazy<NameDiscoveryModel?> DefaultInstance = new(() =>
    {
        var path = SharedResources.Resolve(ResourceFileName);
        if (path == null)
            return null;

        try
        {
            return Load(path);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Warning] Name discovery model could not be loaded from {path}: {ex.Message}");
            return null;
        }
    });

    /// <summary>Null when the file is absent or unreadable: every deck parse reads this, so a bad file must not fail them.</summary>
    public static NameDiscoveryModel? Default => DefaultInstance.Value;

    private const byte MissingNone = 0;
    private const byte MissingZero = 1;
    private const byte MissingNaN = 2;

    public static readonly string[] FeatureNames =
    [
        "candidate_class",
        "char_len",
        "is_exact_jmdict_kata",
        "is_jmdict_reading_only",
        "in_jmnedict_person",
        "in_jmnedict_unclass",
        "jmdict_log_rank",
        "has_pub_priority",
        "is_derog_sl",
        "is_uk",
        "hon_rate",
        "noble_hon_rate",
        "plural_tachi_rate",
        "voc_rate",
        "intro_naming_rate",
        "quote_speaker_rate",
        "strict_human_verb_rate",
        "strict_human_poss_rate",
        "naka_rate",
        "naka_person_rate",
        "obj_verb_noun_rate",
        "det_modifier_rate",
        "place_suffix_rate",
        "prev_bound_rate",
        "next_bound_rate",
        "doc_decile_spread",
        "doc_quote_rate",
        "min_piece_binding",
        "max_piece_binding",
        "sudachi_kept_whole_rate",
        "noun_pos_rate",
        "char_ngram_name_logodds",
        "min_piece_jmdict_log_rank",
        "wsd_ctx_logit",
        "wsd_human_sim",
        "wsd_nonhuman_sim",
        "franchise_df",
        "log_burst_ratio",
    ];

    private readonly int[] _treeRoots;
    private readonly int[] _feature;
    private readonly double[] _threshold;
    private readonly int[] _left;
    private readonly int[] _right;
    private readonly byte[] _missing;
    private readonly bool[] _defaultLeft;
    private readonly int[] _bitsOffset;
    private readonly int[] _bitsLength;
    private readonly ulong[] _categoryBits;
    private readonly double[] _leafValues;

    private readonly float[] _wsdLinearW;
    private readonly float _wsdLinearB;
    private readonly float[] _wsdPosCentroid;
    private readonly float[] _wsdNegCentroid;
    private readonly double[] _thresholds;

    private NameDiscoveryModel(
        Builder b,
        float[] wsdLinearW,
        float wsdLinearB,
        float[] wsdPosCentroid,
        float[] wsdNegCentroid,
        double[] thresholds)
    {
        _treeRoots = b.TreeRoots.ToArray();
        _feature = b.Feature.ToArray();
        _threshold = b.Threshold.ToArray();
        _left = b.Left.ToArray();
        _right = b.Right.ToArray();
        _missing = b.Missing.ToArray();
        _defaultLeft = b.DefaultLeft.ToArray();
        _bitsOffset = b.BitsOffset.ToArray();
        _bitsLength = b.BitsLength.ToArray();
        _categoryBits = b.CategoryBits.ToArray();
        _leafValues = b.LeafValues.ToArray();
        _wsdLinearW = wsdLinearW;
        _wsdLinearB = wsdLinearB;
        _wsdPosCentroid = wsdPosCentroid;
        _wsdNegCentroid = wsdNegCentroid;
        _thresholds = thresholds;
    }

    public double GetThreshold(NameCandidateClass cls) => _thresholds[(int)cls];

    public (float Logit, float HumanSim, float NonHumanSim) ProjectWsdContext(ReadOnlySpan<float> ctxVec)
    {
        if (ctxVec.Length != _wsdLinearW.Length || ctxVec.Length == 0)
            return (0f, 0f, 0f);

        float logit = TensorPrimitives.Dot(ctxVec, _wsdLinearW) + _wsdLinearB;
        float hSim = TensorPrimitives.Dot(ctxVec, _wsdPosCentroid);
        float nSim = TensorPrimitives.Dot(ctxVec, _wsdNegCentroid);
        return (logit, hSim, nSim);
    }

    public double Predict(ReadOnlySpan<double> features)
    {
        double sum = 0;
        for (int t = 0; t < _treeRoots.Length; t++)
        {
            int current = _treeRoots[t];
            while (current >= 0)
            {
                current = _bitsLength[current] != 0
                    ? CategoricalDecision(current, features[_feature[current]])
                    : NumericalDecision(current, features[_feature[current]]);
            }
            sum += _leafValues[~current];
        }
        return 1.0 / (1.0 + Math.Exp(-sum));
    }

    public bool IsPredictedName(NameCandidateClass cls, ReadOnlySpan<double> features, out double probability)
    {
        probability = Predict(features);
        return probability >= GetThreshold(cls);
    }

    private int NumericalDecision(int node, double value)
    {
        byte missing = _missing[node];
        if (missing != MissingNaN && double.IsNaN(value))
            value = 0;

        if ((missing == MissingZero && Math.Abs(value) <= 1e-35) || (missing == MissingNaN && double.IsNaN(value)))
            return _defaultLeft[node] ? _left[node] : _right[node];

        return value <= _threshold[node] ? _left[node] : _right[node];
    }

    private int CategoricalDecision(int node, double value)
    {
        int category;
        if (double.IsNaN(value))
        {
            if (_missing[node] == MissingNaN)
                return _right[node];
            category = 0;
        }
        else
        {
            category = (int)value;
            if (category < 0)
                return _right[node];
        }

        int word = category / 64;
        return word < _bitsLength[node] && (_categoryBits[_bitsOffset[node] + word] & (1UL << (category % 64))) != 0
            ? _left[node]
            : _right[node];
    }

    public static NameDiscoveryModel Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;

        var features = root.GetProperty("features").EnumerateArray().Select(e => e.GetString()!).ToArray();
        if (!features.SequenceEqual(FeatureNames))
            throw new InvalidDataException($"Model features [{string.Join(",", features)}] do not match NameDiscoveryModel.FeatureNames.");

        var wsdW = ReadFloatArray(root.GetProperty("wsd_linear_w"));
        var wsdB = root.GetProperty("wsd_linear_b").GetSingle();
        var wsdPos = ReadFloatArray(root.GetProperty("wsd_pos_centroid"));
        var wsdNeg = ReadFloatArray(root.GetProperty("wsd_neg_centroid"));

        var thresholds = new double[4] { 0.70, 0.75, 0.80, 0.90 };
        if (root.TryGetProperty("thresholds", out var thEl))
        {
            for (int c = 0; c < 4; c++)
                if (thEl.TryGetProperty(c.ToString(CultureInfo.InvariantCulture), out var v))
                    thresholds[c] = v.GetDouble();
        }

        var builder = new Builder();
        var treesEl = root.TryGetProperty("lgbm_dump", out var dumpEl)
            ? dumpEl.GetProperty("tree_info")
            : root.GetProperty("trees");

        foreach (var tree in treesEl.EnumerateArray())
            builder.TreeRoots.Add(builder.Add(tree.GetProperty("tree_structure")));

        return new NameDiscoveryModel(builder, wsdW, wsdB, wsdPos, wsdNeg, thresholds);
    }

    private static float[] ReadFloatArray(JsonElement el) =>
        el.EnumerateArray().Select(e => e.GetSingle()).ToArray();

    private sealed class Builder
    {
        public readonly List<int> TreeRoots = [];
        public readonly List<int> Feature = [];
        public readonly List<double> Threshold = [];
        public readonly List<int> Left = [];
        public readonly List<int> Right = [];
        public readonly List<byte> Missing = [];
        public readonly List<bool> DefaultLeft = [];
        public readonly List<int> BitsOffset = [];
        public readonly List<int> BitsLength = [];
        public readonly List<ulong> CategoryBits = [];
        public readonly List<double> LeafValues = [];

        public int Add(JsonElement element)
        {
            if (element.TryGetProperty("leaf_value", out var leafValue))
            {
                LeafValues.Add(leafValue.GetDouble());
                return ~(LeafValues.Count - 1);
            }

            int index = Feature.Count;
            Feature.Add(element.GetProperty("split_feature").GetInt32());
            DefaultLeft.Add(element.GetProperty("default_left").GetBoolean());
            Missing.Add(element.GetProperty("missing_type").GetString() switch
            {
                "Zero" => MissingZero,
                "NaN" => MissingNaN,
                _ => MissingNone
            });

            var thresholdElement = element.GetProperty("threshold");
            if (element.GetProperty("decision_type").GetString() == "==")
            {
                var categories = thresholdElement.GetString()!.Split("||").Select(c => int.Parse(c, CultureInfo.InvariantCulture)).ToArray();
                var bits = new ulong[categories.Max() / 64 + 1];
                foreach (var c in categories)
                    bits[c / 64] |= 1UL << (c % 64);

                BitsOffset.Add(CategoryBits.Count);
                BitsLength.Add(bits.Length);
                CategoryBits.AddRange(bits);
                Threshold.Add(0);
            }
            else
            {
                BitsOffset.Add(0);
                BitsLength.Add(0);
                Threshold.Add(thresholdElement.GetDouble());
            }

            Left.Add(0);
            Right.Add(0);
            Left[index] = Add(element.GetProperty("left_child"));
            Right[index] = Add(element.GetProperty("right_child"));
            return index;
        }
    }
}

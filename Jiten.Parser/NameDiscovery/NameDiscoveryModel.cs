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

    private readonly LightGbmForest _forest;

    private readonly float[] _wsdLinearW;
    private readonly float _wsdLinearB;
    private readonly float[] _wsdPosCentroid;
    private readonly float[] _wsdNegCentroid;
    private readonly double[] _thresholds;

    private NameDiscoveryModel(
        LightGbmForest forest,
        float[] wsdLinearW,
        float wsdLinearB,
        float[] wsdPosCentroid,
        float[] wsdNegCentroid,
        double[] thresholds)
    {
        _forest = forest;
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

    public double Predict(ReadOnlySpan<double> features) => _forest.Predict(features);

    public bool IsPredictedName(NameCandidateClass cls, ReadOnlySpan<double> features, out double probability)
    {
        probability = Predict(features);
        return probability >= GetThreshold(cls);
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

        var treesEl = root.TryGetProperty("lgbm_dump", out var dumpEl)
            ? dumpEl.GetProperty("tree_info")
            : root.GetProperty("trees");

        return new NameDiscoveryModel(LightGbmForest.Load(treesEl), wsdW, wsdB, wsdPos, wsdNeg, thresholds);
    }

    private static float[] ReadFloatArray(JsonElement el) =>
        el.EnumerateArray().Select(e => e.GetSingle()).ToArray();
}

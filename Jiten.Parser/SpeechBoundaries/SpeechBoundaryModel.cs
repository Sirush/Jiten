using System.Text.Json;

namespace Jiten.Parser.SpeechBoundaries;

/// <summary>Evaluates the LightGBM tree dump written by scripts/speech_boundaries/train.py; decision rules mirror LightGBM's own so scores match its predict().</summary>
public sealed class SpeechBoundaryModel
{
    private readonly LightGbmForest _forest;
    private readonly Dictionary<string, int>[] _vocab;
    private readonly int _featureCount;

    private SpeechBoundaryModel(LightGbmForest forest, Dictionary<string, int>[] vocab, int featureCount)
    {
        _forest = forest;
        _vocab = vocab;
        _featureCount = featureCount;
    }

    private static readonly Lazy<SpeechBoundaryModel> DefaultModel = new(() => Load(ResolveResourcePath("speech_boundary_model.json")));

    private static readonly Lazy<SpeechBoundaryModel> YouTubeModel = new(() => Load(ResolveResourcePath("speech_boundary_model_youtube.json")));

    /// <summary>The anime/drama/movie model shipped in Shared/resources, loaded on first use.</summary>
    public static SpeechBoundaryModel Default => DefaultModel.Value;

    /// <summary>Trained only on YouTube videos with their punctuation stripped; the anime model cuts nearly every YouTube line break.</summary>
    public static SpeechBoundaryModel YouTube => YouTubeModel.Value;

    private static string ResolveResourcePath(string fileName)
    {
        string[] candidates =
        [
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", fileName),
            Path.Combine("Shared", "resources", fileName),
            Path.Combine("..", "Shared", "resources", fileName)
        ];

        return candidates.FirstOrDefault(File.Exists)
               ?? throw new FileNotFoundException($"{fileName} not found in the resources folder", fileName);
    }

    public static SpeechBoundaryModel Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;

        var features = root.GetProperty("features").EnumerateArray().Select(e => e.GetString()!).ToArray();
        var expected = LineBreakFeatureExtractor.CategoricalNames.Concat(LineBreakFeatureExtractor.NumericNames).ToArray();
        if (!features.SequenceEqual(expected))
            throw new InvalidDataException($"Model features [{string.Join(",", features)}] do not match the extractor's [{string.Join(",", expected)}]");

        var vocabRoot = root.GetProperty("vocab");
        var vocab = LineBreakFeatureExtractor.CategoricalNames
            .Select(name => vocabRoot.GetProperty(name).EnumerateArray()
                                     .Select((e, i) => (Value: e.GetString()!, Index: i))
                                     .ToDictionary(p => p.Value, p => p.Index, StringComparer.Ordinal))
            .ToArray();

        return new SpeechBoundaryModel(LightGbmForest.Load(root.GetProperty("trees")), vocab, features.Length);
    }

    /// <summary>Unknown categories become NaN, which is what LightGBM does with the -1 the trainer feeds it.</summary>
    public double[] Encode(LineBreakFeatureExtractor.LineBreak lineBreak)
    {
        var values = new double[_featureCount];
        for (int i = 0; i < lineBreak.Categorical.Length; i++)
            values[i] = _vocab[i].TryGetValue(lineBreak.Categorical[i], out var code) ? code : double.NaN;

        for (int i = 0; i < lineBreak.Numeric.Length; i++)
            values[lineBreak.Categorical.Length + i] = lineBreak.Numeric[i];

        return values;
    }

    /// <summary>Probability that the break ends a sentence.</summary>
    public double Predict(LineBreakFeatureExtractor.LineBreak lineBreak) => PredictEncoded(Encode(lineBreak));

    public double PredictEncoded(ReadOnlySpan<double> features) => _forest.Predict(features);
}

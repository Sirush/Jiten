using System.Collections.Frozen;
using System.Text.Json;
using Jiten.Core;

namespace Jiten.Parser.NameDiscovery;

/// <summary>Character n-gram log-odds of a span being a JMnedict name rather than a JMdict word.</summary>
public sealed class NamePhonotactics
{
    private const string ResourceFileName = "name_phonotactics.json";

    public static NamePhonotactics Empty { get; } = new(
        FrozenDictionary<string, float>.Empty,
        FrozenDictionary<string, float>.Empty);

    private static readonly Lazy<NamePhonotactics> DefaultInstance = new(() =>
    {
        var path = SharedResources.Resolve(ResourceFileName);
        if (path == null)
            return Empty;

        try
        {
            return Load(path);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Warning] Name phonotactics could not be loaded from {path}: {ex.Message}");
            return Empty;
        }
    });

    public static NamePhonotactics Default => DefaultInstance.Value;

    private readonly FrozenDictionary<string, float> _kata;
    private readonly FrozenDictionary<string, float> _kanji;

    private NamePhonotactics(FrozenDictionary<string, float> kata, FrozenDictionary<string, float> kanji)
    {
        _kata = kata;
        _kanji = kanji;
    }

    public static NamePhonotactics Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;

        var kata = new Dictionary<string, float>(StringComparer.Ordinal);
        if (root.TryGetProperty("kata", out var kataEl))
            foreach (var prop in kataEl.EnumerateObject())
                kata[prop.Name] = prop.Value.GetSingle();

        var kanji = new Dictionary<string, float>(StringComparer.Ordinal);
        if (root.TryGetProperty("kanji", out var kanjiEl))
            foreach (var prop in kanjiEl.EnumerateObject())
                kanji[prop.Name] = prop.Value.GetSingle();

        return new NamePhonotactics(
            kata.ToFrozenDictionary(StringComparer.Ordinal),
            kanji.ToFrozenDictionary(StringComparer.Ordinal));
    }

    public float ScoreKatakana(string span) => Score(span, _kata, minOrder: 2, maxOrder: 3);

    public float ScoreKanji(string span) => Score(span, _kanji, minOrder: 1, maxOrder: 2);

    private static float Score(string span, FrozenDictionary<string, float> table, int minOrder, int maxOrder)
    {
        if (table.Count == 0 || span.Length == 0)
            return 0f;

        var padded = "^" + span + "$";
        var alt = table.GetAlternateLookup<ReadOnlySpan<char>>();
        var paddedSpan = padded.AsSpan();
        float total = 0f;
        int terms = 0;

        for (int n = minOrder; n <= maxOrder; n++)
        {
            for (int i = 0; i <= paddedSpan.Length - n; i++)
            {
                if (alt.TryGetValue(paddedSpan.Slice(i, n), out var val))
                    total += val;
                terms++;
            }
        }

        return terms > 0 ? total / terms : 0f;
    }
}

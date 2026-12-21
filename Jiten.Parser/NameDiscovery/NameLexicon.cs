using System.Collections.Frozen;
using Jiten.Core;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Parser.NameDiscovery;

public readonly record struct KataLexInfo(
    int MinRank,
    bool HasPubPriority,
    bool IsDerogOrSlang,
    bool IsUk,
    bool IsPronoun,
    bool IsExcludedPos);

/// <summary>Keyed by spelling, never by WordId, so a dictionary sync cannot leave it pointing at renumbered entries.</summary>
public sealed class NameLexicon
{
    private static readonly string[] PubPriorityPrefixes = ["ichi", "news", "gai", "spec", "nf"];

    private static readonly HashSet<string> PersonNamePos = new(StringComparer.Ordinal)
    {
        "name-fem", "name-masc", "given", "surname", "person", "char", "fict", "myth", "dei"
    };

    private static readonly HashSet<string> NameOnlyPos = new(StringComparer.Ordinal)
    {
        "name", "unclass", "name-fem", "name-masc", "given", "surname", "person", "place",
        "organization", "company", "product", "work", "station", "char", "fict", "myth", "dei",
        "serv", "ev", "group", "obj", "creat", "doc", "ship", "leg"
    };

    private static readonly HashSet<string> DerogOrSlangPos = new(StringComparer.Ordinal)
    {
        "derog", "sl", "col", "vulg", "net-sl", "m-sl", "fam"
    };

    private static readonly HashSet<string> ExcludedNonNamePos = new(StringComparer.Ordinal)
    {
        "pn", "int", "on-mim", "prt", "conj", "aux", "aux-v", "aux-adj", "cop", "ctr"
    };

    public FrozenDictionary<string, KataLexInfo> ExactKatakana { get; }
    public FrozenDictionary<string, KataLexInfo> ReadingKatakana { get; }
    public FrozenDictionary<string, int> JmDictKanji { get; }
    public FrozenSet<string> JmnPersonSpans { get; }
    public FrozenSet<string> JmnUnclassSpans { get; }

    public NameLexicon(
        FrozenDictionary<string, KataLexInfo> exactKatakana,
        FrozenDictionary<string, KataLexInfo> readingKatakana,
        FrozenDictionary<string, int> jmDictKanji,
        FrozenSet<string> jmnPersonSpans,
        FrozenSet<string> jmnUnclassSpans)
    {
        ExactKatakana = exactKatakana;
        ReadingKatakana = readingKatakana;
        JmDictKanji = jmDictKanji;
        JmnPersonSpans = jmnPersonSpans;
        JmnUnclassSpans = jmnUnclassSpans;
    }

    public static async Task<NameLexicon> LoadFromDbAsync(IDbContextFactory<JitenDbContext> contextFactory, CancellationToken ct = default)
    {
        await using var ctx = await contextFactory.CreateDbContextAsync(ct);

        var freqMap = await ctx.JmDictWordFrequencies
            .AsNoTracking()
            .ToDictionaryAsync(f => f.WordId, f => f.FrequencyRank, ct);

        var wordMeta = await ctx.JMDictWords
            .AsNoTracking()
            .Select(w => new { w.WordId, w.PartsOfSpeech, w.Priorities })
            .ToDictionaryAsync(w => w.WordId, ct);

        var forms = await ctx.WordForms
            .AsNoTracking()
            .Select(f => new { f.WordId, f.Text, f.Priorities })
            .ToListAsync(ct);

        var exactKata = new Dictionary<string, KataLexInfo>(60_000, StringComparer.Ordinal);
        var readKata = new Dictionary<string, KataLexInfo>(160_000, StringComparer.Ordinal);
        var jmKanji = new Dictionary<string, int>(130_000, StringComparer.Ordinal);
        var jmnPerson = new HashSet<string>(350_000, StringComparer.Ordinal);
        var jmnUnclass = new HashSet<string>(150_000, StringComparer.Ordinal);

        foreach (var form in forms)
        {
            if (string.IsNullOrEmpty(form.Text) || !wordMeta.TryGetValue(form.WordId, out var wm))
                continue;

            var posList = wm.PartsOfSpeech;
            bool isNameEntry = (form.WordId >= 5_000_000 && form.WordId < 8_000_000)
                               || (posList.Count > 0 && posList.All(p => NameOnlyPos.Contains(p)));

            string kata = ToKatakana(form.Text);

            if (isNameEntry)
            {
                bool isPerson = posList.Any(p => PersonNamePos.Contains(p));
                bool isUnclass = posList.Contains("unclass");
                if (isPerson)
                {
                    jmnPerson.Add(form.Text);
                    if (kata != form.Text && IsPureKatakana(kata))
                        jmnPerson.Add(kata);
                }
                else if (isUnclass)
                {
                    jmnUnclass.Add(form.Text);
                    if (kata != form.Text && IsPureKatakana(kata))
                        jmnUnclass.Add(kata);
                }
                continue;
            }

            int rank = freqMap.TryGetValue(form.WordId, out var r) && r > 0 ? r : 999_999;

            if (form.Text.Length is >= 2 and <= 8 && IsAllKanji(form.Text))
            {
                if (!jmKanji.TryGetValue(form.Text, out var prevR) || rank < prevR)
                    jmKanji[form.Text] = rank;
            }

            if (kata.Length is < 2 or > 14 || !IsPureKatakana(kata))
                continue;

            bool hasPub = HasPubPriority(form.Priorities) || HasPubPriority(wm.Priorities);
            bool isDerog = posList.Any(p => DerogOrSlangPos.Contains(p));
            bool isUk = posList.Contains("uk");
            bool isPn = posList.Contains("pn");
            bool hasNoun = posList.Contains("n");
            bool isExcl = (posList.Count > 0 && posList.All(p => ExcludedNonNamePos.Contains(p)))
                          || (!hasNoun && (posList.Contains("on-mim") || posList.Contains("int")));

            var target = form.Text == kata ? exactKata : readKata;
            if (!target.TryGetValue(kata, out var prev))
            {
                target[kata] = new KataLexInfo(rank, hasPub, isDerog, isUk, isPn, isExcl);
            }
            else
            {
                target[kata] = new KataLexInfo(
                    Math.Min(prev.MinRank, rank),
                    prev.HasPubPriority || hasPub,
                    prev.IsDerogOrSlang || isDerog,
                    prev.IsUk || isUk,
                    prev.IsPronoun || isPn,
                    prev.IsExcludedPos && isExcl);
            }
        }

        return new NameLexicon(
            exactKata.ToFrozenDictionary(StringComparer.Ordinal),
            readKata.ToFrozenDictionary(StringComparer.Ordinal),
            jmKanji.ToFrozenDictionary(StringComparer.Ordinal),
            jmnPerson.ToFrozenSet(StringComparer.Ordinal),
            jmnUnclass.ToFrozenSet(StringComparer.Ordinal));
    }

    private static bool HasPubPriority(List<string>? prios)
    {
        if (prios is not { Count: > 0 }) return false;
        foreach (var p in prios)
            foreach (var pref in PubPriorityPrefixes)
                if (p.StartsWith(pref, StringComparison.Ordinal))
                    return true;
        return false;
    }

    public static string ToKatakana(string s)
    {
        bool needsChange = false;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'ぁ' and <= 'ゖ')
            {
                needsChange = true;
                break;
            }
        }

        if (!needsChange) return s;

        return string.Create(s.Length, s, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                span[i] = c is >= 'ぁ' and <= 'ゖ' ? (char)(c + 0x60) : c;
            }
        });
    }

    public static bool IsPureKatakana(ReadOnlySpan<char> s)
    {
        if (s.Length == 0) return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!((c >= 'ァ' && c <= 'ヴ') || c == 'ー'))
                return false;
        }
        return true;
    }

    public static bool IsAllKanji(ReadOnlySpan<char> s)
    {
        if (s.Length == 0) return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!JapaneseTextHelper.IsKanji(c) && c != '々')
                return false;
        }
        return true;
    }
}

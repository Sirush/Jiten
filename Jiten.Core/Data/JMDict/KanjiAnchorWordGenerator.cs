using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CsvHelper;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Core.Data.JMDict;

public static class KanjiAnchorWordGenerator
{
    public record Candidate(string KanjiCharacter, string Reading, int WordId, short ReadingIndex, string Text, int FrequencyRank,
                            IReadOnlyCollection<string> PartsOfSpeech, IReadOnlyCollection<string> FirstSensePartsOfSpeech);

    private const int UnrankedFrequency = 500_000;
    private const int CommonWordRank = 5_000;
    private const int RareWordRank = 30_000;

    private static readonly HashSet<string> NameTypes =
    [
        "place", "surname", "name-fem", "name-masc", "person", "given", "station", "organization", "company", "work", "product", "unclass",
        "char", "creat", "dei", "doc", "ev", "fict", "group", "leg", "myth", "obj", "oth", "relig", "serv", "ship"
    ];

    private static readonly HashSet<string> TeachingPartsOfSpeech = ["n", "pn", "adj-i", "adj-na", "adv", "vs", "vt", "vi"];
    private static readonly HashSet<string> AffixPartsOfSpeech = ["suf", "pref", "ctr"];

    /// <summary>Lower is better. Each point is worth a doubling of the frequency rank.</summary>
    public static double Cost(Candidate candidate, Kanji kanji)
    {
        var cost = Math.Log2(candidate.FrequencyRank > 0 ? candidate.FrequencyRank : UnrankedFrequency);

        var isKun = IsKunReading(kanji, candidate.Reading);
        if (isKun)
            cost -= 1;
        if (candidate.PartsOfSpeech.Any(p => TeachingPartsOfSpeech.Contains(p) || p.StartsWith("v1", StringComparison.Ordinal) ||
                                             p.StartsWith("v5", StringComparison.Ordinal)))
            cost -= 1;

        var kanjiCount = candidate.Text.EnumerateRunes().Count(r => IsKanjiLike(r.Value));
        if (kanjiCount > 1)
            return cost + (kanjiCount == 2 ? 1 : 2);

        if (!candidate.Text.StartsWith(candidate.KanjiCharacter, StringComparison.Ordinal))
            return cost;

        if (IsAffix(candidate))
            return cost + 2;

        if (!isKun && !IsOnReading(kanji, candidate.Reading))
            return cost + 1;

        var standaloneBonus = (isKun ? 3 : 1) + (candidate.Text == candidate.KanjiCharacter ? 0.5 : 0);
        return cost - standaloneBonus * Commonness(candidate.FrequencyRank);
    }

    /// <summary>1 for a word inside the top 5,000, fading to 0 at rank 30,000: a rare standalone word is a poor teacher.</summary>
    private static double Commonness(int frequencyRank)
    {
        if (frequencyRank <= 0)
            return 0;

        var fade = (Math.Log2(RareWordRank) - Math.Log2(frequencyRank)) / (Math.Log2(RareWordRank) - Math.Log2(CommonWordRank));
        return Math.Clamp(fade, 0, 1);
    }

    /// <summary>的, 個, 化: frequent only because they attach to other words.</summary>
    private static bool IsAffix(Candidate candidate) =>
        candidate.FirstSensePartsOfSpeech.Any(AffixPartsOfSpeech.Contains) && !candidate.FirstSensePartsOfSpeech.Contains("n");

    public static Candidate? Pick(Kanji kanji, IEnumerable<Candidate> candidates) =>
        candidates.Where(c => !c.PartsOfSpeech.Any(NameTypes.Contains) && c.Text.EnumerateRunes().All(r => IsJapanese(r.Value)))
                  .OrderBy(c => Cost(c, kanji))
                  .ThenBy(c => c.WordId)
                  .ThenBy(c => c.ReadingIndex)
                  .FirstOrDefault();

    private static bool IsKunReading(Kanji kanji, string reading) =>
        kanji.KunReadings.Any(k => k.Trim('-').Split('.')[0] == reading);

    /// <summary>Neither this nor the kun check holds for a borrowed reading such as 漢 read おとこ.</summary>
    private static bool IsOnReading(Kanji kanji, string reading) =>
        kanji.OnReadings.Any(on => string.Concat(on.Trim('-').Select(c => c is >= 'ァ' and <= 'ヶ' ? (char)(c - 0x60) : c)) == reading);

    private static bool IsJapanese(int codePoint) => codePoint is >= 0x3041 and <= 0x30FF || IsKanjiLike(codePoint);

    private static bool IsKanjiLike(int codePoint) =>
        codePoint is 0x3005 or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x3FFFF;

    private static async Task WriteReviewCandidates(
        JitenDbContext context, string path,
        List<(Kanji Kanji, Candidate Pick, List<Candidate> Candidates, Dictionary<(int, short), string> Readings)> review)
    {
        var meanings = new Dictionary<int, List<string>>();
        foreach (var chunk in review.SelectMany(r => r.Candidates).Select(c => c.WordId).Distinct().Chunk(5000))
        {
            var senses = await context.Definitions.AsNoTracking()
                                      .Where(d => chunk.Contains(d.WordId))
                                      .OrderBy(d => d.SenseIndex)
                                      .ThenBy(d => d.DefinitionId)
                                      .Select(d => new { d.WordId, d.EnglishMeanings })
                                      .ToListAsync();
            foreach (var sense in senses)
            {
                if (!meanings.TryGetValue(sense.WordId, out var list))
                    meanings[sense.WordId] = list = [];
                if (list.Count < 4)
                    list.AddRange(sense.EnglishMeanings.Take(4 - list.Count));
            }
        }

        var entries = review.Select(r => new ReviewEntry(
                                        r.Kanji.Character, r.Kanji.Grade, r.Kanji.JlptLevel, r.Kanji.OnReadings, r.Kanji.KunReadings,
                                        r.Kanji.Meanings, $"{r.Pick.WordId}/{r.Pick.ReadingIndex}",
                                        r.Candidates.Select(c => new ReviewCandidate(
                                                                c.WordId, c.ReadingIndex, c.Text, r.Readings[(c.WordId, c.ReadingIndex)],
                                                                c.FrequencyRank, Math.Round(Cost(c, r.Kanji), 2), c.PartsOfSpeech,
                                                                meanings.GetValueOrDefault(c.WordId) ?? []))
                                         .ToList()))
                            .ToList();

        var options = new JsonSerializerOptions
                      { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(entries, options));
        Console.WriteLine($"Wrote review candidates for {entries.Count} kanji to {path}.");
    }

    /// <summary>Ranks come from a published frequency list (Word, Form, Rank), so the picks do not depend on the local database.</summary>
    public static Dictionary<(string Word, string Reading), int> ReadFrequencyList(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8);
        using var csv = new CsvReader(reader, CultureInfo.InvariantCulture);

        var ranks = new Dictionary<(string, string), int>();
        csv.Read();
        csv.ReadHeader();
        while (csv.Read())
            ranks.TryAdd((csv.GetField("Word")!, csv.GetField("Form")!), csv.GetField<int>("Rank"));

        return ranks;
    }

    public record ReviewCandidate(int WordId, short ReadingIndex, string Text, string Reading, int FrequencyRank, double Cost,
                                  IReadOnlyCollection<string> PartsOfSpeech, List<string> Meanings);

    public record ReviewEntry(string Kanji, short? Grade, short? JlptLevel, List<string> OnReadings, List<string> KunReadings,
                              List<string> Meanings, string Pick, List<ReviewCandidate> Candidates);

    private const int ReviewCandidatesByCost = 6;
    private const int ReviewCandidatesByFrequency = 4;

    /// <param name="candidatesPath">When set, also dumps each kanji's leading candidates as JSON for a review pass.</param>
    public static async Task<int> Run(IDbContextFactory<JitenDbContext> contextFactory, string frequencyListPath, string? outputPath = null,
                                      string? candidatesPath = null)
    {
        outputPath ??= KanjiAnchorWordFile.RepositoryPath;
        var ranks = ReadFrequencyList(frequencyListPath);
        Console.WriteLine($"Read {ranks.Count} ranked forms from {frequencyListPath}.");

        await using var context = await contextFactory.CreateDbContextAsync();
        var kanji = await context.Kanjis.AsNoTracking().ToDictionaryAsync(k => k.Character);

        var curated = File.Exists(outputPath)
            ? KanjiAnchorWordFile.Read(outputPath).Where(r => r.Source != KanjiAnchorWordSource.Auto).ToList()
            : [];
        var curatedKanji = curated.Select(r => r.Kanji).ToHashSet();

        Console.WriteLine("Loading candidate words...");
        var rows = await (from krw in context.KanjiReadingWords.AsNoTracking()
                          join form in context.WordForms.AsNoTracking()
                              on new { krw.WordId, krw.ReadingIndex } equals new { form.WordId, form.ReadingIndex }
                          join word in context.JMDictWords.AsNoTracking() on krw.WordId equals word.WordId
                          where form.FormType == JmDictFormType.KanjiForm && form.IsActiveInLatestSource && !form.IsObsolete &&
                                !form.IsSearchOnly && krw.ReadingIndex <= byte.MaxValue
                          select new
                                 {
                                     krw.KanjiCharacter,
                                     krw.Reading,
                                     krw.WordId,
                                     krw.ReadingIndex,
                                     form.Text,
                                     word.PartsOfSpeech,
                                     MainReading = context.WordForms
                                                          .Where(kana => kana.WordId == krw.WordId && kana.FormType == JmDictFormType.KanaForm)
                                                          .OrderBy(kana => kana.ReadingIndex)
                                                          .Select(kana => kana.Text)
                                                          .FirstOrDefault()
                                 }).ToListAsync();

        var singleKanjiWordIds = rows.Where(r => r.Text.EnumerateRunes().Count(rune => IsKanjiLike(rune.Value)) == 1)
                                     .Select(r => r.WordId)
                                     .Distinct()
                                     .ToList();
        var firstSenses = new Dictionary<int, List<string>>();
        foreach (var chunk in singleKanjiWordIds.Chunk(5000))
        {
            var senses = await context.Definitions.AsNoTracking()
                                      .Where(d => chunk.Contains(d.WordId))
                                      .OrderBy(d => d.SenseIndex)
                                      .ThenBy(d => d.DefinitionId)
                                      .Select(d => new { d.WordId, d.PartsOfSpeech })
                                      .ToListAsync();
            foreach (var sense in senses)
                firstSenses.TryAdd(sense.WordId, sense.PartsOfSpeech);
        }

        var picked = new List<KanjiAnchorWordFile.Row>(curated);
        var review = new List<(Kanji Kanji, Candidate Pick, List<Candidate> Candidates, Dictionary<(int, short), string> Readings)>();
        foreach (var group in rows.GroupBy(r => r.KanjiCharacter))
        {
            if (curatedKanji.Contains(group.Key) || !kanji.TryGetValue(group.Key, out var k))
                continue;

            var mainReadings = group.GroupBy(r => (r.WordId, r.ReadingIndex)).ToDictionary(g => g.Key, g => g.First().MainReading ?? "");
            var candidates = group.Select(r => new Candidate(r.KanjiCharacter, r.Reading, r.WordId, r.ReadingIndex, r.Text,
                                                             ranks.GetValueOrDefault((r.Text, r.MainReading ?? "")), r.PartsOfSpeech,
                                                             firstSenses.GetValueOrDefault(r.WordId) ?? []))
                                  .ToList();
            var pick = Pick(k, candidates);
            if (pick == null)
                continue;

            if (candidatesPath != null)
            {
                var eligible = candidates.Where(c => Pick(k, [c]) != null).DistinctBy(c => (c.WordId, c.ReadingIndex)).ToList();
                var leading = eligible.OrderBy(c => Cost(c, k)).Take(ReviewCandidatesByCost)
                                      .Concat(eligible.Where(c => c.FrequencyRank > 0).OrderBy(c => c.FrequencyRank).Take(ReviewCandidatesByFrequency))
                                      .DistinctBy(c => (c.WordId, c.ReadingIndex))
                                      .ToList();
                review.Add((k, pick, leading, mainReadings));
            }

            picked.Add(new KanjiAnchorWordFile.Row(pick.KanjiCharacter, pick.WordId, (byte)pick.ReadingIndex, pick.Text,
                                                   mainReadings[(pick.WordId, pick.ReadingIndex)], KanjiAnchorWordSource.Auto, null));
        }

        if (candidatesPath != null)
            await WriteReviewCandidates(context, candidatesPath, review);

        KanjiAnchorWordFile.Write(outputPath, picked);
        Console.WriteLine($"Wrote {picked.Count} anchor words to {outputPath}; kept {curated.Count} curated or reviewed.");

        await KanjiAnchorWordFile.Import(contextFactory, outputPath);
        return picked.Count;
    }
}

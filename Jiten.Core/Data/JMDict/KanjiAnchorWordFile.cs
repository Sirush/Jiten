using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Core.Data.JMDict;

/// <summary>The anchor word list as a checked-in CSV: the file is the source of truth, the table a loaded copy.</summary>
public static class KanjiAnchorWordFile
{
    public const string FileName = "kanji_anchor_words.csv";

    public record Row(string Kanji, int WordId, byte ReadingIndex, string Word, string Reading, KanjiAnchorWordSource Source, string? Notes);

    public record FormKey(int WordId, short ReadingIndex, string Text);

    public record Resolution(List<KanjiAnchorWord> Anchors, List<string> Warnings);

    public static string RepositoryPath => Path.Combine("Shared", "resources", FileName);

    public static string? ResolvePath() =>
        new[] { Path.Combine(AppContext.BaseDirectory, "resources", FileName), RepositoryPath, Path.Combine("..", RepositoryPath) }
            .FirstOrDefault(File.Exists);

    public static List<Row> Read(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8);
        using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture) { MissingFieldFound = null });

        var rows = new List<Row>();
        csv.Read();
        csv.ReadHeader();
        while (csv.Read())
        {
            var source = Enum.TryParse<KanjiAnchorWordSource>(csv.GetField("Source"), ignoreCase: true, out var parsed)
                ? parsed
                : KanjiAnchorWordSource.Auto;
            var notes = csv.GetField("Notes");
            rows.Add(new Row(csv.GetField("Kanji")!, csv.GetField<int>("WordId"), csv.GetField<byte>("ReadingIndex"), csv.GetField("Word")!,
                             csv.GetField("Reading") ?? "", source, string.IsNullOrEmpty(notes) ? null : notes));
        }

        return rows;
    }

    public static void Write(string path, IEnumerable<Row> rows)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };
        using var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { NewLine = "\n" });

        foreach (var header in new[] { "Kanji", "WordId", "ReadingIndex", "Word", "Reading", "Source", "Notes" })
            csv.WriteField(header);
        csv.NextRecord();

        foreach (var row in rows.OrderBy(r => r.Kanji, StringComparer.Ordinal))
        {
            csv.WriteField(row.Kanji);
            csv.WriteField(row.WordId);
            csv.WriteField(row.ReadingIndex);
            csv.WriteField(row.Word);
            csv.WriteField(row.Reading);
            csv.WriteField(row.Source.ToString().ToLowerInvariant());
            csv.WriteField(row.Notes ?? "");
            csv.NextRecord();
        }
    }

    /// <summary>A JMDict sync can renumber or drop a form, so each row is matched on the word's text, not trusted on its index.</summary>
    public static Resolution Resolve(IEnumerable<Row> rows, IEnumerable<FormKey> forms)
    {
        var formsByWord = forms.ToLookup(f => f.WordId);
        var anchors = new Dictionary<string, KanjiAnchorWord>();
        var warnings = new List<string>();

        foreach (var row in rows)
        {
            var wordForms = formsByWord[row.WordId].ToList();
            var form = wordForms.FirstOrDefault(f => f.ReadingIndex == row.ReadingIndex && f.Text == row.Word) ??
                       wordForms.Where(f => f.Text == row.Word && f.ReadingIndex <= byte.MaxValue).MinBy(f => f.ReadingIndex);

            if (form == null)
            {
                warnings.Add($"{row.Kanji}: {row.Word} ({row.WordId}/{row.ReadingIndex}) is no longer in the dictionary, skipped");
                continue;
            }

            if (form.ReadingIndex != row.ReadingIndex)
                warnings.Add($"{row.Kanji}: {row.Word} ({row.WordId}) moved from form {row.ReadingIndex} to {form.ReadingIndex}");

            if (!anchors.TryAdd(row.Kanji, new KanjiAnchorWord
                                           {
                                               KanjiCharacter = row.Kanji, WordId = row.WordId, ReadingIndex = (byte)form.ReadingIndex,
                                               Source = row.Source, Notes = row.Notes
                                           }))
                warnings.Add($"{row.Kanji}: listed twice, kept the first row");
        }

        return new Resolution(anchors.Values.ToList(), warnings);
    }

    public static async Task<int> Import(IDbContextFactory<JitenDbContext> contextFactory, string? path = null)
    {
        path ??= ResolvePath();
        if (path == null || !File.Exists(path))
        {
            Console.WriteLine($"WARNING: {FileName} not found, anchor words left as they are.");
            return 0;
        }

        var rows = Read(path);
        await using var context = await contextFactory.CreateDbContextAsync();

        var forms = new List<FormKey>();
        foreach (var chunk in rows.Select(r => r.WordId).Distinct().Chunk(5000))
        {
            forms.AddRange(await context.WordForms.AsNoTracking()
                                        .Where(f => chunk.Contains(f.WordId))
                                        .Select(f => new FormKey(f.WordId, f.ReadingIndex, f.Text))
                                        .ToListAsync());
        }

        var resolution = Resolve(rows, forms);
        foreach (var warning in resolution.Warnings)
            Console.WriteLine($"  WARNING: {warning}");

        await using var transaction = await context.Database.BeginTransactionAsync();
        await context.KanjiAnchorWords.ExecuteDeleteAsync();
        context.KanjiAnchorWords.AddRange(resolution.Anchors);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();

        Console.WriteLine($"Loaded {resolution.Anchors.Count} anchor words from {path} ({resolution.Warnings.Count} warnings).");
        return resolution.Anchors.Count;
    }
}

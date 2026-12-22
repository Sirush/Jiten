using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CsvHelper;
using CsvHelper.Configuration;
using Jiten.Api.Helpers;
using Jiten.Cli;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace Jiten.Api.Services;

public class ImportPreviewResponse
{
    public List<ImportMatchedWord> Matched { get; set; } = new();
    public List<string> Unmatched { get; set; } = new();
    public int TotalLines { get; set; }
    public string PreviewToken { get; set; } = "";

    /// <summary>Set when the text was longer than this many characters and the rest was ignored.</summary>
    public int? TruncatedAt { get; set; }
}

public class ImportMatchedWord
{
    public int WordId { get; set; }
    public short ReadingIndex { get; set; }
    public string Text { get; set; } = "";
    public string Reading { get; set; } = "";
    public int Occurrences { get; set; } = 1;
}

public class ImportCommitRequest
{
    public string PreviewToken { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public List<int>? ExcludeWordIds { get; set; }
}

public record ImportCommitResult(int? DeckId, string? Error);

public class ImportPreviewTextRequest
{
    public List<string> Lines { get; set; } = new();
    public bool ParseFullText { get; set; }
}

public class ImportToExistingRequest
{
    public string PreviewToken { get; set; } = "";
    public List<int>? ExcludeWordIds { get; set; }
}

public class JpdbDeckImportRequest
{
    public List<JpdbDeckImportItem> Decks { get; set; } = new();
}

public class JpdbDeckImportItem
{
    public long JpdbDeckId { get; set; }
    public string Name { get; set; } = "";
    public List<JpdbWordRef> Words { get; set; } = new();
}

/// <summary>Ids and counts are long: JPDB-only vocabulary has vids beyond int range, and an int field would fail binding for the whole request.</summary>
public class JpdbWordRef
{
    public long WordId { get; set; }
    public string Spelling { get; set; } = "";
    public long Occurrences { get; set; } = 1;
}

public class JpdbDeckImportDeckResult
{
    public long JpdbDeckId { get; set; }
    public int UserStudyDeckId { get; set; }
    public string Name { get; set; } = "";
    public int Matched { get; set; }
    public int Unmatched { get; set; }
    public bool Replaced { get; set; }
    public List<JpdbWordRef> UnmatchedWords { get; set; } = new();
}

public record JpdbDeckImportResult(List<JpdbDeckImportDeckResult> Decks, string? Error);

public interface IDeckImportService
{
    Task<ImportPreviewResponse> ParseAndPreview(Stream fileStream, string fileName, bool parseFullText = false);
    Task<ImportPreviewResponse> ParseAndPreviewText(List<string> texts, bool parseFullText = false);
    Task<ImportCommitResult> CommitImport(string userId, ImportCommitRequest request);
    Task<ImportCommitResult> ImportToExistingDeck(string userId, int deckId, ImportToExistingRequest request);
    Task<JpdbDeckImportResult> ImportJpdbDecks(string userId, JpdbDeckImportRequest request);
}

public partial class DeckImportService(
    IDbContextFactory<JitenDbContext> contextFactory,
    UserDbContext userContext,
    IUserLimitsService userLimits,
    IConnectionMultiplexer redis) : IDeckImportService
{
    private static readonly TimeSpan PreviewTtl = TimeSpan.FromMinutes(30);
    private static readonly Regex JapaneseRegex = JapanesePattern();
    private static readonly HashSet<string> FullTextOnlyExtensions = [".epub", ".srt", ".ass", ".ssa", ".mokuro"];

    public async Task<ImportPreviewResponse> ParseAndPreview(Stream fileStream, string fileName, bool parseFullText = false)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();

        if (FullTextOnlyExtensions.Contains(ext))
            parseFullText = true;

        if (parseFullText && ext is ".epub" or ".srt" or ".ass" or ".ssa" or ".mokuro")
        {
            var fullText = await ExtractTextFromMedia(fileStream, ext);
            if (string.IsNullOrWhiteSpace(fullText)) throw new ImportFileException(NoTextMessage);
            return await FullTextParseAndStore(fullText);
        }

        var content = await ImportTextDecoder.DecodeAsync(fileStream);
        var texts = ext switch
        {
            ".csv" => await ParseCsv(content, ','),
            ".tsv" => await ParseCsv(content, '\t'),
            _ => ParseTxt(content)
        };
        if (texts.Count == 0) throw new ImportFileException(NoWordsMessage);

        if (parseFullText)
        {
            var fullText = string.Join("\n", texts);
            return await FullTextParseAndStore(fullText);
        }

        return await DirectLookupAndStore(texts);
    }

    public async Task<ImportPreviewResponse> ParseAndPreviewText(List<string> texts, bool parseFullText = false)
    {
        if (parseFullText)
        {
            var fullText = string.Join("\n", texts);
            return await FullTextParseAndStore(fullText);
        }

        return await DirectLookupAndStore(texts);
    }

    private async Task<string> ExtractTextFromMedia(Stream fileStream, string ext)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"jiten-import-{Guid.NewGuid():N}{ext}");
        try
        {
            if (ext == ".epub")
            {
                await using (var fileOut = File.Create(tempPath))
                    await fileStream.CopyToAsync(fileOut);

                var extractor = new EbookExtractor();
                return await extractor.ExtractTextFromEbook(tempPath);
            }

            await File.WriteAllTextAsync(tempPath, await ImportTextDecoder.DecodeAsync(fileStream));

            if (ext == ".mokuro")
            {
                var extractor = new MokuroExtractor();
                return await extractor.Extract(tempPath, false);
            }

            try
            {
                return await new SubtitleExtractor().Extract(tempPath);
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                throw new ImportFileException(UnreadableSubtitlesMessage, ex);
            }
        }
        finally
        {
            try
            {
                File.Delete(tempPath);
            }
            catch
            {
            }

            var ssaPath = Path.ChangeExtension(tempPath, ".ssa");
            if (ssaPath != tempPath)
                try
                {
                    File.Delete(ssaPath);
                }
                catch
                {
                }
        }
    }

    internal const int MaxFullTextChars = 250_000;
    private const string NoTextMessage = "No text found in this file. It may be damaged or contain only images.";
    private const string NoWordsMessage = "No words found in this file.";
    private const string UnreadableSubtitlesMessage = "Could not read the subtitles in this file. It may be damaged or in a different format.";

    internal static (string Text, int? TruncatedAt) LimitFullText(string fullText) =>
        fullText.Length > MaxFullTextChars ? (fullText[..MaxFullTextChars], MaxFullTextChars) : (fullText, null);

    private async Task<ImportPreviewResponse> FullTextParseAndStore(string fullText)
    {
        if (string.IsNullOrWhiteSpace(fullText))
            return new ImportPreviewResponse { TotalLines = 0, PreviewToken = await StoreEmpty() };

        (fullText, var truncatedAt) = LimitFullText(fullText);

        var deck = await Parser.Parser.ParseTextToDeck(contextFactory, fullText, storeRawText: false, predictDifficulty: false);

        var matched = deck.DeckWords
                          .GroupBy(dw => (dw.WordId, dw.ReadingIndex))
                          .Select(g =>
                          {
                              var first = g.First();
                              return new ImportMatchedWord
                                     {
                                         WordId = first.WordId, ReadingIndex = first.ReadingIndex, Text = first.OriginalText,
                                         Reading = first.SudachiReading, Occurrences = g.Sum(w => w.Occurrences)
                                     };
                          })
                          .ToList();

        await SetDictionaryReadings(matched);

        var previewToken = Guid.NewGuid().ToString("N");
        var db = redis.GetDatabase();
        await db.StringSetAsync($"import-preview:{previewToken}", JsonSerializer.Serialize(matched), PreviewTtl);

        return new ImportPreviewResponse
               {
                   Matched = matched, Unmatched = [], TotalLines = matched.Count, PreviewToken = previewToken, TruncatedAt = truncatedAt
               };
    }

    private async Task SetDictionaryReadings(List<ImportMatchedWord> matched)
    {
        if (matched.Count == 0) return;

        var wordIds = matched.Select(m => m.WordId).Distinct().ToList();
        await using var jitenContext = await contextFactory.CreateDbContextAsync();
        var forms = await jitenContext.WordForms
                                      .AsNoTracking()
                                      .Where(f => wordIds.Contains(f.WordId))
                                      .Select(f => new JmDictWordForm
                                                   {
                                                       WordId = f.WordId, ReadingIndex = f.ReadingIndex, Text = f.Text,
                                                       RubyText = f.RubyText, FormType = f.FormType
                                                   })
                                      .ToListAsync();
        var formsByWord = forms.GroupBy(f => f.WordId).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var word in matched)
        {
            if (!formsByWord.TryGetValue(word.WordId, out var wordForms)) continue;
            var form = wordForms.FirstOrDefault(f => f.ReadingIndex == word.ReadingIndex);
            if (form != null) word.Reading = RubyTextHelper.FormReading(form, wordForms);
        }
    }

    private async Task<string> StoreEmpty()
    {
        var token = Guid.NewGuid().ToString("N");
        var db = redis.GetDatabase();
        await db.StringSetAsync($"import-preview:{token}", "[]", PreviewTtl);
        return token;
    }

    private async Task<ImportPreviewResponse> DirectLookupAndStore(List<string> texts)
    {
        var allTexts = texts.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        var totalLines = allTexts.Count;

        var textCounts = new Dictionary<string, int>();
        foreach (var t in allTexts)
            textCounts[t] = textCounts.GetValueOrDefault(t) + 1;

        var distinctTexts = textCounts.Keys.ToList();

        var annotated = new Dictionary<string, (string Word, string Reading)>();
        foreach (var text in distinctTexts)
        {
            var (word, hints) = Parser.FuriganaHintExtractor.Extract(text);
            if (hints.Length > 0)
                annotated[text] = (word, Parser.FuriganaHintExtractor.ApplyReadings(word, hints));
        }

        var surfaces = distinctTexts.Select(t => annotated.TryGetValue(t, out var a) ? a.Word : t).Distinct().ToList();
        var bySurface = (await Parser.Parser.GetWordsDirectLookup(contextFactory, surfaces))
                        .GroupBy(dw => dw.OriginalText)
                        .ToDictionary(g => g.Key, g => g.First());
        var byReading = annotated.Count > 0
            ? await Parser.Parser.GetWordsDirectLookupByReading(contextFactory, annotated.Values.Distinct().ToList())
            : [];

        var resolved = new List<(DeckWord Word, int Occurrences)>();
        var unmatched = new List<string>();
        foreach (var text in distinctTexts)
        {
            DeckWord? deckWord;
            if (annotated.TryGetValue(text, out var pair))
                deckWord = byReading.GetValueOrDefault(pair) ?? bySurface.GetValueOrDefault(pair.Word);
            else
                deckWord = bySurface.GetValueOrDefault(text);

            if (deckWord == null) unmatched.Add(text);
            else resolved.Add((deckWord, textCounts[text]));
        }

        var matched = resolved
                      .GroupBy(r => (r.Word.WordId, r.Word.ReadingIndex))
                      .Select(g =>
                      {
                          var first = g.First().Word;
                          return new ImportMatchedWord
                                 {
                                     WordId = first.WordId, ReadingIndex = first.ReadingIndex, Text = first.OriginalText,
                                     Reading = first.SudachiReading, Occurrences = g.Sum(r => r.Occurrences)
                                 };
                      }).ToList();

        await SetDictionaryReadings(matched);

        var previewToken = Guid.NewGuid().ToString("N");
        var db = redis.GetDatabase();
        var previewData = JsonSerializer.Serialize(matched);
        await db.StringSetAsync($"import-preview:{previewToken}", previewData, PreviewTtl);

        return new ImportPreviewResponse { Matched = matched, Unmatched = unmatched, TotalLines = totalLines, PreviewToken = previewToken };
    }

    public async Task<ImportCommitResult> CommitImport(string userId, ImportCommitRequest request)
    {
        var db = redis.GetDatabase();
        var previewData = await db.StringGetAsync($"import-preview:{request.PreviewToken}");
        if (!previewData.HasValue) return new(null, "Preview has expired. Please re-upload the file.");

        var matched = JsonSerializer.Deserialize<List<ImportMatchedWord>>((string)previewData!);
        if (matched == null) return new(null, "Failed to read preview data. Please re-upload the file.");

        var excludeSet = request.ExcludeWordIds?.ToHashSet() ?? new HashSet<int>();
        var wordsToImport = matched
                            .Where(m => !excludeSet.Contains(m.WordId))
                            .GroupBy(m => (m.WordId, m.ReadingIndex))
                            .Select(g => g.First())
                            .ToList();

        var userDeckIds = await userContext.UserStudyDecks
                                           .Where(sd => sd.UserId == userId)
                                           .Select(sd => sd.UserStudyDeckId)
                                           .ToListAsync();
        var limits = await userLimits.GetLimitsAsync(userId);
        if (userDeckIds.Count >= limits.StudyDecks) return new(null, LimitMessages.StudyDeckCount(limits));

        var totalUserWords = await userContext.UserStudyDeckWords
                                              .CountAsync(w => userDeckIds.Contains(w.UserStudyDeckId));
        if (totalUserWords + wordsToImport.Count > limits.StudyDeckWords)
            return new(null, LimitMessages.StudyDeckWordsTotal(limits, wordsToImport.Count));
        if (wordsToImport.Count > limits.ImportWords) return new(null, LimitMessages.ImportTooLarge(limits));

        await using var transaction = await userContext.Database.BeginTransactionAsync();

        var maxOrder = await userContext.UserStudyDecks
                                        .Where(sd => sd.UserId == userId)
                                        .MaxAsync(sd => (int?)sd.SortOrder) ?? -1;

        var studyDeck = new UserStudyDeck
                        {
                            UserId = userId, DeckType = StudyDeckType.StaticWordList, Name = request.Name.Trim(),
                            Description = request.Description?.Trim(), SortOrder = maxOrder + 1, Order = (int)Dtos.DeckOrder.ImportOrder,
                            CreatedAt = DateTime.UtcNow
                        };
        userContext.UserStudyDecks.Add(studyDeck);
        await userContext.SaveChangesAsync();

        for (var i = 0; i < wordsToImport.Count; i++)
        {
            var word = wordsToImport[i];
            userContext.UserStudyDeckWords.Add(new UserStudyDeckWord
                                               {
                                                   UserStudyDeckId = studyDeck.UserStudyDeckId, WordId = word.WordId,
                                                   ReadingIndex = word.ReadingIndex, SortOrder = i,
                                                   Occurrences = Math.Max(1, word.Occurrences)
                                               });
        }

        await userContext.SaveChangesAsync();
        await transaction.CommitAsync();
        await db.KeyDeleteAsync($"import-preview:{request.PreviewToken}");

        return new(studyDeck.UserStudyDeckId, null);
    }

    public async Task<JpdbDeckImportResult> ImportJpdbDecks(string userId, JpdbDeckImportRequest request)
    {
        var items = request.Decks
                           .Where(d => !string.IsNullOrWhiteSpace(d.Name))
                           .GroupBy(d => d.Name.Trim())
                           .Select(g => g.First())
                           .ToList();
        if (items.Count == 0) return new([], "No decks to import.");

        var wordIds = items.SelectMany(d => d.Words)
                           .Where(w => w.WordId is > 0 and <= int.MaxValue)
                           .Select(w => (int)w.WordId)
                           .Distinct()
                           .ToList();
        Dictionary<int, List<JmDictWordForm>> formsByWord;
        await using (var jitenContext = await contextFactory.CreateDbContextAsync())
        {
            var forms = await jitenContext.WordForms
                                          .Where(f => wordIds.Contains(f.WordId))
                                          .Select(f => new JmDictWordForm { WordId = f.WordId, ReadingIndex = f.ReadingIndex, Text = f.Text })
                                          .ToListAsync();
            formsByWord = forms.GroupBy(f => f.WordId).ToDictionary(g => g.Key, g => g.ToList());
        }

        var resolved = new List<(JpdbDeckImportItem Item, List<(int WordId, short ReadingIndex, int Occurrences)> Words, List<JpdbWordRef> Unmatched)>();
        foreach (var item in items)
        {
            var seen = new HashSet<(int, short)>();
            var words = new List<(int, short, int)>();
            var unmatched = new List<JpdbWordRef>();
            foreach (var w in item.Words)
            {
                if (w.WordId is <= 0 or > int.MaxValue || !formsByWord.TryGetValue((int)w.WordId, out var forms))
                {
                    unmatched.Add(w);
                    continue;
                }

                var wordId = (int)w.WordId;
                var readingIndex = (short)(forms.FirstOrDefault(f => f.Text == w.Spelling)?.ReadingIndex ?? 0);
                if (seen.Add((wordId, readingIndex))) words.Add((wordId, readingIndex, (int)Math.Clamp(w.Occurrences, 1, int.MaxValue)));
            }

            resolved.Add((item, words, unmatched));
        }

        var limits = await userLimits.GetLimitsAsync(userId);
        if (resolved.Any(r => r.Words.Count > limits.ImportWords)) return new([], LimitMessages.ImportTooLarge(limits));

        var userDecks = await userContext.UserStudyDecks
                                         .Where(sd => sd.UserId == userId)
                                         .ToListAsync();
        var userDeckIds = userDecks.Select(sd => sd.UserStudyDeckId).ToList();

        var targets = resolved
                      .Select(r => (r.Item, r.Words, r.Unmatched,
                                    Existing: userDecks.FirstOrDefault(sd => sd.DeckType == StudyDeckType.StaticWordList
                                                                             && sd.Name == r.Item.Name.Trim())))
                      .ToList();

        var newDeckCount = targets.Count(t => t.Existing == null);
        if (userDecks.Count + newDeckCount > limits.StudyDecks) return new([], LimitMessages.StudyDeckCount(limits));

        var replacedDeckIds = targets.Where(t => t.Existing != null).Select(t => t.Existing!.UserStudyDeckId).ToList();
        var wordCounts = await userContext.UserStudyDeckWords
                                          .Where(w => userDeckIds.Contains(w.UserStudyDeckId))
                                          .GroupBy(w => w.UserStudyDeckId)
                                          .Select(g => new { g.Key, Count = g.Count() })
                                          .ToDictionaryAsync(g => g.Key, g => g.Count);
        var retainedWords = wordCounts.Where(kv => !replacedDeckIds.Contains(kv.Key)).Sum(kv => kv.Value);
        var incomingWords = targets.Sum(t => t.Words.Count);
        if (retainedWords + incomingWords > limits.StudyDeckWords)
            return new([], LimitMessages.StudyDeckWordsTotal(limits, incomingWords));

        await using var transaction = await userContext.Database.BeginTransactionAsync();

        if (replacedDeckIds.Count > 0)
            await userContext.UserStudyDeckWords
                             .Where(w => replacedDeckIds.Contains(w.UserStudyDeckId))
                             .ExecuteDeleteAsync();

        var maxOrder = userDecks.Count > 0 ? userDecks.Max(sd => sd.SortOrder) : -1;
        var results = new List<JpdbDeckImportDeckResult>();
        foreach (var (item, words, unmatched, existing) in targets)
        {
            var deck = existing;
            if (deck == null)
            {
                deck = new UserStudyDeck
                       {
                           UserId = userId, DeckType = StudyDeckType.StaticWordList, Name = item.Name.Trim(),
                           SortOrder = ++maxOrder, Order = (int)Dtos.DeckOrder.ImportOrder, CreatedAt = DateTime.UtcNow
                       };
                userContext.UserStudyDecks.Add(deck);
                await userContext.SaveChangesAsync();
            }

            for (var i = 0; i < words.Count; i++)
                userContext.UserStudyDeckWords.Add(new UserStudyDeckWord
                                                   {
                                                       UserStudyDeckId = deck.UserStudyDeckId, WordId = words[i].WordId,
                                                       ReadingIndex = words[i].ReadingIndex, SortOrder = i, Occurrences = words[i].Occurrences
                                                   });

            results.Add(new JpdbDeckImportDeckResult
                        {
                            JpdbDeckId = item.JpdbDeckId, UserStudyDeckId = deck.UserStudyDeckId, Name = deck.Name,
                            Matched = words.Count, Unmatched = unmatched.Count, Replaced = existing != null,
                            UnmatchedWords = unmatched.Take(500).ToList()
                        });
        }

        await userContext.SaveChangesAsync();
        await transaction.CommitAsync();

        return new(results, null);
    }

    public async Task<ImportCommitResult> ImportToExistingDeck(string userId, int deckId, ImportToExistingRequest request)
    {
        var db = redis.GetDatabase();
        var previewData = await db.StringGetAsync($"import-preview:{request.PreviewToken}");
        if (!previewData.HasValue) return new(null, "Preview has expired. Please try again.");

        var matched = JsonSerializer.Deserialize<List<ImportMatchedWord>>((string)previewData!);
        if (matched == null) return new(null, "Failed to read preview data.");

        var excludeSet = request.ExcludeWordIds?.ToHashSet() ?? new HashSet<int>();
        var wordsToImport = matched
                            .Where(m => !excludeSet.Contains(m.WordId))
                            .GroupBy(m => (m.WordId, m.ReadingIndex))
                            .Select(g => g.First())
                            .ToList();

        var userDeckIds = await userContext.UserStudyDecks
                                           .Where(sd => sd.UserId == userId)
                                           .Select(sd => sd.UserStudyDeckId)
                                           .ToListAsync();
        var limits = await userLimits.GetLimitsAsync(userId);
        var totalUserWords = await userContext.UserStudyDeckWords
                                              .CountAsync(w => userDeckIds.Contains(w.UserStudyDeckId));
        if (totalUserWords + wordsToImport.Count > limits.StudyDeckWords)
            return new(null, LimitMessages.StudyDeckWordsTotal(limits, wordsToImport.Count));
        if (wordsToImport.Count > limits.ImportWords) return new(null, LimitMessages.ImportTooLarge(limits));

        var existingWords = await userContext.UserStudyDeckWords
                                             .Where(w => w.UserStudyDeckId == deckId)
                                             .ToListAsync();
        var existingMap = existingWords.ToDictionary(w => (w.WordId, w.ReadingIndex));

        var maxSort = await userContext.UserStudyDeckWords
                                       .Where(w => w.UserStudyDeckId == deckId)
                                       .MaxAsync(w => (int?)w.SortOrder) ?? -1;

        await using var transaction = await userContext.Database.BeginTransactionAsync();

        var added = 0;
        var seen = new HashSet<(int, short)>();
        foreach (var word in wordsToImport)
        {
            if (!seen.Add((word.WordId, word.ReadingIndex))) continue;

            if (existingMap.TryGetValue((word.WordId, word.ReadingIndex), out var existing))
            {
                existing.Occurrences += Math.Max(1, word.Occurrences);
            }
            else
            {
                userContext.UserStudyDeckWords.Add(new UserStudyDeckWord
                                                   {
                                                       UserStudyDeckId = deckId, WordId = word.WordId, ReadingIndex = word.ReadingIndex,
                                                       SortOrder = ++maxSort, Occurrences = Math.Max(1, word.Occurrences)
                                                   });
                added++;
            }
        }

        if (added > 0 || userContext.ChangeTracker.HasChanges())
            await userContext.SaveChangesAsync();
        await transaction.CommitAsync();
        await db.KeyDeleteAsync($"import-preview:{request.PreviewToken}");

        return new(deckId, null);
    }

    private static List<string> ParseTxt(string content)
    {
        return content.Split(['\r', '\n'])
                      .Select(line => line.Trim())
                      .Where(line => line.Length > 0)
                      .ToList();
    }

    private static async Task<List<string>> ParseCsv(string content, char delimiter)
    {
        using var reader = new StringReader(content);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
                     {
                         Delimiter = delimiter.ToString(), HasHeaderRecord = false, BadDataFound = null, MissingFieldFound = null
                     };
        using var csv = new CsvReader(reader, config);

        var rows = new List<string[]>();
        while (await csv.ReadAsync())
        {
            var record = csv.Parser.Record;
            if (record is { Length: > 0 })
                rows.Add(record);
        }

        if (rows.Count == 0) return new();

        var maxCols = rows.Max(r => r.Length);
        var japaneseCol = 0;
        var bestCount = 0;

        for (var col = 0; col < maxCols; col++)
        {
            var count = rows.Count(r => col < r.Length && JapaneseRegex.IsMatch(r[col]));
            if (count > bestCount)
            {
                bestCount = count;
                japaneseCol = col;
            }
        }

        var startRow = 0;
        if (rows.Count > 1
            && !JapaneseRegex.IsMatch(rows[0].ElementAtOrDefault(japaneseCol) ?? "")
            && JapaneseRegex.IsMatch(rows[1].ElementAtOrDefault(japaneseCol) ?? ""))
            startRow = 1;

        return rows.Skip(startRow)
                   .Select(cols => japaneseCol < cols.Length ? cols[japaneseCol].Trim() : "")
                   .Where(t => t.Length > 0)
                   .ToList();
    }

    [GeneratedRegex(@"[\u3040-\u309F\u30A0-\u30FF\u4E00-\u9FFF\u3400-\u4DBF]")]
    private static partial Regex JapanesePattern();
}
using System.Collections.Concurrent;
using System.Diagnostics;
using Jiten.Core;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Parser;
using Jiten.Parser.Data.Redis;
using Jiten.Parser.Diagnostics;
using Jiten.Parser.SpeechBoundaries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using StackExchange.Redis;
using WanaKanaShaapu;

namespace Jiten.Cli.Commands;

public class DiagnosticCommands(CliContext context)
{
    public async Task ParseTest(CliOptions options)
    {
        var text = options.ParseTest!;

        if (text.StartsWith("@"))
        {
            var filePath = text[1..];
            if (!File.Exists(filePath))
            {
                Console.WriteLine($"File not found: {filePath}");
                return;
            }
            text = await File.ReadAllTextAsync(filePath);
        }

        var currentDir = Directory.GetCurrentDirectory();

        var configuration = new ConfigurationBuilder()
            .SetBasePath(currentDir)
            .AddJsonFile(Path.Combine(Environment.CurrentDirectory, "..", "Shared", "sharedsettings.json"), optional: true)
            .AddJsonFile("sharedsettings.json", optional: true)
            .AddJsonFile("appsettings.json", optional: true)
            .Build();
        var dictionaryPath = configuration.GetValue<string>("DictionaryPath");
        var dictionaryExists = !string.IsNullOrEmpty(dictionaryPath) && File.Exists(dictionaryPath);

        var diagnostics = new ParserDiagnostics { InputText = text };
        var sw = Stopwatch.StartNew();

        List<DeckDictionaryEntry>? dictEntries = null;
        var names = options.ParseTestNames?.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (names is { Count: > 0 })
        {
            dictEntries = names.Select(n => new DeckDictionaryEntry { Surface = n, EntryType = DeckDictionaryEntryType.Name }).ToList();
            Console.WriteLine($"Injecting {dictEntries.Count} user-dict name(s): {string.Join(", ", names)}");
        }

        List<DeckWord> deckWords;
        var occurrences = new List<ParsedOccurrence>();
        if (dictEntries != null)
        {
            var sink = new List<List<ParsedOccurrence>>();
            var decks = await Jiten.Parser.Parser.ParseTextsToDeck(context.ContextFactory, [text], diagnostics: diagnostics,
                                                                   dictionaryEntries: dictEntries, occurrenceSink: sink);
            deckWords = decks.FirstOrDefault()?.DeckWords?.ToList() ?? [];
            occurrences = sink.FirstOrDefault() ?? [];
        }
        else
        {
            deckWords = await Jiten.Parser.Parser.ParseText(context.ContextFactory, text, diagnostics: diagnostics, occurrenceSink: occurrences);
        }

        sw.Stop();
        diagnostics.TotalElapsedMs = sw.ElapsedMilliseconds;

        var output = new
        {
            InputText = text,
            TotalElapsedMs = sw.ElapsedMilliseconds,
            TokenCount = deckWords.Count,
            Sudachi = diagnostics.Sudachi,
            TokenStages = diagnostics.TokenStages,
            RunSummary = diagnostics.RunSummary,
            Tokens = deckWords.Select((w, i) => (Word: w, Occurrence: dictEntries == null
                                          ? occurrences[i]
                                          : occurrences.First(o => o.WordId == w.WordId && o.ReadingIndex == w.ReadingIndex)))
                              .Select(t => new
            {
                t.Word.OriginalText,
                t.Word.WordId,
                t.Word.ReadingIndex,
                ChosenBy = t.Occurrence.Choice.ToString(),
                t.Occurrence.ShapedBy,
                PartsOfSpeech = t.Word.PartsOfSpeech?.Select(p => p.ToString()).ToList(),
                t.Word.Conjugations
            }).ToList(),
            FormScoring = diagnostics.Results,
            AdjacentScoring = diagnostics.AdjacentScoring,
            DroppedTokens = diagnostics.DroppedTokens,
            ParserEvents = diagnostics.ParserEvents,
            TransitionViolations = diagnostics.TransitionViolations
        };

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };
        var json = JsonSerializer.Serialize(output, jsonOptions);

        if (!string.IsNullOrEmpty(options.ParseTestOutput))
        {
            await File.WriteAllTextAsync(options.ParseTestOutput, json);
            Console.WriteLine($"Diagnostics written to {options.ParseTestOutput}");
        }
        else
        {
            Console.WriteLine(json);
        }
    }

    public async Task ParseBatch(CliOptions options)
    {
        var path = options.ParseBatch!.TrimStart('@');
        var lines = (await File.ReadAllLinesAsync(path))
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith('#'))
                    .ToList();

        var parsed = new List<(string Line, List<ParsedOccurrence> Words)>();
        foreach (var line in lines)
        {
            var occurrences = new List<ParsedOccurrence>();
            await Jiten.Parser.Parser.ParseText(context.ContextFactory, line, occurrenceSink: occurrences);
            parsed.Add((line, occurrences));
        }

        var ids = parsed.SelectMany(p => p.Words).Select(w => w.WordId).Distinct().ToList();
        await using var db = await context.ContextFactory.CreateDbContextAsync();
        var forms = await db.WordForms.AsNoTracking()
                            .Where(f => ids.Contains(f.WordId))
                            .Select(f => new { f.WordId, f.ReadingIndex, f.Text })
                            .ToListAsync();
        var formText = forms.ToDictionary(f => (f.WordId, (byte)f.ReadingIndex), f => f.Text);
        var headword = forms.GroupBy(f => f.WordId).ToDictionary(g => g.Key, g => g.OrderBy(f => f.ReadingIndex).First().Text);

        var sb = new StringBuilder();
        foreach (var (line, words) in parsed)
        {
            sb.AppendLine(line);
            sb.AppendLine("  " + string.Join(" | ", words.Select(w =>
            {
                var form = formText.GetValueOrDefault((w.WordId, w.ReadingIndex)) ?? "?";
                var head = headword.GetValueOrDefault(w.WordId);
                var label = head != null && head != form ? $"{form}/{head}" : form;
                var source = TokenDiff.Label(w.Choice, w.ShapedBy);
                return $"{w.Surface}[{w.WordId}/{w.ReadingIndex} {label}{(source.Length > 0 ? $" <- {source}" : "")}]";
            })));
        }

        if (!string.IsNullOrEmpty(options.ParseTestOutput))
        {
            await File.WriteAllTextAsync(options.ParseTestOutput, sb.ToString());
            Console.WriteLine($"Written to {options.ParseTestOutput}");
        }
        else
        {
            Console.Write(sb.ToString());
        }
    }

    public async Task ParseDeckTest(CliOptions options)
    {
        var text = options.ParseDeckTest!;
        if (text.StartsWith("@"))
            text = text[1..];

        if (File.Exists(text))
            text = await File.ReadAllTextAsync(text);

        var watchWord = options.WatchWord;

        Console.WriteLine($"Parsing deck ({text.Length:N0} chars)...");
        var sw = Stopwatch.StartNew();
        var deck = await Jiten.Parser.Parser.ParseTextToDeck(context.ContextFactory, text);
        sw.Stop();
        Console.WriteLine($"Deck parse done in {sw.ElapsedMilliseconds}ms. {deck.DeckWords?.Count ?? 0} unique words.");

        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

        if (watchWord == null)
        {
            var output = new
            {
                TotalElapsedMs = sw.ElapsedMilliseconds,
                Tokens = deck.DeckWords?.Select(w => new { w.OriginalText, w.WordId, w.ReadingIndex, w.Occurrences }).ToList()
            };
            var json = JsonSerializer.Serialize(output, jsonOptions);
            if (!string.IsNullOrEmpty(options.ParseTestOutput))
            {
                await File.WriteAllTextAsync(options.ParseTestOutput, json);
                Console.WriteLine($"Written to {options.ParseTestOutput}");
            }
            else Console.WriteLine(json);
            return;
        }

        // --- Focused watch-word output ---
        var deckResult = deck.DeckWords?.FirstOrDefault(w => w.OriginalText == watchWord);

        // Find example sentences where the watch word appears
        var watchSentences = deck.ExampleSentences?.Where(s => s.Text.Contains(watchWord)).ToList() ?? [];
        var sentenceTokens = watchSentences.ToDictionary(s => s, s => ExampleSentenceTokens.Decode(s.Tokens));
        var tokenWordIds = sentenceTokens.Values.SelectMany(t => t).Select(t => t.WordId).Distinct().ToList();
        await using var formsContext = await context.ContextFactory.CreateDbContextAsync();
        var forms = await formsContext.WordForms.AsNoTracking()
                                      .Where(f => tokenWordIds.Contains(f.WordId))
                                      .ToDictionaryAsync(f => (f.WordId, f.ReadingIndex));
        RubyTextHelper.EnrichForms(forms);

        var watchExampleSentences = watchSentences
            .Select(s => new
            {
                s.Text,
                Furigana = RenderFurigana(s.Text, SentenceFurigana.Build(s.Text, sentenceTokens[s], forms)),
                Tokens = sentenceTokens[s].Select(t => new
                {
                    Surface = s.Text.Substring(t.Position, t.Length), t.WordId, t.ReadingIndex, t.IsTarget, t.IsFunctionWord
                }).ToList()
            })
            .ToList();

        // Find sentences in raw text that contain the watch word, and re-parse each with full diagnostics
        var sentencesContainingWord = text
            .Split(['\n', '。', '！', '？', '…'], StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s.Contains(watchWord))
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .Distinct()
            .Take(5)
            .ToList();

        var standaloneResults = new List<object>();
        foreach (var sentence in sentencesContainingWord)
        {
            var diag = new ParserDiagnostics { InputText = sentence };
            var tokens = await Jiten.Parser.Parser.ParseText(context.ContextFactory, sentence, diagnostics: diag);
            var watchToken = tokens.FirstOrDefault(t => t.OriginalText == watchWord);
            var watchScoring = diag.Results.FirstOrDefault(r => r.Text == watchWord);
            standaloneResults.Add(new
            {
                Sentence = sentence,
                StandaloneResult = watchToken == null ? null : new { watchToken.OriginalText, watchToken.WordId, watchToken.ReadingIndex },
                FormScoring = watchScoring
            });
        }

        var focusedOutput = new
        {
            WatchWord = watchWord,
            DeckResult = deckResult == null ? null : new
            {
                deckResult.OriginalText, deckResult.WordId, deckResult.ReadingIndex, deckResult.Occurrences,
                PartsOfSpeech = deckResult.PartsOfSpeech?.Select(p => p.ToString()).ToList()
            },
            ExampleSentencesContainingWord = watchExampleSentences,
            StandaloneParsePerSentence = standaloneResults
        };

        var focusedJson = JsonSerializer.Serialize(focusedOutput, jsonOptions);
        if (!string.IsNullOrEmpty(options.ParseTestOutput))
        {
            await File.WriteAllTextAsync(options.ParseTestOutput, focusedJson);
            Console.WriteLine($"Written to {options.ParseTestOutput}");
        }
        else Console.WriteLine(focusedJson);
    }

    private static string RenderFurigana(string text, List<FuriganaGroup> groups)
    {
        var sb = new StringBuilder();
        int cursor = 0;
        foreach (var group in groups.OrderBy(g => g.Position))
        {
            sb.Append(text, cursor, group.Position - cursor);
            sb.Append(text, group.Position, group.Length).Append('[').Append(group.Reading).Append(']');
            cursor = group.Position + group.Length;
        }

        return sb.Append(text, cursor, text.Length - cursor).ToString();
    }

    public Task DeconjugateTest(CliOptions options)
    {
        var text = options.DeconjugateTest!;
        var sw = Stopwatch.StartNew();
        var forms = Deconjugator.Instance.Deconjugate(text);
        sw.Stop();

        var output = new
        {
            InputText = text,
            ElapsedMs = sw.ElapsedMilliseconds,
            FormCount = forms.Count,
            Forms = forms.OrderBy(f => f.Text).Select(f => new
            {
                f.Text,
                f.Tags,
                f.Process,
                SeenText = f.SeenText.OrderBy(s => s).ToList()
            }).ToList()
        };

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };
        var json = JsonSerializer.Serialize(output, jsonOptions);

        if (!string.IsNullOrEmpty(options.ParseTestOutput))
        {
            File.WriteAllText(options.ParseTestOutput, json);
            Console.WriteLine($"Diagnostics written to {options.ParseTestOutput}");
        }
        else
        {
            Console.WriteLine(json);
        }

        return Task.CompletedTask;
    }

    public async Task MineMargins(CliOptions options)
    {
        var input = options.MineMargins!;
        if (input.StartsWith("@"))
            input = input[1..];

        if (File.Exists(input))
        {
            await MineMarginsFromFile(input, options);
            return;
        }

        Console.WriteLine($"Mining margins (band=[{options.MarginMin},{options.MarginThreshold}), limit={options.MarginLimit}, {input.Length:N0} chars)...");
        var sw = Stopwatch.StartNew();
        var findings = MarginMiner.MineText(input, options.MarginThreshold, options.MarginLimit, options.MarginMin,
                                            (done, total) => Console.WriteLine($"  {done}/{total} sentences..."));
        sw.Stop();

        Console.WriteLine($"Found {findings.Count} distinct ambiguity types in {sw.Elapsed.TotalSeconds:F1}s");
        Console.WriteLine();
        PrintTopFindings(findings);

        if (!string.IsNullOrEmpty(options.ParseTestOutput))
        {
            await File.WriteAllTextAsync(options.ParseTestOutput, JsonSerializer.Serialize(findings, MarginJsonOptions));
            Console.WriteLine($"Findings written to {options.ParseTestOutput}");
        }
    }

    private static readonly JsonSerializerOptions MarginJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    public async Task AuditUserDic(CliOptions options)
    {
        var input = options.AuditUserDic!;
        if (input.StartsWith("@"))
            input = input[1..];

        var xmlPath = options.UserDicXmlPath
                      ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "user_dic.xml");
        if (!File.Exists(xmlPath))
        {
            Console.WriteLine($"user_dic.xml not found: {xmlPath} (use --user-dic-xml)");
            return;
        }

        var session = new UserDicAuditor.Session(xmlPath);
        var sw = Stopwatch.StartNew();

        if (File.Exists(input))
        {
            const int ReportIntervalSeconds = 15;
            const int SaveIntervalSeconds = 60;

            var totalBytes = new FileInfo(input).Length;
            var outputPath = !string.IsNullOrEmpty(options.ParseTestOutput)
                ? options.ParseTestOutput
                : input + ".userdic-audit.json";
            Console.WriteLine($"Auditing user dictionary against {input} ({totalBytes / 1048576.0:N0} MB), " +
                              $"snapshots to {outputPath} every {SaveIntervalSeconds}s");

            var lastReport = TimeSpan.Zero;
            var lastSave = TimeSpan.Zero;

            await using var stream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read,
                                                    1 << 20, FileOptions.SequentialScan);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 20);

            foreach (var sentence in MarginMiner.EnumerateSentences(reader))
            {
                session.Process(sentence);

                if (session.SentencesSeen % 512 != 0)
                    continue;

                var elapsed = sw.Elapsed;
                if ((elapsed - lastReport).TotalSeconds >= ReportIntervalSeconds)
                {
                    lastReport = elapsed;
                    var mbPerSec = stream.Position / 1048576.0 / Math.Max(1, elapsed.TotalSeconds);
                    Console.WriteLine($"[{100.0 * stream.Position / totalBytes,5:F1}%] {mbPerSec:F2} MB/s | " +
                                      $"{session.SentencesSeen:N0} sentences | {session.Captures:N0} captures | " +
                                      $"{session.DistinctEntries:N0} entries flagged");
                }
                if ((elapsed - lastSave).TotalSeconds >= SaveIntervalSeconds)
                {
                    lastSave = elapsed;
                    await SaveAuditSnapshot(outputPath, session, options.MarginLimit, complete: false);
                }
            }

            await SaveAuditSnapshot(outputPath, session, options.MarginLimit, complete: true);
            Console.WriteLine($"Done in {sw.Elapsed:hh\\:mm\\:ss}, results in {outputPath}");
        }
        else
        {
            foreach (var sentence in MarginMiner.EnumerateSentences(new StringReader(input)))
                session.Process(sentence);

            if (!string.IsNullOrEmpty(options.ParseTestOutput))
                await SaveAuditSnapshot(options.ParseTestOutput, session, options.MarginLimit, complete: true);
        }

        Console.WriteLine($"{session.SentencesTokenized:N0} sentences, {session.Captures:N0} boundary-crossing captures, " +
                          $"{session.DistinctEntries:N0} distinct entries");
        foreach (var f in session.Snapshot(Math.Min(options.MarginLimit, 50)))
            Console.WriteLine($"[x{f.Occurrences}] {f.Entry}  crosses: {f.CrossedTokens}   " +
                              $"with: {Truncate(f.WithDic, 30)}  without: {Truncate(f.WithoutDic, 30)}");
    }

    private static async Task SaveAuditSnapshot(string outputPath, UserDicAuditor.Session session, int limit, bool complete)
    {
        var snapshot = new
        {
            Status = new
            {
                Complete = complete,
                session.SentencesSeen,
                session.SentencesTokenized,
                session.DuplicatesSkipped,
                session.TokenizeErrors,
                session.Captures,
                session.SpacedSentencesCollapsed,
                session.DistinctEntries
            },
            Findings = session.Snapshot(limit)
        };
        var tempPath = outputPath + ".tmp";
        await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(snapshot, MarginJsonOptions));
        File.Move(tempPath, outputPath, overwrite: true);
    }

    private async Task MineMarginsFromFile(string path, CliOptions options)
    {
        const int ReportIntervalSeconds = 15;
        const int SaveIntervalSeconds = 60;

        var totalBytes = new FileInfo(path).Length;
        var outputPath = !string.IsNullOrEmpty(options.ParseTestOutput) ? options.ParseTestOutput : path + ".margins.json";

        Console.WriteLine($"Mining margins from {path} ({totalBytes / 1048576.0:N0} MB, band=[{options.MarginMin},{options.MarginThreshold}), limit={options.MarginLimit})");
        Console.WriteLine($"Streaming pass; snapshot saved to {outputPath} every {SaveIntervalSeconds}s");

        var session = new MarginMiner.Session(options.MarginThreshold, options.MarginMin);
        var sw = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;
        var lastSave = TimeSpan.Zero;

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                                1 << 20, FileOptions.SequentialScan);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 20);

        foreach (var sentence in MarginMiner.EnumerateSentences(reader))
        {
            session.Process(sentence);

            if (session.SentencesSeen % 512 != 0)
                continue;

            var elapsed = sw.Elapsed;
            if ((elapsed - lastReport).TotalSeconds >= ReportIntervalSeconds)
            {
                lastReport = elapsed;
                ReportMiningProgress(session, stream.Position, totalBytes, elapsed);
            }
            if ((elapsed - lastSave).TotalSeconds >= SaveIntervalSeconds)
            {
                lastSave = elapsed;
                await SaveMiningSnapshot(outputPath, session, options.MarginLimit, stream.Position, totalBytes, complete: false);
            }
        }

        sw.Stop();
        ReportMiningProgress(session, totalBytes, totalBytes, sw.Elapsed);
        await SaveMiningSnapshot(outputPath, session, options.MarginLimit, totalBytes, totalBytes, complete: true);

        var findings = session.Snapshot(options.MarginLimit);
        Console.WriteLine();
        Console.WriteLine($"Done in {sw.Elapsed:hh\\:mm\\:ss}: {findings.Count} ambiguity types reported " +
                          $"({session.DistinctTypes:N0} retained, {session.TypesPruned:N0} rare ones pruned), final results in {outputPath}");
        Console.WriteLine();
        PrintTopFindings(findings);
    }

    private static void ReportMiningProgress(MarginMiner.Session session, long bytesRead, long totalBytes, TimeSpan elapsed)
    {
        var mbPerSec = bytesRead / 1048576.0 / Math.Max(1, elapsed.TotalSeconds);
        var eta = bytesRead > 0 ? TimeSpan.FromSeconds((totalBytes - bytesRead) / 1048576.0 / Math.Max(0.001, mbPerSec)) : TimeSpan.Zero;
        Console.WriteLine($"[{100.0 * bytesRead / totalBytes,5:F1}%] {bytesRead / 1048576.0:N0}/{totalBytes / 1048576.0:N0} MB | " +
                          $"{mbPerSec:F2} MB/s | ETA {eta:hh\\:mm\\:ss} | " +
                          $"{session.SentencesSeen:N0} sentences ({session.DuplicatesSkipped:N0} dupes, {session.TokenizeErrors:N0} errors) | " +
                          $"{session.DistinctTypes:N0} types");
    }

    private async Task SaveMiningSnapshot(string outputPath, MarginMiner.Session session, int limit,
                                          long bytesRead, long totalBytes, bool complete)
    {
        var snapshot = new
        {
            Status = new
            {
                Complete = complete,
                PercentComplete = Math.Round(100.0 * bytesRead / totalBytes, 1),
                session.SentencesSeen,
                session.SentencesTokenized,
                session.DuplicatesSkipped,
                session.TokenizeErrors,
                session.DistinctTypes,
                session.TypesPruned,
                session.DedupResets,
                session.SpacedSentencesCollapsed
            },
            Findings = session.Snapshot(limit)
        };

        // write-then-rename so a kill mid-save never corrupts the snapshot
        var tempPath = outputPath + ".tmp";
        await File.WriteAllTextAsync(tempPath, JsonSerializer.Serialize(snapshot, MarginJsonOptions));
        File.Move(tempPath, outputPath, overwrite: true);
    }

    private static void PrintTopFindings(List<MarginMiner.MarginFinding> findings)
    {
        foreach (var f in findings.Take(50))
        {
            Console.WriteLine($"[x{f.Occurrences}, margin {f.MinMargin}] {f.AmbiguousSpan}   e.g. {Truncate(f.Segmentation, 70)}");
        }
        if (findings.Count > 50)
            Console.WriteLine($"... ({findings.Count - 50} more in the JSON output)");
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public async Task RunParserTests(CliOptions options)
    {
        var runner = new DiagnosticTestRunner(context.ContextFactory);
        var result = await runner.RunSegmentationTests();

        Console.WriteLine($"=== Parser Test Results ===");
        Console.WriteLine($"Total: {result.TotalTests}, Passed: {result.Passed}, Failed: {result.Failed}");
        Console.WriteLine();

        if (result.Failures.Count == 0)
        {
            Console.WriteLine("All tests passed!");
            return;
        }

        Console.WriteLine($"=== Failures ({result.Failures.Count}) ===");
        Console.WriteLine();

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };

        foreach (var failure in result.Failures.Take(20))
        {
            Console.WriteLine($"Input: {failure.Input}");
            Console.WriteLine($"Expected: [{string.Join(", ", failure.Expected)}]");
            Console.WriteLine($"Actual:   [{string.Join(", ", failure.Actual)}]");

            if (failure.Analysis != null)
            {
                Console.WriteLine($"Type: {failure.Analysis.Type}");
                Console.WriteLine($"Cause: {failure.Analysis.ProbableCause ?? "Unknown"}");
                if (!string.IsNullOrEmpty(failure.Analysis.SuggestedFix))
                {
                    Console.WriteLine($"Suggested Fix:");
                    Console.WriteLine(failure.Analysis.SuggestedFix);
                }
            }

            Console.WriteLine();
        }

        if (result.Failures.Count > 20)
        {
            Console.WriteLine($"... and {result.Failures.Count - 20} more failures.");
        }

        if (!string.IsNullOrEmpty(options.ParseTestOutput))
        {
            var json = JsonSerializer.Serialize(result, jsonOptions);
            await File.WriteAllTextAsync(options.ParseTestOutput, json);
            Console.WriteLine($"Full diagnostics written to {options.ParseTestOutput}");
        }
    }

    public async Task RunConcurrencySmoke(CliOptions options)
    {
        var dir = options.ConcurrencySmoke!;
        if (!Directory.Exists(dir))
        {
            Console.WriteLine($"Directory not found: {dir}");
            return;
        }

        var files = Directory.GetFiles(dir, "*.txt").OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (files.Count == 0)
        {
            Console.WriteLine($"No .txt files found in: {dir}");
            return;
        }

        var docs = new List<(string name, string text)>();
        foreach (var f in files)
            docs.Add((Path.GetFileName(f), await File.ReadAllTextAsync(f)));

        static string Signature(List<DeckWord> result) =>
            string.Join("|", result.Select(w => $"{w.WordId}:{w.ReadingIndex}:{w.OriginalText}"));

        bool sequential = options.SmokeSequential;
        Console.WriteLine($"=== Concurrency Smoke dump ({docs.Count} files, {(sequential ? "SEQUENTIAL" : "PARALLEL")}) ===");

        var sigs = new ConcurrentDictionary<string, string>();
        var sw = Stopwatch.StartNew();
        if (sequential)
        {
            foreach (var (name, text) in docs)
                sigs[name] = Signature(await Parser.Parser.ParseText(context.ContextFactory, text));
        }
        else
        {
            await Parallel.ForEachAsync(docs,
                new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                async (doc, _) => sigs[doc.name] = Signature(await Parser.Parser.ParseText(context.ContextFactory, doc.text)));
        }
        sw.Stop();

        var output = string.Join("\n", docs.Select(d => $"{d.name}\t{sigs[d.name]}"));
        var path = string.IsNullOrEmpty(options.ParseTestOutput) ? "concurrency-smoke.txt" : options.ParseTestOutput;
        await File.WriteAllTextAsync(path, output);
        Console.WriteLine($"Parsed {docs.Count} files in {sw.ElapsedMilliseconds}ms; signatures → {path}");
    }

    public async Task MeasureHints(CliOptions options)
    {
        var dir = options.MeasureHints!;
        if (!Directory.Exists(dir))
        {
            Console.WriteLine($"Directory not found: {dir}");
            return;
        }

        var epubs = Directory.GetFiles(dir, "*.epub").OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (epubs.Count == 0)
        {
            Console.WriteLine($"No .epub files found in: {dir}");
            return;
        }

        var extractor = new EbookExtractor();
        await Parser.Parser.ParseText(context.ContextFactory, "これはテストです。"); // JIT/runtime warmup

        async Task<long> TimeMinAsync(string text, int runs)
        {
            long best = long.MaxValue;
            for (int r = 0; r < runs; r++)
            {
                var sw = Stopwatch.StartNew();
                await Parser.Parser.ParseText(context.ContextFactory, text);
                sw.Stop();
                best = Math.Min(best, sw.ElapsedMilliseconds);
            }
            return best;
        }

        Console.WriteLine("=== Furigana hint cost (FindMatchingHint) — with-hints vs clean delta ===");
        Console.WriteLine("(both paths tokenize the same clean text; delta = hint extraction + FindMatchingHint 3x/token + FuriganaHintScorer)");
        Console.WriteLine();

        foreach (var epub in epubs)
        {
            var name = Path.GetFileName(epub);
            string annotated;
            try { annotated = await extractor.ExtractTextFromEbook(epub); }
            catch (Exception e) { Console.WriteLine($"{name}: extract failed: {e.Message}"); continue; }

            if (string.IsNullOrEmpty(annotated)) { Console.WriteLine($"{name}: empty extraction"); continue; }

            var (clean, hints) = FuriganaHintExtractor.Extract(annotated);
            var tokens = await Parser.Parser.ParseText(context.ContextFactory, clean); // also warms DeckWordCache for both paths

            // Worst case: ruby on every kanji run (graded readers / children's books). Reading value is
            // irrelevant to FindMatchingHint's scan cost — only the hint count/offsets matter.
            var dense = System.Text.RegularExpressions.Regex.Replace(clean, "[一-鿿々]+", "{$0'か}");
            var denseHints = FuriganaHintExtractor.Extract(dense).Hints.Length;

            long noHintsMs = await TimeMinAsync(clean, 3);
            long withHintsMs = await TimeMinAsync(annotated, 3);
            long denseMs = await TimeMinAsync(dense, 3);

            double hintsPerKToken = tokens.Count > 0 ? hints.Length / (tokens.Count / 1000.0) : 0;
            Console.WriteLine($"{name}");
            Console.WriteLine($"   chars={clean.Length:N0}  tokens={tokens.Count:N0}  real-hints={hints.Length:N0} ({hintsPerKToken:N0}/Ktoken)  dense-hints={denseHints:N0}");
            Console.WriteLine($"   clean={noHintsMs:N0}ms  realHints={withHintsMs:N0}ms (Δ{withHintsMs - noHintsMs:+0;-0}ms)  denseHints={denseMs:N0}ms (Δ{denseMs - noHintsMs:+0;-0}ms, {(noHintsMs > 0 ? 100.0 * (denseMs - noHintsMs) / noHintsMs : 0):N0}%)");
            Console.WriteLine();
        }
    }

    public async Task RunFormTests(CliOptions options)
    {
        var runner = new DiagnosticTestRunner(context.ContextFactory);
        var result = await runner.RunFormSelectionTests();

        Console.WriteLine($"=== Form Selection Test Results ===");
        Console.WriteLine($"Total: {result.TotalTests}, Passed: {result.Passed}, Failed: {result.Failed}");
        Console.WriteLine();

        if (result.Failures.Count == 0)
        {
            Console.WriteLine("All tests passed!");
            return;
        }

        Console.WriteLine($"=== Failures ({result.Failures.Count}) ===");
        Console.WriteLine();

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };

        foreach (var failure in result.Failures.Take(20))
        {
            Console.WriteLine($"Input: {failure.Input}");
            Console.WriteLine($"Expected: token='{failure.ExpectedToken}' wordId={failure.ExpectedWordId} readingIndex={failure.ExpectedReadingIndex}");
            Console.WriteLine($"Actual:   {(failure.ActualWordId.HasValue ? $"wordId={failure.ActualWordId} readingIndex={failure.ActualReadingIndex}" : "token not found in results")}");
            Console.WriteLine($"Reason: {failure.Reason}");
            Console.WriteLine();
        }

        if (result.Failures.Count > 20)
        {
            Console.WriteLine($"... and {result.Failures.Count - 20} more failures.");
        }

        if (!string.IsNullOrEmpty(options.ParseTestOutput))
        {
            var json = JsonSerializer.Serialize(result, jsonOptions);
            await File.WriteAllTextAsync(options.ParseTestOutput, json);
            Console.WriteLine($"Full diagnostics written to {options.ParseTestOutput}");
        }
    }

    public async Task SearchWord(string query)
    {
        await using var context1 = await context.ContextFactory.CreateDbContextAsync();

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };

        if (int.TryParse(query, out int wordId))
        {
            var word = await context1.JMDictWords
                .Include(w => w.Definitions)
                .Include(w => w.Forms)
                .FirstOrDefaultAsync(w => w.WordId == wordId);

            if (word == null)
            {
                Console.WriteLine($"No word found with WordId: {wordId}");
                return;
            }

            PrintWord(word);
            return;
        }

        var words = await context1.JMDictWords
            .Include(w => w.Definitions)
            .Include(w => w.Forms)
            .Where(w => w.Forms.Any(f => f.Text == query))
            .Take(20)
            .ToListAsync();

        if (words.Count == 0)
        {
            Console.WriteLine($"No words found with reading: {query}");
            return;
        }

        Console.WriteLine($"Found {words.Count} word(s) matching '{query}':");
        Console.WriteLine();

        foreach (var word in words)
        {
            PrintWord(word);
            Console.WriteLine("---");
        }
    }

    public async Task ResolveReading(string query)
    {
        var pairs = new List<(string Word, string Reading)>();
        foreach (var entry in query.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var open = entry.IndexOf('[');
            if (open > 0 && entry.EndsWith("]"))
                pairs.Add((entry[..open], entry[(open + 1)..^1].Trim()));
            else
                pairs.Add((entry, ""));
        }

        var resolved = await Parser.Parser.GetWordsDirectLookupByReading(context.ContextFactory, pairs);

        foreach (var (word, reading) in pairs)
        {
            if (!resolved.TryGetValue((word, reading), out var hit))
            {
                Console.WriteLine($"{word}[{reading}] -> unresolved");
                continue;
            }

            Console.WriteLine($"{word}[{reading}] -> WordId {hit.WordId}, ReadingIndex {hit.ReadingIndex}, reading {hit.SudachiReading}");
        }
    }

    public async Task SearchLookup(string query)
    {
        await using var context1 = await context.ContextFactory.CreateDbContextAsync();

        var hiraganaQuery = JapaneseTextHelper.ToHiragana(query);

        var lookups = await context1.Lookups
            .Where(l => l.LookupKey == query || l.LookupKey == hiraganaQuery)
            .ToListAsync();

        if (lookups.Count == 0)
        {
            Console.WriteLine($"No lookups found for: {query}");
            if (hiraganaQuery != query)
                Console.WriteLine($"Also tried hiragana: {hiraganaQuery}");
            return;
        }

        Console.WriteLine($"Found {lookups.Count} lookup(s) for '{query}':");
        Console.WriteLine();

        var wordIds = lookups.Select(l => l.WordId).Distinct().ToList();
        Console.WriteLine($"WordIds: [{string.Join(", ", wordIds)}]");
        Console.WriteLine();

        var words = await context1.JMDictWords
            .Include(w => w.Definitions)
            .Where(w => wordIds.Contains(w.WordId))
            .ToListAsync();

        foreach (var word in words)
        {
            PrintWord(word);
            Console.WriteLine("---");
        }
    }

    public async Task ScanConfidence(CliOptions options)
    {
        if (string.IsNullOrEmpty(options.Input))
        {
            Console.WriteLine("--scan-confidence requires --input <corpus.txt>");
            return;
        }

        if (!File.Exists(options.Input))
        {
            Console.WriteLine($"File not found: {options.Input}");
            return;
        }

        var threshold = options.Threshold;
        var lines = await File.ReadAllLinesAsync(options.Input);
        var events = new List<object>();
        int totalTokens = 0, lowConfidenceCount = 0;

        Console.WriteLine($"Scanning {lines.Length} lines with threshold={threshold}...");

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            var diagnostics = new ParserDiagnostics { InputText = line };
            await Jiten.Parser.Parser.ParseText(context.ContextFactory, line, diagnostics: diagnostics);

            totalTokens += diagnostics.Results.Count;
            var lowConf = diagnostics.GetLowConfidenceResults(threshold).ToList();
            lowConfidenceCount += lowConf.Count;

            foreach (var result in lowConf)
            {
                var best = result.Candidates.FirstOrDefault(c => c.IsSelected);
                var second = result.Candidates.Where(c => !c.IsSelected).OrderByDescending(c => c.TotalScore).FirstOrDefault();

                events.Add(new
                {
                    surface = result.Text,
                    sentence = line,
                    bestWordId = result.WordId,
                    bestScore = best?.TotalScore,
                    secondWordId = second?.WordId,
                    secondScore = second?.TotalScore,
                    margin = result.MarginToSecond,
                    confidenceLevel = result.ConfidenceLevel
                });
            }
        }

        Console.WriteLine($"Scanned {totalTokens} tokens across {lines.Length} lines, found {lowConfidenceCount} low-confidence (threshold={threshold}).");

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };
        var json = JsonSerializer.Serialize(events, jsonOptions);

        if (!string.IsNullOrEmpty(options.ParseTestOutput))
        {
            await File.WriteAllTextAsync(options.ParseTestOutput, json);
            Console.WriteLine($"Results written to {options.ParseTestOutput}");
        }
        else
        {
            Console.WriteLine(json);
        }
    }

    /// Every merged/conjugated token must carry a deconjugation chain.
    /// Flags tokens whose OriginalText matches none of the resolved word's forms (i.e. the
    /// surface is inflected or beam-merged) while Conjugations is empty — each hit is a
    /// subsidiary-verb merge with no deconjugator.json counterpart (e.g. ~て下さる before fix).
    public async Task AuditConjugations(CliOptions options)
    {
        if (string.IsNullOrEmpty(options.Input))
        {
            Console.WriteLine("--audit-conjugations requires --input <corpus.txt>");
            return;
        }

        if (!File.Exists(options.Input))
        {
            Console.WriteLine($"File not found: {options.Input}");
            return;
        }

        var lines = await File.ReadAllLinesAsync(options.Input);
        Console.WriteLine($"Auditing {lines.Length} lines...");

        // (wordId, originalText) → (count, example sentence)
        var suspects = new Dictionary<(int WordId, string Surface), (int Count, string Example)>();
        int totalTokens = 0;

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            var words = await Jiten.Parser.Parser.ParseText(context.ContextFactory, line);
            foreach (var word in words)
            {
                totalTokens++;
                if (word.Conjugations is { Count: > 0 }) continue;
                if (string.IsNullOrEmpty(word.OriginalText) || word.OriginalText.Length < 2) continue;

                // ParseText does not populate Occurrences (that happens in the deck path),
                // so count each appearance as 1 to make the ranking meaningful.
                var key = (word.WordId, word.OriginalText);
                suspects[key] = suspects.TryGetValue(key, out var prev)
                    ? (prev.Count + Math.Max(1, word.Occurrences), prev.Example)
                    : (Math.Max(1, word.Occurrences), line);
            }
        }

        // Resolve forms in one batch and keep only tokens whose surface matches no form
        // (raw or kana-fold) — those are merged/inflected surfaces missing their chain.
        var wordIds = suspects.Keys.Select(k => k.WordId).Distinct().ToList();
        var formsByWord = new Dictionary<int, List<string>>();
        await using (var ctx = await context.ContextFactory.CreateDbContextAsync())
        {
            var rows = await ctx.JMDictWords.AsNoTracking()
                                .Where(w => wordIds.Contains(w.WordId))
                                .Select(w => new { w.WordId, Forms = w.Forms.Select(f => f.Text).ToList() })
                                .ToListAsync();
            foreach (var row in rows)
                formsByWord[row.WordId] = row.Forms;
        }

        static string Fold(string s) => KanaNormalizer.Normalize(JapaneseTextHelper.ToHiragana(s));

        var findings = suspects
                       .Where(kv =>
                       {
                           if (!formsByWord.TryGetValue(kv.Key.WordId, out var forms)) return true;
                           var surface = kv.Key.Surface;
                           var surfaceFold = Fold(surface);
                           bool matches = forms.Any(f => f == surface || Fold(f) == surfaceFold);
                           // Form + な/に attachments (na-adjectives/adverbs) are not missing chains
                           if (!matches && surface.Length > 1 && (surface[^1] == 'な' || surface[^1] == 'に'))
                           {
                               var stripped = surface[..^1];
                               var strippedFold = Fold(stripped);
                               matches = forms.Any(f => f == stripped || Fold(f) == strippedFold);
                           }
                           return !matches;
                       })
                       .OrderByDescending(kv => kv.Value.Count)
                       .Select(kv => new
                       {
                           surface = kv.Key.Surface,
                           wordId = kv.Key.WordId,
                           occurrences = kv.Value.Count,
                           // "elongation" = surface is just a base form + a trailing long-vowel mark
                           // (RepairVowelElongation gap, not a missing deconjugator rule); "gap" = genuine.
                           category = kv.Key.Surface.EndsWith('ー') ? "elongation" : "gap",
                           example = kv.Value.Example,
                           forms = formsByWord.GetValueOrDefault(kv.Key.WordId)
                       })
                       .ToList();

        Console.WriteLine($"Scanned {totalTokens} tokens; {findings.Count} merged-surface tokens with empty Conjugations.");

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };
        var json = JsonSerializer.Serialize(findings, jsonOptions);

        if (!string.IsNullOrEmpty(options.ParseTestOutput))
        {
            await File.WriteAllTextAsync(options.ParseTestOutput, json);
            Console.WriteLine($"Results written to {options.ParseTestOutput}");
        }
        else
        {
            Console.WriteLine(json);
        }
    }

    /// Dumps every token's (WordId, ReadingIndex, Conjugations) for a corpus, one token per line,
    /// for exact before/after diffing of output-identical refactors. Deterministic line order.
    public async Task SnapshotTokens(CliOptions options)
    {
        if (string.IsNullOrEmpty(options.Input) || !File.Exists(options.Input))
        {
            Console.WriteLine("--snapshot-tokens requires an existing --input <corpus.txt>");
            return;
        }

        var lines = await File.ReadAllLinesAsync(options.Input);
        Console.WriteLine($"Snapshotting {lines.Length} lines...");

        var sb = new StringBuilder();
        int lineNo = 0, tokenCount = 0;
        foreach (var line in lines)
        {
            lineNo++;
            if (string.IsNullOrWhiteSpace(line)) continue;

            var words = await Jiten.Parser.Parser.ParseText(context.ContextFactory, line);
            int idx = 0;
            foreach (var w in words)
            {
                var conj = w.Conjugations is { Count: > 0 } ? string.Join(",", w.Conjugations) : "";
                sb.Append(lineNo).Append('\t').Append(idx++).Append('\t')
                  .Append(w.WordId).Append('\t').Append(w.ReadingIndex).Append('\t').Append(conj).Append('\n');
                tokenCount++;
            }
        }

        var outPath = string.IsNullOrEmpty(options.ParseTestOutput) ? "token_snapshot.tsv" : options.ParseTestOutput;
        await File.WriteAllTextAsync(outPath, sb.ToString());
        Console.WriteLine($"Wrote {tokenCount} tokens to {outPath}");
    }

    public async Task DumpTokens(CliOptions options)
    {
        if (!Directory.Exists(options.DumpTokens))
        {
            Console.WriteLine("--dump-tokens requires an existing folder of .txt files");
            return;
        }

        var files = Directory.GetFiles(options.DumpTokens, "*.txt").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        var outPath = string.IsNullOrEmpty(options.ParseTestOutput) ? "tokens.tsv" : options.ParseTestOutput;
        var sw = Stopwatch.StartNew();
        long tokenCount = 0;

        var deckFolders = Directory.GetDirectories(options.DumpTokens).OrderBy(d => d, StringComparer.Ordinal).ToArray();
        if (files.Length == 0 && deckFolders.Length > 0)
        {
            await DumpDeckTokens(deckFolders, outPath);
            return;
        }

        await using var writer = new StreamWriter(outPath, false, new UTF8Encoding(false));
        await using var choiceWriter = new StreamWriter(outPath + TokenDiff.ChoicesSuffix, false, new UTF8Encoding(false));
        foreach (var file in files)
        {
            var lines = await File.ReadAllLinesAsync(file);
            var parsed = new List<ParsedOccurrence>?[lines.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, lines.Length), async (n, _) =>
            {
                if (string.IsNullOrWhiteSpace(lines[n]))
                    return;

                var occurrences = new List<ParsedOccurrence>();
                await Jiten.Parser.Parser.ParseText(context.ContextFactory, lines[n], occurrenceSink: occurrences);
                parsed[n] = occurrences;
                Interlocked.Add(ref tokenCount, occurrences.Count);
            });

            await WriteDumpHeader(writer, choiceWriter, Path.GetFileName(file));
            foreach (var occurrences in parsed)
                if (occurrences != null)
                    await WriteDumpLine(writer, choiceWriter, occurrences);
        }

        Console.WriteLine($"Wrote {tokenCount:N0} tokens from {files.Length} files to {outPath} in {sw.Elapsed.TotalSeconds:N0} s");
    }

    private static async Task WriteDumpHeader(StreamWriter tokens, StreamWriter choices, string name)
    {
        await tokens.WriteLineAsync("## " + name);
        await choices.WriteLineAsync("## " + name);
    }

    private static async Task WriteDumpLine(StreamWriter tokens, StreamWriter choices, List<ParsedOccurrence> occurrences)
    {
        await tokens.WriteLineAsync(string.Join('\t', occurrences.Select(o => $"{o.WordId}:{o.ReadingIndex}:{o.Surface}")));
        await choices.WriteLineAsync(string.Join('\t', occurrences.Select(o => TokenDiff.Label(o.Choice, o.ShapedBy))));
    }

    private const string MediaTypeFileName = "mediatype";

    /// <summary>Subtitle-style decks are parsed from assembled sentences, so the tokens only line up with this text, not with the input files.</summary>
    private static async Task WriteSpeechTexts(MediaType? mediaType, List<string> texts, string[] files, string folder)
    {
        Func<string, string>? assemble = mediaType switch
        {
            MediaType.YouTube => t => YouTubeSpeechText.Prepare(t, SpeechBoundaryModel.YouTube).Text,
            { } type when MediaTypes.IsSubtitleSpeech(type) => t => SpeechTextAssembler.Prepare(t, null, SpeechBoundaryModel.Default).Text,
            _ => null
        };
        if (assemble == null)
            return;

        Directory.CreateDirectory(folder);
        for (int i = 0; i < files.Length; i++)
            await File.WriteAllTextAsync(Path.Combine(folder, Path.GetFileName(files[i])), assemble(texts[i]));
    }

    /// <summary>Deck-level rules (name discovery) only run here: each folder is parsed as one deck, as the media type named in its "mediatype" file, one output line per file, discovered names in a .names.tsv beside it.</summary>
    private async Task DumpDeckTokens(string[] deckFolders, string outPath)
    {
        Jiten.Parser.Parser.NameDiscoveryEnabled = Environment.GetEnvironmentVariable("JITEN_NO_NAME_DISCOVERY") == null;

        var sw = Stopwatch.StartNew();
        long tokenCount = 0;
        await using var writer = new StreamWriter(outPath, false, new UTF8Encoding(false));
        await using var choiceWriter = new StreamWriter(outPath + TokenDiff.ChoicesSuffix, false, new UTF8Encoding(false));
        await using var nameWriter = new StreamWriter(outPath + ".names.tsv", false, new UTF8Encoding(false));
        foreach (var folder in deckFolders)
        {
            var files = Directory.GetFiles(folder, "*.txt").OrderBy(f => f, StringComparer.Ordinal).ToArray();
            if (files.Length == 0)
                continue;

            var texts = new List<string>(files.Length);
            foreach (var file in files)
                texts.Add(await File.ReadAllTextAsync(file));

            var mediaTypePath = Path.Combine(folder, MediaTypeFileName);
            MediaType? mediaType = File.Exists(mediaTypePath)
                ? Enum.Parse<MediaType>((await File.ReadAllTextAsync(mediaTypePath)).Trim(), ignoreCase: true)
                : null;
            await WriteSpeechTexts(mediaType, texts, files, Path.Combine(outPath + ".speech", Path.GetFileName(folder)));

            var sink = new List<List<ParsedOccurrence>>();
            var discoveredNames = new HashSet<string>();
            await Jiten.Parser.Parser.ParseTextsToDeck(context.ContextFactory, texts, storeRawText: false, predictDifficulty: false, mediatype: mediaType ?? MediaType.Novel,
                                                       occurrenceSink: sink, discoveredNames: discoveredNames);
            await nameWriter.WriteLineAsync($"{Path.GetFileName(folder)}	{string.Join('	', discoveredNames.Order(StringComparer.Ordinal))}");

            for (int i = 0; i < files.Length && i < sink.Count; i++)
            {
                await WriteDumpHeader(writer, choiceWriter, $"{Path.GetFileName(folder)}/{Path.GetFileName(files[i])}");
                await WriteDumpLine(writer, choiceWriter, sink[i]);
                tokenCount += sink[i].Count;
            }
        }

        Console.WriteLine($"Wrote {tokenCount:N0} tokens from {deckFolders.Length} decks to {outPath} in {sw.Elapsed.TotalSeconds:N0} s");
    }

    public async Task WarmJmDictCache()
    {
        var sw = Stopwatch.StartNew();
        Console.WriteLine("Warming JMDict Redis cache...");
        await Parser.Parser.WaitForJmDictPrefillAsync(context.ContextFactory);
        Console.WriteLine($"JMDict Redis cache ready in {sw.ElapsedMilliseconds:N0} ms");
    }

    public async Task FlushRedisCache()
    {
        var redisConnectionString = context.Configuration.GetConnectionString("Redis");
        if (string.IsNullOrEmpty(redisConnectionString))
        {
            Console.WriteLine("Redis connection string not found in configuration.");
            return;
        }

        try
        {
            var connection = await ConnectionMultiplexer.ConnectAsync(redisConnectionString);
            var deleted = await DictionaryCachePurge.PurgeAsync(connection);
            await connection.CloseAsync();

            Console.WriteLine($"Purged {deleted:N0} dictionary and parser cache keys from Redis.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to purge Redis caches: {ex.Message}");
        }
    }

    private static void PrintWord(JmDictWord word)
    {
        Console.WriteLine($"WordId: {word.WordId}");
        var orderedForms = word.Forms.OrderBy(f => f.ReadingIndex).ToList();
        Console.WriteLine($"Readings: [{string.Join(", ", orderedForms.Select(f => f.Text))}]");
        Console.WriteLine($"FormTypes: [{string.Join(", ", orderedForms.Select(f => f.FormType))}]");
        Console.WriteLine($"PartsOfSpeech: [{string.Join(", ", word.PartsOfSpeech)}]");
        Console.WriteLine($"PitchAccents: [{string.Join(", ", word.PitchAccents ?? [])}]");
        Console.WriteLine($"FormPitchAccents: [{string.Join(", ", orderedForms.Select(f => f.PitchAccents == null ? "-" : $"[{string.Join(",", f.PitchAccents)}]"))}]");
        Console.WriteLine($"Priorities: [{string.Join(", ", word.Priorities ?? [])}]");
        Console.WriteLine($"Origin: {word.Origin}");

        if (word.Definitions?.Count > 0)
        {
            Console.WriteLine("Definitions:");
            foreach (var def in word.Definitions.Take(3))
            {
                var posStr = def.PartsOfSpeech.Count > 0 ? string.Join(", ", def.PartsOfSpeech) : "";
                var meanings = def.EnglishMeanings.Count > 0 ? string.Join("; ", def.EnglishMeanings) : "(no English)";
                Console.WriteLine($"  [{posStr}] {meanings}");
            }
        }
    }
}

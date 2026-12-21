using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser;
using Jiten.Parser.NameDiscovery;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Cli.Commands;

public partial class NameDiscoveryCommands(CliContext context)
{
    private const int SampleSeed = 20261220;
    private const int MaxDeckChars = 250_000;
    private const int MinDeckChars = 8_000;

    /// <summary>Test decks are also scored on their opening slice, the size of text the reader parses at once.</summary>
    private const int ReaderSliceChars = 80_000;
    private const int MinCharsForReaderSlice = 90_000;

    [GeneratedRegex(@"^\[[^\]]+\]\s*")]
    private static partial Regex AuthorPrefixRegex();

    [GeneratedRegex(@"^(?:劇場版|映画|特別編|新約|創約|続・|真・|超・|OVA|OAD|SP)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex MediaPrefixRegex();

    [GeneratedRegex(@"[\s　]*(?:[0-9０-９一二三四五六七八九十]+巻?|第?[0-9０-９]+期|Season\s*\d+|Part\s*\d+|S\d+|II|III|IV|V|VI|Ⅱ|Ⅲ|Ⅳ|上|中|下|\([^)]*\)|（[^）]*）|【[^】]*】|\[[^\]]*\])+$", RegexOptions.IgnoreCase)]
    private static partial Regex VolumeSuffixRegex();

    [GeneratedRegex(@"[\s　・：:―\-~～!！?？「」『』]+")]
    private static partial Regex TitlePunctRegex();

    public Task BuildFranchiseDfCacheCommand(string outPath, string? prodFranchisesCsv = null) =>
        FranchiseSpanDfCache.BuildAndSaveAsync(context.ContextFactory, outPath,
                                               extraFranchiseMembers: ReadFranchiseMembersCsv(prodFranchisesCsv),
                                               log: Console.WriteLine);

    public async Task Export(CliOptions options)
    {
        var outDir = options.ExportNameCandidates!;
        Directory.CreateDirectory(outDir);

        var sw = Stopwatch.StartNew();
        Console.WriteLine($"[NameDiscovery] Loading NameLexicon from DB...");
        var lexicon = await NameLexicon.LoadFromDbAsync(context.ContextFactory);
        Console.WriteLine($"  Loaded lexicon: exactKata={lexicon.ExactKatakana.Count:N0}, readKata={lexicon.ReadingKatakana.Count:N0}, " +
                          $"jmKanji={lexicon.JmDictKanji.Count:N0}, jmnPerson={lexicon.JmnPersonSpans.Count:N0} ({sw.Elapsed.TotalSeconds:F1}s)");

        var phonotactics = !string.IsNullOrEmpty(options.NameCandidatesPhonotactics) && File.Exists(options.NameCandidatesPhonotactics)
            ? NamePhonotactics.Load(options.NameCandidatesPhonotactics)
            : NamePhonotactics.Empty;
        Console.WriteLine($"  Phonotactics loaded: {(phonotactics == NamePhonotactics.Empty ? "EMPTY" : options.NameCandidatesPhonotactics)}");

        var (parentMeta, parentToFranchise) = await BuildThreeTierFranchisesAsync(options.NameCandidatesFranchises);
        Console.WriteLine($"  3-tier franchises: {parentMeta.Count:N0} parent decks -> {parentToFranchise.Values.Distinct().Count():N0} franchises ({sw.Elapsed.TotalSeconds:F1}s)");

        var dfPath = Path.Combine(outDir, "franchise_df.bin");
        FranchiseSpanDfCache dfCache;
        if (File.Exists(dfPath))
        {
            Console.WriteLine($"  Loading existing {dfPath}...");
            dfCache = FranchiseSpanDfCache.Load(dfPath);
        }
        else
        {
            dfCache = await FranchiseSpanDfCache.BuildAndSaveAsync(context.ContextFactory, dfPath, lexicon,
                                                                   ReadFranchiseMembersCsv(options.NameCandidatesFranchises),
                                                                   Console.WriteLine);
        }
        Console.WriteLine($"  FranchiseSpanDfCache ready: {dfCache.TotalFranchises:N0} franchises ({sw.Elapsed.TotalSeconds:F1}s)");

        var curatedByDeck = await LoadCuratedNamesAsync(options.NameCandidatesCurated);
        Console.WriteLine($"  Curated decks: {curatedByDeck.Count:N0}");

        int targetTotal = Math.Max(50, options.NameCandidatesDecks);
        var sampled = SampleDecks(parentMeta, parentToFranchise, curatedByDeck, targetTotal);
        Console.WriteLine($"  Sampled {sampled.Count:N0} unique-franchise decks ({string.Join(", ", sampled.GroupBy(s => s.MediaType).Select(g => $"{g.Key}={g.Count()}"))})");

        await Parser.Parser.TokenizeForNameDiscoveryAsync(context.ContextFactory, ["テスト文です。"]);

        var tsvPath = Path.Combine(outDir, "candidates.tsv");
        var vecPath = Path.Combine(outDir, "ctx_vecs.f16");
        await using var tsvWriter = new StreamWriter(tsvPath, false, new UTF8Encoding(false));
        await using var vecStream = File.Create(vecPath);

        var headerCols = new[] { "deck_id", "franchise", "media_type", "title", "split", "span", "raw_cnt", "is_curated", "has_anchor", "total_hon" }
            .Concat(NameDiscoveryModel.FeatureNames)
            .Concat(["snip1", "snip2"]);
        await tsvWriter.WriteLineAsync(string.Join('\t', headerCols));

        var writeLock = new object();
        int done = 0;
        long totalRows = 0;
        int maxDop = Math.Max(2, Environment.ProcessorCount / 2);

        await Parallel.ForEachAsync(sampled, new ParallelOptions { MaxDegreeOfParallelism = maxDop }, async (deck, ct) =>
        {
            string split = SplitOf(deck.FranchiseKey);
            string text = await LoadParentTextAsync(deck.DeckId, MaxDeckChars, ct);
            if (text.Length < MinDeckChars)
                return;

            var localRows = new List<(string Line, float[] Vec)>();
            await ExtractForSliceAsync(deck, text, split, lexicon, phonotactics, dfCache, curatedByDeck, localRows);

            if (split == "test" && deck.MediaType is MediaType.Novel or MediaType.VisualNovel && text.Length >= MinCharsForReaderSlice)
            {
                await ExtractForSliceAsync(deck, text[..ReaderSliceChars], "test_reader80k", lexicon, phonotactics, dfCache, curatedByDeck, localRows);
            }

            if (localRows.Count > 0)
            {
                lock (writeLock)
                {
                    Span<byte> halfBuf = stackalloc byte[128 * 2];
                    foreach (var (line, vec) in localRows)
                    {
                        tsvWriter.WriteLine(line);
                        for (int v = 0; v < 128; v++)
                            BinaryPrimitives.WriteHalfLittleEndian(halfBuf[(v * 2)..], (Half)(v < vec.Length ? vec[v] : 0f));
                        vecStream.Write(halfBuf);
                    }
                    totalRows += localRows.Count;
                }
            }

            int d = Interlocked.Increment(ref done);
            if (d % 100 == 0 || d == sampled.Count)
                Console.WriteLine($"  Exported {d}/{sampled.Count} decks -> {totalRows:N0} rows ({sw.Elapsed.TotalSeconds:F1}s)");
        });

        Console.WriteLine($"[NameDiscovery] Export complete: {totalRows:N0} rows -> {tsvPath} ({sw.Elapsed.TotalSeconds:F1}s)");
    }

    /// <summary>A naming anchor is what labels an uncurated span as a name, so train and valid rows are written from features computed without those occurrences.</summary>
    private async Task ExtractForSliceAsync(
        DeckRecord deck,
        string text,
        string split,
        NameLexicon lexicon,
        NamePhonotactics phonotactics,
        FranchiseSpanDfCache dfCache,
        Dictionary<int, HashSet<string>> curatedByDeck,
        List<(string Line, float[] Vec)> sink)
    {
        var batched = await Parser.Parser.TokenizeForNameDiscoveryAsync(context.ContextFactory, [text], deck.MediaType);
        var curated = curatedByDeck.GetValueOrDefault(deck.DeckId);

        var unmasked = NameCandidateExtractor.Extract(batched, lexicon, phonotactics, dfCache);
        Dictionary<string, ExtractedNameCandidate>? maskedAnchorMap = null;
        if (split is "train" or "valid" && unmasked.Any(c => c.HasNamingAnchor && (curated == null || !curated.Contains(c.Span))))
        {
            var masked = NameCandidateExtractor.Extract(batched, lexicon, phonotactics, dfCache, maskAnchors: true);
            maskedAnchorMap = masked.ToDictionary(c => $"{(int)c.Class}|{c.Span}", StringComparer.Ordinal);
        }

        string cleanTitle = SanitizeTsv(deck.Title.Length > 40 ? deck.Title[..40] : deck.Title);
        foreach (var cand in unmasked)
        {
            bool isCurated = curated != null && curated.Contains(cand.Span);
            var emitted = cand;
            if (!isCurated && cand.HasNamingAnchor && maskedAnchorMap != null)
            {
                if (!maskedAnchorMap.TryGetValue($"{(int)cand.Class}|{cand.Span}", out var mCand))
                    continue;
                emitted = mCand with { HasNamingAnchor = true, TotalHonorifics = cand.TotalHonorifics, RawCount = cand.RawCount };
            }

            var sb = new StringBuilder(512);
            sb.Append(deck.DeckId).Append('\t')
              .Append(SanitizeTsv(deck.FranchiseKey)).Append('\t')
              .Append((int)deck.MediaType).Append('\t')
              .Append(cleanTitle).Append('\t')
              .Append(split).Append('\t')
              .Append(SanitizeTsv(emitted.Span)).Append('\t')
              .Append(emitted.RawCount).Append('\t')
              .Append(isCurated ? '1' : '0').Append('\t')
              .Append(emitted.HasNamingAnchor ? '1' : '0').Append('\t')
              .Append(emitted.TotalHonorifics);

            foreach (var f in emitted.Features)
            {
                sb.Append('\t');
                if (double.IsNaN(f))
                    sb.Append("NaN");
                else
                    sb.Append(f.ToString("G6", CultureInfo.InvariantCulture));
            }

            sb.Append('\t').Append(SanitizeTsv(emitted.Snippet1))
              .Append('\t').Append(SanitizeTsv(emitted.Snippet2));

            sink.Add((sb.ToString(), emitted.ContextVector));
        }
    }

    public void Parity(string modelPath)
    {
        var model = NameDiscoveryModel.Load(modelPath);
        var parityPath = Path.ChangeExtension(modelPath, null) + ".parity.tsv";
        var lines = File.ReadAllLines(parityPath);
        var header = lines[0].Split('\t');
        int featCount = NameDiscoveryModel.FeatureNames.Length;
        int probCol = Array.IndexOf(header, "prob");
        if (probCol < 0)
            throw new InvalidDataException($"Missing 'prob' column in {parityPath}");

        var rows = new List<(double[] Feats, double Expected)>(lines.Length - 1);
        for (int i = 1; i < lines.Length; i++)
        {
            var cols = lines[i].Split('\t');
            var feats = new double[featCount];
            for (int f = 0; f < featCount; f++)
            {
                feats[f] = cols[f].Equals("NaN", StringComparison.OrdinalIgnoreCase) || cols[f].Length == 0
                    ? double.NaN
                    : double.Parse(cols[f], CultureInfo.InvariantCulture);
            }
            double exp = double.Parse(cols[probCol], CultureInfo.InvariantCulture);
            rows.Add((feats, exp));
        }

        double maxDiff = 0;
        foreach (var (feats, expected) in rows)
            maxDiff = Math.Max(maxDiff, Math.Abs(model.Predict(feats) - expected));

        const int Rounds = 20;
        double sink = 0;
        var sw = Stopwatch.StartNew();
        for (int r = 0; r < Rounds; r++)
            foreach (var (feats, _) in rows)
                sink += model.Predict(feats);
        sw.Stop();

        double usPerRow = sw.Elapsed.TotalMicroseconds / (Rounds * Math.Max(1, rows.Count));
        Console.WriteLine($"[NameDiscovery Parity] rows={rows.Count:N0}, max |py - cs| = {maxDiff:E3}, speed = {usPerRow:F2} µs/span (sink={sink:F2})");
        if (maxDiff > 1e-6)
            throw new InvalidOperationException($"Parity check FAILED: maxDiff={maxDiff:E3} > 1e-6");
    }

    private sealed record DeckRecord(int DeckId, string Title, MediaType MediaType, int CharacterCount, string FranchiseKey);

    /// <summary>Clusters decks the way <see cref="FranchiseSpanDfCache.BuildAndSaveAsync"/> does, so the train, valid and test splits never share a franchise.</summary>
    private async Task<(Dictionary<int, (string Title, MediaType MediaType, int Chars)> Parents,
                        Dictionary<int, string> ParentToFranchise)> BuildThreeTierFranchisesAsync(string? prodFranchisesCsv = null)
    {
        await using var ctx = await context.ContextFactory.CreateDbContextAsync();

        var decks = await ctx.Decks
            .AsNoTracking()
            .Select(d => new { d.DeckId, d.ParentDeckId, d.OriginalTitle, d.MediaType, d.CharacterCount })
            .ToListAsync();

        var parents = new Dictionary<int, (string Title, MediaType MediaType, int Chars)>();
        var deckToParent = new Dictionary<int, int>(decks.Count);

        foreach (var d in decks)
        {
            if (d.ParentDeckId == null)
            {
                parents[d.DeckId] = (d.OriginalTitle ?? "", d.MediaType, d.CharacterCount);
                deckToParent[d.DeckId] = d.DeckId;
            }
            else
            {
                deckToParent[d.DeckId] = d.ParentDeckId.Value;
            }
        }

        foreach (var id in deckToParent.Keys.ToList())
        {
            int p = deckToParent[id];
            while (deckToParent.TryGetValue(p, out int next) && next != p)
                p = next;
            deckToParent[id] = p;
        }

        var uf = parents.Keys.ToDictionary(id => id, id => id);
        int Find(int x)
        {
            while (uf[x] != x)
            {
                uf[x] = uf[uf[x]];
                x = uf[x];
            }
            return x;
        }
        void Union(int a, int b)
        {
            if (!uf.ContainsKey(a) || !uf.ContainsKey(b)) return;
            int ra = Find(a), rb = Find(b);
            if (ra != rb) uf[ra] = rb;
        }

        var franMembers = (await ctx.FranchiseMembers
                .AsNoTracking()
                .Select(fm => new { fm.FranchiseId, fm.DeckId })
                .ToListAsync())
            .Select(fm => (fm.FranchiseId, fm.DeckId))
            .Concat(ReadFranchiseMembersCsv(prodFranchisesCsv));
        foreach (var grp in franMembers.GroupBy(x => x.FranchiseId))
        {
            int first = -1;
            foreach (var item in grp)
            {
                int pid = deckToParent.GetValueOrDefault(item.DeckId, item.DeckId);
                if (!uf.ContainsKey(pid)) continue;
                if (first < 0) first = pid;
                else Union(first, pid);
            }
        }

        var rels = await ctx.DeckRelationships
            .AsNoTracking()
            .Select(r => new { r.SourceDeckId, r.TargetDeckId })
            .ToListAsync();
        foreach (var r in rels)
        {
            int a = deckToParent.GetValueOrDefault(r.SourceDeckId, r.SourceDeckId);
            int b = deckToParent.GetValueOrDefault(r.TargetDeckId, r.TargetDeckId);
            Union(a, b);
        }

        var byTitleRoot = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (pid, meta) in parents)
        {
            string norm = NormalizeTitleRoot(meta.Title);
            if (norm.Length < 4) continue;
            if (byTitleRoot.TryGetValue(norm, out int existing))
                Union(existing, pid);
            else
                byTitleRoot[norm] = pid;
        }

        var parentToFranchise = new Dictionary<int, string>(parents.Count);
        foreach (var pid in parents.Keys)
            parentToFranchise[pid] = $"F{Find(pid)}";

        return (parents, parentToFranchise);
    }

    private static List<(int FranchiseId, int DeckId)> ReadFranchiseMembersCsv(string? csvPath)
    {
        var members = new List<(int FranchiseId, int DeckId)>();
        if (string.IsNullOrEmpty(csvPath) || !File.Exists(csvPath))
            return members;

        foreach (var line in ReadLinesShared(csvPath).Skip(1))
        {
            int comma = line.IndexOf(',');
            if (comma <= 0) continue;
            if (int.TryParse(line[..comma].Trim().Trim('"'), out int franchiseId) &&
                int.TryParse(line[(comma + 1)..].Trim().Trim('"'), out int deckId))
                members.Add((franchiseId, deckId));
        }

        return members;
    }

    private static string NormalizeTitleRoot(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        string t = title.Normalize(NormalizationForm.FormKC).Trim();
        t = AuthorPrefixRegex().Replace(t, "");
        t = MediaPrefixRegex().Replace(t, "");
        t = VolumeSuffixRegex().Replace(t, "").Trim();
        t = TitlePunctRegex().Replace(t, "").ToLowerInvariant();
        return t.Length > 14 ? t[..14] : t;
    }

    private async Task<Dictionary<int, HashSet<string>>> LoadCuratedNamesAsync(string? csvPath)
    {
        var map = new Dictionary<int, HashSet<string>>();
        void Add(int deckId, string surface)
        {
            if (string.IsNullOrWhiteSpace(surface)) return;
            if (!map.TryGetValue(deckId, out var set))
                map[deckId] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(surface.Trim());
            foreach (var part in surface.Split(['・', '゠', '=', '＝', ' ', '　'], StringSplitOptions.RemoveEmptyEntries))
                if (part.Length >= 2)
                    set.Add(part);
        }

        await using var ctx = await context.ContextFactory.CreateDbContextAsync();
        var dbRows = await ctx.DeckDictionaryEntries
            .AsNoTracking()
            .Where(e => e.EntryType == DeckDictionaryEntryType.Name)
            .Select(e => new { e.DeckId, e.Surface })
            .ToListAsync();
        foreach (var r in dbRows)
            Add(r.DeckId, r.Surface);

        if (!string.IsNullOrEmpty(csvPath) && File.Exists(csvPath))
        {
            foreach (var line in ReadLinesShared(csvPath).Skip(1))
            {
                int comma = line.IndexOf(',');
                if (comma <= 0) continue;
                if (int.TryParse(line[..comma].Trim('"'), out int did))
                    Add(did, line[(comma + 1)..].Trim().Trim('"'));
            }
        }
        return map;
    }

    private static List<DeckRecord> SampleDecks(
        Dictionary<int, (string Title, MediaType MediaType, int Chars)> parentMeta,
        Dictionary<int, string> parentToFranchise,
        Dictionary<int, HashSet<string>> curatedByDeck,
        int targetTotal)
    {
        var rng = new Random(SampleSeed);
        var byMt = parentMeta
            .Where(kv => kv.Value.Chars >= 15_000)
            .Select(kv => new DeckRecord(kv.Key, kv.Value.Title, kv.Value.MediaType, kv.Value.Chars, parentToFranchise[kv.Key]))
            .GroupBy(d => d.MediaType)
            .ToDictionary(g => g.Key, g => g.OrderBy(_ => rng.Next()).ToList());

        var usedFrans = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<DeckRecord>();

        /// <summary>Decks with curated names come first, capped so the sample keeps the uncurated decks production mostly sees.</summary>
        void TakeBalanced(IEnumerable<DeckRecord> pool, int count, double maxCuratedRatio = 0.70)
        {
            var list = pool.ToList();
            int curatedCap = (int)Math.Ceiling(count * maxCuratedRatio);
            int added = 0, addedCurated = 0;

            foreach (var d in list)
            {
                if (addedCurated >= curatedCap || added >= count) break;
                if (curatedByDeck.ContainsKey(d.DeckId) && usedFrans.Add(d.FranchiseKey))
                {
                    result.Add(d);
                    added++;
                    addedCurated++;
                }
            }

            foreach (var d in list)
            {
                if (added >= count) break;
                if (!curatedByDeck.ContainsKey(d.DeckId) && usedFrans.Add(d.FranchiseKey))
                {
                    result.Add(d);
                    added++;
                }
            }
            foreach (var d in list)
            {
                if (added >= count) break;
                if (usedFrans.Add(d.FranchiseKey))
                {
                    result.Add(d);
                    added++;
                }
            }
        }

        int nNovels = (int)(targetTotal * 0.30);
        int nWebNovels = (int)(targetTotal * 0.08);
        int nVns = (int)(targetTotal * 0.28);
        int nSubs = (int)(targetTotal * 0.24);
        int nManga = targetTotal - nNovels - nWebNovels - nVns - nSubs;

        TakeBalanced(byMt.GetValueOrDefault(MediaType.Novel, []), nNovels);
        TakeBalanced(byMt.GetValueOrDefault(MediaType.WebNovel, []), nWebNovels);
        TakeBalanced(byMt.GetValueOrDefault(MediaType.VisualNovel, []), nVns);
        var subs = byMt.GetValueOrDefault(MediaType.Anime, [])
            .Concat(byMt.GetValueOrDefault(MediaType.Drama, []))
            .Concat(byMt.GetValueOrDefault(MediaType.Movie, []))
            .OrderBy(_ => rng.Next());
        TakeBalanced(subs, nSubs);
        TakeBalanced(byMt.GetValueOrDefault(MediaType.Manga, []), nManga);

        return result;
    }

    private async Task<string> LoadParentTextAsync(int parentDeckId, int maxChars, CancellationToken ct)
    {
        await using var ctx = await context.ContextFactory.CreateDbContextAsync(ct);
        var texts = await ctx.Decks
            .AsNoTracking()
            .Where(d => d.DeckId == parentDeckId || d.ParentDeckId == parentDeckId)
            .OrderBy(d => d.DeckOrder)
            .ThenBy(d => d.DeckId)
            .Join(ctx.DeckRawTexts.AsNoTracking(), d => d.DeckId, rt => rt.DeckId, (d, rt) => rt.RawText)
            .ToListAsync(ct);

        var sb = new StringBuilder(Math.Min(maxChars, 64_000));
        foreach (var t in texts)
        {
            if (string.IsNullOrEmpty(t)) continue;
            if (sb.Length > 0) sb.Append('\n');
            int remain = maxChars - sb.Length;
            if (remain <= 0) break;
            sb.Append(t.Length <= remain ? t : t[..remain]);
        }
        return sb.ToString();
    }

    private static string SplitOf(string franchiseKey)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(franchiseKey));
        int bucket = (int)(BinaryPrimitives.ReadUInt64LittleEndian(hash) % 10);
        return bucket == 0 ? "test" : bucket == 1 ? "valid" : "train";
    }

    private static string SanitizeTsv(string s) =>
        s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    private static IEnumerable<string> ReadLinesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        while (sr.ReadLine() is { } line)
            yield return line;
    }
}

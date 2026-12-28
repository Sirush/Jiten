using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Jiten.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Jiten.Parser.Runtime;

namespace Jiten.Parser.NameDiscovery;

public readonly record struct FranchiseSpanStat(ushort FranchiseDf, float MeanRatePer10k);

/// <summary>How many franchises a span recurs in, and how often; a span common across unrelated works is vocabulary rather than a name.</summary>
public sealed partial class FranchiseSpanDfCache
{
    public const string ResourceFileName = "franchise_span_df.bin";
    private const uint Magic = 0x4644534E;
    private const ushort Version = 1;
    private const int HeaderBytes = 16;
    private const int EntryBytes = 16;

    [GeneratedRegex(@"^\[[^\]]+\]\s*")]
    private static partial Regex AuthorPrefixRegex();

    [GeneratedRegex(@"^(?:劇場版|映画|特別編|新約|創約|続・|真・|超・|OVA|OAD|SP)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex MediaPrefixRegex();

    [GeneratedRegex(@"[\s　]*(?:[0-9０-９一二三四五六七八九十]+巻?|第?[0-9０-９]+期|Season\s*\d+|Part\s*\d+|S\d+|II|III|IV|V|VI|Ⅱ|Ⅲ|Ⅳ|上|中|下|\([^)]*\)|（[^）]*）|【[^】]*】|\[[^\]]*\])+$", RegexOptions.IgnoreCase)]
    private static partial Regex VolumeSuffixRegex();

    [GeneratedRegex(@"[\s　・：:―\-~～!！?？「」『』]+")]
    private static partial Regex TitlePunctRegex();

    [GeneratedRegex(@"[ァ-ヴー]{2,14}")]
    private static partial Regex KataRunRegex();

    [GeneratedRegex(@"[\u4E00-\u9FFF々]{2,4}")]
    private static partial Regex KanjiRunRegex();

    [GeneratedRegex(@"^[ーッァィゥェォャュョ]+$|^(.)\1+$")]
    private static partial Regex BadKataRegex();

    private readonly FrozenDictionary<ulong, FranchiseSpanStat> _stats;

    public bool IsAvailable { get; }
    public int TotalFranchises { get; }
    public int EntryCount => _stats.Count;

    private FranchiseSpanDfCache(FrozenDictionary<ulong, FranchiseSpanStat> stats, int totalFranchises, bool isAvailable)
    {
        _stats = stats;
        TotalFranchises = totalFranchises;
        IsAvailable = isAvailable;
    }

    public static FranchiseSpanDfCache Empty { get; } = new(
        FrozenDictionary<ulong, FranchiseSpanStat>.Empty, 0, isAvailable: false);

    private static Lazy<FranchiseSpanDfCache> _current = new(LoadDefault);

    private static FranchiseSpanDfCache LoadDefault()
    {
        foreach (var path in CandidatePaths())
        {
            if (!File.Exists(path))
                continue;

            try
            {
                return Load(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Warning] Franchise span cache could not be loaded from {path}: {ex.Message}");
            }
        }

        return Empty;
    }

    /// <summary>Configuration is unbound in unit tests, which leaves only the shared resources copy.</summary>
    private static IEnumerable<string> CandidatePaths()
    {
        string? configured = null, staticFiles = null;
        try
        {
            var cfg = ParserRuntimeSettings.Current.Configuration;
            configured = cfg["Parser:FranchiseDfCachePath"];
            staticFiles = cfg["StaticFilesPath"];
        }
        catch (Exception)
        {
        }

        if (!string.IsNullOrWhiteSpace(configured))
            yield return configured;
        if (!string.IsNullOrWhiteSpace(staticFiles))
            yield return Path.Combine(staticFiles, ResourceFileName);
        if (SharedResources.Resolve(ResourceFileName) is { } shared)
            yield return shared;
    }

    /// <summary><see cref="Empty"/> when no readable file exists; the model was trained with these features missing for that case.</summary>
    public static FranchiseSpanDfCache Default => Volatile.Read(ref _current).Value;

    public static void SetCurrent(FranchiseSpanDfCache? cache) =>
        Volatile.Write(ref _current, cache != null ? new Lazy<FranchiseSpanDfCache>(cache) : new Lazy<FranchiseSpanDfCache>(LoadDefault));

    public static string? ResolveWritePath(IConfiguration configuration)
    {
        var configured = configuration["Parser:FranchiseDfCachePath"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        var staticFiles = configuration["StaticFilesPath"];
        if (!string.IsNullOrWhiteSpace(staticFiles))
            return Path.Combine(staticFiles, ResourceFileName);

        return null;
    }

    /// <summary>FNV-1a over the UTF-8 bytes, seeded with the script so a katakana and a kanji span never share a key; changing it invalidates every file on disk.</summary>
    public static ulong HashSpan(ReadOnlySpan<char> span, bool isKanji)
    {
        Span<byte> buf = stackalloc byte[128];
        int byteCount = Encoding.UTF8.GetByteCount(span);
        Span<byte> utf8 = byteCount <= buf.Length ? buf[..byteCount] : new byte[byteCount];
        Encoding.UTF8.GetBytes(span, utf8);

        ulong hash = 14695981039346656037UL;
        hash ^= isKanji ? 1UL : 0UL;
        hash *= 1099511628211UL;
        for (int i = 0; i < utf8.Length; i++)
        {
            hash ^= utf8[i];
            hash *= 1099511628211UL;
        }
        return hash;
    }

    public bool TryGet(ReadOnlySpan<char> span, bool isKanji, out float franchiseDf, out float meanRatePer10k)
    {
        if (!IsAvailable)
        {
            franchiseDf = float.NaN;
            meanRatePer10k = float.NaN;
            return false;
        }

        if (_stats.TryGetValue(HashSpan(span, isKanji), out var stat))
        {
            franchiseDf = stat.FranchiseDf;
            meanRatePer10k = stat.MeanRatePer10k;
        }
        else
        {
            franchiseDf = 0f;
            meanRatePer10k = 0f;
        }
        return true;
    }

    public static void Save(string path, int totalFranchises, IReadOnlyDictionary<ulong, FranchiseSpanStat> entries)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var tmpPath = fullPath + ".tmp";

        using (var fs = File.Create(tmpPath))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write(Magic);
            bw.Write(Version);
            bw.Write((ushort)0);
            bw.Write(totalFranchises);
            bw.Write(entries.Count);
            foreach (var (hash, stat) in entries)
            {
                bw.Write(hash);
                bw.Write(stat.FranchiseDf);
                bw.Write((ushort)0);
                bw.Write(stat.MeanRatePer10k);
            }
        }

        File.Move(tmpPath, fullPath, overwrite: true);
    }

    public static FranchiseSpanDfCache Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        ReadOnlySpan<byte> s = bytes;
        if (s.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(s) != Magic)
            throw new InvalidDataException($"Invalid FranchiseSpanDfCache file: {path}");

        ushort ver = BinaryPrimitives.ReadUInt16LittleEndian(s[4..]);
        if (ver != Version)
            throw new InvalidDataException($"Unsupported FranchiseSpanDfCache version {ver}");

        int totalFranchises = BinaryPrimitives.ReadInt32LittleEndian(s[8..]);
        int count = BinaryPrimitives.ReadInt32LittleEndian(s[12..]);
        if (count < 0 || HeaderBytes + (long)count * EntryBytes > s.Length)
            throw new InvalidDataException($"Truncated FranchiseSpanDfCache file: {path}");

        var dict = new Dictionary<ulong, FranchiseSpanStat>(count);
        int pos = HeaderBytes;
        for (int i = 0; i < count; i++)
        {
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(s[pos..]);
            ushort df = BinaryPrimitives.ReadUInt16LittleEndian(s[(pos + 8)..]);
            float rate = BinaryPrimitives.ReadSingleLittleEndian(s[(pos + 12)..]);
            dict[hash] = new FranchiseSpanStat(df, rate);
            pos += EntryBytes;
        }

        return new FranchiseSpanDfCache(dict.ToFrozenDictionary(), totalFranchises, isAvailable: true);
    }

    /// <summary>Decks count as one franchise when a franchise, a relationship or a shared title root links them, so a series' own names do not look common. Replaces <see cref="Default"/> for this process.</summary>
    public static async Task<FranchiseSpanDfCache> BuildAndSaveAsync(
        IDbContextFactory<JitenDbContext> contextFactory,
        string outPath,
        NameLexicon? lexicon = null,
        IEnumerable<(int FranchiseId, int DeckId)>? extraFranchiseMembers = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        lexicon ??= await NameDiscoveryRuntime.EnsureLexiconAsync(contextFactory);

        List<List<int>> franchiseDeckBatches;
        await using (var ctx = await contextFactory.CreateDbContextAsync(ct))
        {
            ctx.Database.SetCommandTimeout(180);

            var decks = await ctx.Decks
                .AsNoTracking()
                .Select(d => new { d.DeckId, d.ParentDeckId, d.OriginalTitle })
                .ToListAsync(ct);

            var parentTitles = new Dictionary<int, string>();
            var deckToParent = new Dictionary<int, int>(decks.Count);
            foreach (var d in decks)
            {
                if (d.ParentDeckId == null)
                {
                    parentTitles[d.DeckId] = d.OriginalTitle ?? "";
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

            var uf = parentTitles.Keys.ToDictionary(id => id, id => id);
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
                    .ToListAsync(ct))
                .Select(fm => (fm.FranchiseId, fm.DeckId))
                .Concat(extraFranchiseMembers ?? []);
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
                .ToListAsync(ct);
            foreach (var r in rels)
            {
                int a = deckToParent.GetValueOrDefault(r.SourceDeckId, r.SourceDeckId);
                int b = deckToParent.GetValueOrDefault(r.TargetDeckId, r.TargetDeckId);
                Union(a, b);
            }

            var byTitleRoot = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (pid, title) in parentTitles)
            {
                string norm = NormalizeTitleRoot(title);
                if (norm.Length < 4) continue;
                if (byTitleRoot.TryGetValue(norm, out int existing))
                    Union(existing, pid);
                else
                    byTitleRoot[norm] = pid;
            }

            var byRoot = new Dictionary<int, List<int>>();
            foreach (var (did, pid) in deckToParent)
            {
                if (!uf.ContainsKey(pid)) continue;
                int root = Find(pid);
                if (!byRoot.TryGetValue(root, out var list))
                    byRoot[root] = list = [];
                list.Add(did);
            }
            franchiseDeckBatches = byRoot.Values.ToList();
        }

        var globalStats = new Dictionary<ulong, (int Df, double RateSum)>(500_000);
        int validFranchises = 0;

        const int FranchiseBatchSize = 50;
        var jmDictKanji = lexicon.JmDictKanji.GetAlternateLookup<ReadOnlySpan<char>>();

        for (int b = 0; b < franchiseDeckBatches.Count; b += FranchiseBatchSize)
        {
            ct.ThrowIfCancellationRequested();
            int end = Math.Min(franchiseDeckBatches.Count, b + FranchiseBatchSize);

            var deckToSlot = new Dictionary<int, int>();
            var batchDeckIds = new List<int>();
            for (int f = b; f < end; f++)
            {
                int slot = f - b;
                foreach (var did in franchiseDeckBatches[f])
                {
                    deckToSlot[did] = slot;
                    batchDeckIds.Add(did);
                }
            }

            int slotCount = end - b;
            var slotChars = new long[slotCount];
            var slotKata = new Dictionary<ulong, int>?[slotCount];
            var slotKanji = new Dictionary<ulong, int>?[slotCount];

            await using var ctx = await contextFactory.CreateDbContextAsync(ct);
            ctx.Database.SetCommandTimeout(180);
            await foreach (var rt in ctx.DeckRawTexts
                .AsNoTracking()
                .Where(r => batchDeckIds.Contains(r.DeckId))
                .Select(r => new { r.DeckId, r.RawText })
                .AsAsyncEnumerable()
                .WithCancellation(ct))
            {
                if (string.IsNullOrEmpty(rt.RawText)) continue;
                if (!deckToSlot.TryGetValue(rt.DeckId, out int slot)) continue;

                slotChars[slot] += rt.RawText.Length;
                var kc = slotKata[slot] ??= new Dictionary<ulong, int>();
                var kjc = slotKanji[slot] ??= new Dictionary<ulong, int>();

                foreach (ValueMatch m in KataRunRegex().EnumerateMatches(rt.RawText))
                {
                    var span = rt.RawText.AsSpan(m.Index, m.Length);
                    if (!BadKataRegex().IsMatch(span))
                    {
                        ulong h = HashSpan(span, isKanji: false);
                        kc[h] = kc.GetValueOrDefault(h) + 1;
                    }
                }

                foreach (ValueMatch m in KanjiRunRegex().EnumerateMatches(rt.RawText))
                {
                    var span = TrimKanjiHonorifics(rt.RawText.AsSpan(m.Index, m.Length));
                    if (!jmDictKanji.ContainsKey(span))
                    {
                        ulong h = HashSpan(span, isKanji: true);
                        kjc[h] = kjc.GetValueOrDefault(h) + 1;
                    }
                }
            }

            for (int slot = 0; slot < slotCount; slot++)
            {
                long ch = slotChars[slot];
                if (ch < 2000) continue;
                validFranchises++;
                double scale = 10000.0 / ch;

                if (slotKata[slot] is { } kc)
                {
                    foreach (var (h, c) in kc)
                    {
                        double rate = c * scale;
                        if (c < 2 && rate < 0.5) continue;
                        var prev = globalStats.GetValueOrDefault(h);
                        globalStats[h] = (prev.Df + (c >= 2 ? 1 : 0), prev.RateSum + rate);
                    }
                }
                if (slotKanji[slot] is { } kjc)
                {
                    foreach (var (h, c) in kjc)
                    {
                        if (c < 2) continue;
                        var prev = globalStats.GetValueOrDefault(h);
                        globalStats[h] = (prev.Df + 1, prev.RateSum);
                    }
                }
            }
        }

        int nFrans = Math.Max(1, validFranchises);
        var entries = new Dictionary<ulong, FranchiseSpanStat>(globalStats.Count / 2);
        foreach (var (h, (df, rSum)) in globalStats)
        {
            float meanRate = (float)(rSum / nFrans);
            if (df >= 2 || meanRate >= 1e-4f)
                entries[h] = new FranchiseSpanStat((ushort)Math.Min(ushort.MaxValue, df), meanRate);
        }

        long managedMb = GC.GetTotalMemory(forceFullCollection: false) / (1024 * 1024);
        long workingSetMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        Save(outPath, nFrans, entries);
        var loaded = Load(outPath);
        SetCurrent(loaded);
        log?.Invoke($"Built franchise_span_df.bin: {entries.Count:N0} entries (from {globalStats.Count:N0} tracked hashes) across {nFrans:N0} franchises -> {outPath} ({sw.Elapsed.TotalSeconds:F1}s, managed={managedMb} MB, rss={workingSetMb} MB)");
        return loaded;
    }

    /// <summary>A name is counted under its bare form whether or not an honorific follows it (霞空様 counts as 霞空).</summary>
    private static ReadOnlySpan<char> TrimKanjiHonorifics(ReadOnlySpan<char> span)
    {
        while (span.Length > 2 && span[^1] is '様' or '君' or '殿' or '氏' or '嬢' or '達')
            span = span[..^1];
        return span;
    }

    public static string NormalizeTitleRoot(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        string t = title.Normalize(NormalizationForm.FormKC).Trim();
        t = AuthorPrefixRegex().Replace(t, "");
        t = MediaPrefixRegex().Replace(t, "");
        t = VolumeSuffixRegex().Replace(t, "").Trim();
        t = TitlePunctRegex().Replace(t, "").ToLowerInvariant();
        return t.Length > 14 ? t[..14] : t;
    }
}

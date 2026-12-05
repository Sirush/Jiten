using System.Data;
using Jiten.Api.Helpers;
using Jiten.Core;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

/// <summary>The kanji of every word form, packed. Keys must be ascending, which rows read in (WordId, ReadingIndex) order give.</summary>
public sealed class WordKanjiMap(long[] keys, int[] offsets, ushort[] kanjiIds, string[] characters)
{
    public static readonly WordKanjiMap Empty = new([], [0], [], []);

    private readonly Dictionary<string, ushort> _idByCharacter = characters.Select((c, i) => (c, i))
                                                                           .ToDictionary(p => p.c, p => (ushort)p.i, StringComparer.Ordinal);

    public IReadOnlyList<string> Characters => characters;

    public int FormCount => keys.Length;

    /// <summary>The distinct kanji of a form in writing order; empty for a kana form.</summary>
    public ReadOnlySpan<ushort> KanjiOf(long wordKey)
    {
        var i = Array.BinarySearch(keys, wordKey);
        return i < 0 ? [] : kanjiIds.AsSpan(offsets[i], offsets[i + 1] - offsets[i]);
    }

    public bool TryGetId(string character, out ushort id) => _idByCharacter.TryGetValue(character, out id);
}

public interface IWordKanjiCache
{
    Task<WordKanjiMap> GetAsync();

    void Invalidate();
}

public sealed class WordKanjiCache(IDbContextFactory<JitenDbContext> contextFactory, ILogger<WordKanjiCache> logger) : IWordKanjiCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);

    private readonly SemaphoreSlim _loading = new(1, 1);
    private volatile WordKanjiMap? _map;
    private DateTime _loadedAt;
    private int _refreshing;

    public async Task<WordKanjiMap> GetAsync()
    {
        var map = _map;
        if (map == null)
        {
            await _loading.WaitAsync();
            try
            {
                map = _map ??= await LoadAsync();
            }
            finally
            {
                _loading.Release();
            }
        }
        else if (DateTime.UtcNow - _loadedAt > Lifetime && Interlocked.Exchange(ref _refreshing, 1) == 0)
        {
            _ = Task.Run(RefreshAsync);
        }

        return map;
    }

    public void Invalidate() => _map = null;

    private async Task RefreshAsync()
    {
        try
        {
            _map = await LoadAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "WordKanjiCache refresh failed; serving the previous map");
            _loadedAt = DateTime.UtcNow;
        }
        finally
        {
            Volatile.Write(ref _refreshing, 0);
        }
    }

    private async Task<WordKanjiMap> LoadAsync()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var rows = context.WordKanjis.AsNoTracking()
                          .OrderBy(wk => wk.WordId).ThenBy(wk => wk.ReadingIndex).ThenBy(wk => wk.Position)
                          .Select(wk => new { wk.WordId, wk.ReadingIndex, wk.KanjiCharacter })
                          .AsAsyncEnumerable();

        var keys = new List<long>();
        var offsets = new List<int>();
        var kanjiIds = new List<ushort>();
        var characters = new List<string>();
        var idByCharacter = new Dictionary<string, ushort>(StringComparer.Ordinal);
        var currentKey = long.MinValue;
        var formStart = 0;

        await foreach (var row in rows)
        {
            var key = WordFormHelper.EncodeWordKey(row.WordId, (byte)row.ReadingIndex);
            if (key != currentKey)
            {
                currentKey = key;
                formStart = kanjiIds.Count;
                keys.Add(key);
                offsets.Add(formStart);
            }

            if (!idByCharacter.TryGetValue(row.KanjiCharacter, out var id))
            {
                id = checked((ushort)characters.Count);
                idByCharacter[row.KanjiCharacter] = id;
                characters.Add(row.KanjiCharacter);
            }

            if (kanjiIds.IndexOf(id, formStart) < 0)
                kanjiIds.Add(id);
        }

        offsets.Add(kanjiIds.Count);

        _loadedAt = DateTime.UtcNow;
        logger.LogInformation("WordKanjiCache loaded {Forms} forms and {Kanji} kanji", keys.Count, characters.Count);
        return new WordKanjiMap(keys.ToArray(), offsets.ToArray(), kanjiIds.ToArray(), characters.ToArray());
    }
}

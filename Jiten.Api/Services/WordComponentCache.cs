using Jiten.Api.Helpers;
using Jiten.Core;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

/// <summary>The ranked component words of every compound form, packed. Keys must be ascending, which rows read in (WordId, ReadingIndex) order give.</summary>
public sealed class WordComponentMap
{
    public const int DefaultMaxComponentRank = 20_000;
    public const int RareComponentRankFactor = 2;

    public static readonly WordComponentMap Empty = new([], [], [0], [], []);

    private readonly long[] _keys;
    private readonly int[] _compoundRanks;
    private readonly int[] _offsets;
    private readonly long[] _components;
    private readonly int[] _componentRanks;
    private readonly Dictionary<long, long[]> _compoundsByComponent;

    /// <param name="compoundRanks">One per key; 0 for an unranked compound.</param>
    /// <param name="componentRanks">One per component, always above 0.</param>
    public WordComponentMap(long[] keys, int[] compoundRanks, int[] offsets, long[] components, int[] componentRanks)
    {
        _keys = keys;
        _compoundRanks = compoundRanks;
        _offsets = offsets;
        _components = components;
        _componentRanks = componentRanks;

        var compounds = new Dictionary<long, List<long>>();
        for (var i = 0; i < keys.Length; i++)
        {
            for (var j = offsets[i]; j < offsets[i + 1]; j++)
            {
                if (!compounds.TryGetValue(components[j], out var list))
                    compounds[components[j]] = list = [];
                list.Add(keys[i]);
            }
        }

        _compoundsByComponent = compounds.ToDictionary(p => p.Key, p => p.Value.ToArray());
    }

    public int CompoundCount => _keys.Length;

    /// <summary>The distinct components of a form in writing order that count under <paramref name="maxComponentRank"/>, appended to <paramref name="into"/>.</summary>
    public void ComponentsOf(long wordKey, int maxComponentRank, List<long> into)
    {
        var i = Array.BinarySearch(_keys, wordKey);
        if (i < 0) return;

        for (var j = _offsets[i]; j < _offsets[i + 1]; j++)
            if (Counts(_compoundRanks[i], _componentRanks[j], maxComponentRank))
                into.Add(_components[j]);
    }

    /// <summary>Every compound the form is a component of, whatever the rank rule says.</summary>
    public ReadOnlySpan<long> CompoundsOf(long componentKey)
        => _compoundsByComponent.TryGetValue(componentKey, out var compounds) ? compounds : [];

    /// <summary>A component past the maximum rank still counts within the factor of its compound's rank: a rare compound is built from rare words. 0 means no maximum.</summary>
    public static bool Counts(int compoundRank, int componentRank, int maxComponentRank)
        => componentRank > 0
           && (maxComponentRank <= 0 || componentRank <= maxComponentRank || compoundRank <= 0
               || componentRank <= (long)compoundRank * RareComponentRankFactor);
}

public interface IWordComponentCache
{
    Task<WordComponentMap> GetAsync();

    void Invalidate();
}

public sealed class WordComponentCache(IDbContextFactory<JitenDbContext> contextFactory, IWordKanjiCache wordKanji, ILogger<WordComponentCache> logger)
    : IWordComponentCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);

    private readonly SemaphoreSlim _loading = new(1, 1);
    private volatile WordComponentMap? _map;
    private DateTime _loadedAt;
    private int _refreshing;

    public async Task<WordComponentMap> GetAsync()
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
            logger.LogError(ex, "WordComponentCache refresh failed; serving the previous map");
            _loadedAt = DateTime.UtcNow;
        }
        finally
        {
            Volatile.Write(ref _refreshing, 0);
        }
    }

    /// <summary>Kana forms take no part on either side: a kana compound is not held, and a kana component is a particle, an affix or a function word. An unranked component never counts.</summary>
    private async Task<WordComponentMap> LoadAsync()
    {
        var kanji = await wordKanji.GetAsync();
        await using var context = await contextFactory.CreateDbContextAsync();
        var rows = (from c in context.WordCompositions.AsNoTracking()
                    where !c.IsGrammatical
                    join compound in context.WordFormFrequencies.AsNoTracking()
                        on new { c.WordId, c.ReadingIndex } equals new { compound.WordId, compound.ReadingIndex } into compoundRanks
                    from compoundRank in compoundRanks.DefaultIfEmpty()
                    join component in context.WordFormFrequencies.AsNoTracking()
                        on new { WordId = c.ComponentWordId, ReadingIndex = c.ComponentReadingIndex }
                        equals new { component.WordId, component.ReadingIndex } into componentRanks
                    from componentRank in componentRanks.DefaultIfEmpty()
                    orderby c.WordId, c.ReadingIndex, c.Position
                    select new
                           {
                               c.WordId,
                               c.ReadingIndex,
                               c.ComponentWordId,
                               c.ComponentReadingIndex,
                               CompoundRank = (int?)compoundRank.FrequencyRank,
                               ComponentRank = (int?)componentRank.FrequencyRank
                           })
            .AsAsyncEnumerable();

        var keys = new List<long>();
        var keyRanks = new List<int>();
        var offsets = new List<int>();
        var components = new List<long>();
        var ranks = new List<int>();
        var currentKey = long.MinValue;
        var formStart = 0;

        await foreach (var row in rows)
        {
            if (row.ComponentRank is not > 0) continue;

            var key = WordFormHelper.EncodeWordKey(row.WordId, (byte)row.ReadingIndex);
            var componentKey = WordFormHelper.EncodeWordKey(row.ComponentWordId, (byte)row.ComponentReadingIndex);
            if (componentKey == key || kanji.KanjiOf(key).IsEmpty || kanji.KanjiOf(componentKey).IsEmpty) continue;

            if (key != currentKey)
            {
                currentKey = key;
                formStart = components.Count;
                keys.Add(key);
                keyRanks.Add(Math.Max(0, row.CompoundRank ?? 0));
                offsets.Add(formStart);
            }

            if (components.IndexOf(componentKey, formStart) < 0)
            {
                components.Add(componentKey);
                ranks.Add(row.ComponentRank.Value);
            }
        }

        offsets.Add(components.Count);

        _loadedAt = DateTime.UtcNow;
        logger.LogInformation("WordComponentCache loaded {Compounds} compounds and {Components} component links", keys.Count, components.Count);
        return new WordComponentMap(keys.ToArray(), keyRanks.ToArray(), offsets.ToArray(), components.ToArray(), ranks.ToArray());
    }
}

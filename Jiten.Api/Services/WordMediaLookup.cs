using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services;

public interface IWordMediaLookup
{
    /// <summary>Occurrences of the form in each top-level deck containing it, keyed by deck.</summary>
    Task<Dictionary<int, int>> TitlesHoldingAsync(int wordId, byte readingIndex);

    /// <summary>Number of top-level decks containing the form, keyed by media type.</summary>
    Task<Dictionary<int, int>> CountTitlesByMediaTypeAsync(int wordId, byte readingIndex);
}

/// <summary>Reads <see cref="WordParentDeckIndex"/>, and DeckWords for the titles changed since it was built.</summary>
public class WordMediaLookup(IDbContextFactory<JitenDbContext> contextFactory, IMemoryCache cache) : IWordMediaLookup
{
    private const string CacheKey = "word-media-lookup:titles";
    private static readonly TimeSpan TitlesLifetime = TimeSpan.FromMinutes(1);

    /// <summary>Each probe is a scattered index read on every word page; past this many, reparsed titles keep their indexed words until the next rebuild.</summary>
    private const int MaxReparsedTitlesProbed = 200;

    /// <summary>Changed lists the titles whose indexed words may be out of date; it is null when there is no index to read.</summary>
    private sealed record Titles(Dictionary<int, MediaType> MediaTypes, HashSet<int>? Changed);

    public async Task<Dictionary<int, int>> TitlesHoldingAsync(int wordId, byte readingIndex)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var titles = await LoadTitles(context);
        return await TitlesHolding(context, titles, wordId, readingIndex);
    }

    public async Task<Dictionary<int, int>> CountTitlesByMediaTypeAsync(int wordId, byte readingIndex)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var titles = await LoadTitles(context);
        return (await TitlesHolding(context, titles, wordId, readingIndex))
               .GroupBy(t => (int)titles.MediaTypes[t.Key])
               .ToDictionary(g => g.Key, g => g.Count());
    }

    private static async Task<Dictionary<int, int>> TitlesHolding(JitenDbContext context, Titles titles, int wordId, byte readingIndex)
    {
        if (titles.Changed is not { } changed)
        {
            var all = await context.DeckWords.AsNoTracking()
                                   .Where(dw => dw.WordId == wordId && dw.ReadingIndex == readingIndex)
                                   .Select(dw => new { dw.DeckId, dw.Occurrences })
                                   .ToListAsync();
            return all.Where(dw => titles.MediaTypes.ContainsKey(dw.DeckId)).ToDictionary(dw => dw.DeckId, dw => dw.Occurrences);
        }

        var indexed = await context.WordParentDeckIndex.AsNoTracking()
                                   .Where(w => w.WordId == wordId && w.ReadingIndex == readingIndex)
                                   .Select(w => new { w.DeckIds, w.Occurrences })
                                   .FirstOrDefaultAsync();
        var holding = new Dictionary<int, int>();
        for (var i = 0; i < (indexed?.DeckIds.Length ?? 0); i++)
        {
            var id = indexed!.DeckIds[i];
            if (!changed.Contains(id) && titles.MediaTypes.ContainsKey(id))
                holding[id] = indexed.Occurrences[i];
        }

        foreach (var held in await DeckWordProbe.HeldFormsAsync(context, [(wordId, readingIndex)], changed.ToArray()))
            holding[held.DeckId] = held.Occurrences;
        return holding;
    }

    /// <summary>The build is read before the decks, so a rebuild landing in between only makes more titles look changed.</summary>
    private async Task<Titles> LoadTitles(JitenDbContext context)
    {
        if (!context.Database.IsNpgsql())
            return new Titles(await context.Decks.AsNoTracking()
                                           .Where(d => d.ParentDeckId == null)
                                           .ToDictionaryAsync(d => d.DeckId, d => d.MediaType), null);

        if (cache.TryGetValue(CacheKey, out Titles? cached) && cached != null) return cached;

        var build = await context.WordParentDeckIndex.AnyAsync() ? await WordParentDeckIndexService.GetBuildAsync(context) : null;
        var decks = await context.Decks.AsNoTracking()
                                 .Where(d => d.ParentDeckId == null)
                                 .Select(d => new { d.DeckId, d.MediaType, d.LastUpdate })
                                 .ToListAsync();

        HashSet<int>? changed = null;
        if (build != null)
        {
            var built = build.DeckIds.ToHashSet();
            changed = decks.Where(d => !built.Contains(d.DeckId) || d.LastUpdate.UtcDateTime > build.CoveredUntil)
                           .Select(d => d.DeckId)
                           .ToHashSet();
            if (changed.Count > MaxReparsedTitlesProbed)
                changed.IntersectWith(decks.Where(d => !built.Contains(d.DeckId)).Select(d => d.DeckId).ToHashSet());
        }

        var titles = new Titles(decks.ToDictionary(d => d.DeckId, d => d.MediaType), changed);
        cache.Set(CacheKey, titles, TitlesLifetime);
        return titles;
    }
}

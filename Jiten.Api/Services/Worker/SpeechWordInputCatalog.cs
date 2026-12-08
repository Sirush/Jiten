using System.Collections.Frozen;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data.Speech;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services.Worker;

/// <summary>Word facts are resolved on every playback, so the whole table is held in memory for 5 minutes; an edit made on another instance shows up within that window.</summary>
public sealed class SpeechWordInputCatalog(IServiceScopeFactory scopeFactory, IMemoryCache cache)
{
    private const string CacheKey = "speech-word-inputs";

    private static readonly MemoryCacheEntryOptions CacheEntry = new() { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) };

    public Task<FrozenDictionary<(string Text, string Reading), SpeechWordInputForm>> GetAsync() =>
        cache.GetOrCreateOnceAsync(CacheKey, CacheEntry, async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var rows = await db.SpeechWordInputs.AsNoTracking().Select(w => new { w.Text, w.Reading, w.Form }).ToListAsync();
            return rows.ToFrozenDictionary(w => (w.Text, w.Reading), w => w.Form);
        });

    public void Invalidate() => cache.Remove(CacheKey);
}

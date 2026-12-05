using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data.Speech;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services.Worker;

public sealed record CatalogVoice(
    string Id,
    string Label,
    bool SupportsWords,
    bool SupportsSentences,
    SpeechVoiceTier Tier,
    SpeechVoiceGender Gender,
    string LegacyFallbackVoice,
    bool Enabled,
    int SortOrder)
{
    public bool Supports(SpeechClipKind kind) => kind == SpeechClipKind.Word ? SupportsWords : SupportsSentences;
}

/// <summary>Every TTS request consults the catalogue, so it is held in memory for 30 s; admin edits on another instance show up within that window.</summary>
public sealed class SpeechVoiceCatalog(IServiceScopeFactory scopeFactory, IMemoryCache cache)
{
    private const string CacheKey = "speech-voice-catalog";

    private static readonly MemoryCacheEntryOptions CacheEntry = new() { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) };

    public static IQueryable<CatalogVoice> Project(IQueryable<SpeechVoice> voices) =>
        voices.OrderBy(v => v.SortOrder).ThenBy(v => v.Id).Select(v => From(v));

    public static CatalogVoice From(SpeechVoice v) =>
        new(v.Id, v.Label, v.SupportsWords, v.SupportsSentences, v.Tier, v.Gender, v.LegacyFallbackVoice, v.Enabled, v.SortOrder);

    public async Task<CatalogVoice?> FindAsync(string voiceId)
    {
        var snapshot = await GetSnapshotAsync();
        return snapshot.ById.GetValueOrDefault(voiceId);
    }

    public async Task<IReadOnlyList<CatalogVoice>> GetEnabledAsync()
    {
        var snapshot = await GetSnapshotAsync();
        return snapshot.Ordered.Where(v => v.Enabled).ToList();
    }

    public void Invalidate() => cache.Remove(CacheKey);

    private Task<Snapshot> GetSnapshotAsync() => cache.GetOrCreateOnceAsync(CacheKey, CacheEntry, async () =>
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var voices = await Project(db.SpeechVoices.AsNoTracking()).ToListAsync();
        return new Snapshot(voices, voices.ToDictionary(v => v.Id, StringComparer.Ordinal));
    });

    private sealed record Snapshot(IReadOnlyList<CatalogVoice> Ordered, IReadOnlyDictionary<string, CatalogVoice> ById);
}

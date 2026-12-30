using System.Collections.Concurrent;
using System.Text.Json;
using Jiten.Core.Data.Providers.Jimaku;
using Jiten.Core.Jimaku;
using StackExchange.Redis;

namespace Jiten.Api.Services;

/// <summary>
/// Airing state of Jimaku entries. A drama costs one TMDB request, too slow for a page load, so callers get what is
/// known now and ask again while the rest is looked up in the background. Kept in Redis so a deploy does not send
/// every show back to AniList.
/// </summary>
public class JimakuAiringCache(EpisodeAiringLookup lookup, IConnectionMultiplexer redis, ILogger<JimakuAiringCache> logger)
{
    private static readonly TimeSpan OnAirLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan FinishedLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan UnknownLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan FailedLifetime = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, byte> _inFlight = new();
    private readonly SemaphoreSlim _anilistGate = new(1, 1);
    private readonly SemaphoreSlim _tmdbGate = new(1, 1);

    /// <summary>
    /// Known states by Jimaku entry id, null where no source knows the show. Entries missing from the result are
    /// being looked up, in the order given.
    /// </summary>
    public async Task<Dictionary<int, ShowAiring?>> GetAsync(IReadOnlyList<JimakuEntry> entries)
    {
        var cached = await ReadAsync(entries.Select(KeyOf).OfType<string>());
        var known = new Dictionary<int, ShowAiring?>();
        var anilist = new List<int>();
        var tmdb = new List<string>();

        foreach (var entry in entries)
        {
            var key = KeyOf(entry);
            if (key == null)
                known[entry.Id] = null;
            else if (cached.TryGetValue(key, out var airing))
                known[entry.Id] = airing;
            else if (_inFlight.TryAdd(key, 0))
            {
                if (UsesAnilist(entry))
                    anilist.Add(entry.AnilistId!.Value);
                else
                    tmdb.Add(entry.TmdbId!);
            }
        }

        if (anilist.Count > 0)
            _ = Task.Run(() => LoadAnilistAsync(anilist));
        if (tmdb.Count > 0)
            _ = Task.Run(() => LoadTmdbAsync(tmdb));

        return known;
    }

    /// <summary>The state of one entry, looked up on the spot when it is not known yet.</summary>
    public async Task<ShowAiring?> GetOneAsync(JimakuEntry entry)
    {
        if (KeyOf(entry) is not { } key)
            return null;

        var cached = await ReadAsync([key]);
        if (cached.TryGetValue(key, out var known))
            return known;

        var show = UsesAnilist(entry)
            ? (await lookup.AnilistShowsAsync([entry.AnilistId!.Value])).GetValueOrDefault(entry.AnilistId.Value)
            : await lookup.TmdbShowAsync(entry.TmdbId!);
        await StoreAsync(key, show, failed: show == null);
        return show;
    }

    private async Task<Dictionary<string, ShowAiring?>> ReadAsync(IEnumerable<string> keys)
    {
        var distinct = keys.Distinct().ToArray();
        if (distinct.Length == 0)
            return [];

        var values = await redis.GetDatabase().StringGetAsync(distinct.Select(k => (RedisKey)k).ToArray());
        return distinct.Zip(values)
                       .Where(x => x.Second.HasValue)
                       .ToDictionary(x => x.First, x => JsonSerializer.Deserialize<ShowAiring?>(x.Second.ToString()));
    }

    private static bool UsesAnilist(JimakuEntry entry) => entry.Flags.Anime && entry.AnilistId != null;

    private static string? KeyOf(JimakuEntry entry) =>
        UsesAnilist(entry) ? AnilistKey(entry.AnilistId!.Value) : entry.TmdbId != null ? TmdbKey(entry.TmdbId) : null;

    private static string AnilistKey(int id) => $"jimaku-show:anilist:{id}";
    private static string TmdbKey(string id) => $"jimaku-show:{id}";

    private async Task LoadAnilistAsync(List<int> ids)
    {
        await _anilistGate.WaitAsync();
        try
        {
            var known = await ReadAsync(ids.Select(AnilistKey));
            foreach (var chunk in ids.Where(id => !known.ContainsKey(AnilistKey(id))).Chunk(EpisodeAiringLookup.AnilistPageSize))
            {
                Dictionary<int, ShowAiring> shows = [];
                try
                {
                    shows = await lookup.AnilistShowsAsync(chunk);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Jimaku triage: AniList lookup of {Count} shows failed", chunk.Length);
                }

                foreach (var id in chunk)
                    await StoreAsync(AnilistKey(id), shows.GetValueOrDefault(id), failed: shows.Count == 0);

                await Task.Delay(EpisodeAiringLookup.AnilistSpacing);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Jimaku triage: airing states could not be cached");
        }
        finally
        {
            foreach (var id in ids)
                _inFlight.TryRemove(AnilistKey(id), out _);
            _anilistGate.Release();
        }
    }

    private async Task LoadTmdbAsync(List<string> ids)
    {
        await _tmdbGate.WaitAsync();
        try
        {
            foreach (var id in ids)
            {
                ShowAiring? show = null;
                try
                {
                    show = await lookup.TmdbShowAsync(id);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Jimaku triage: TMDB lookup of {TmdbId} failed", id);
                }

                await StoreAsync(TmdbKey(id), show, failed: show == null);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Jimaku triage: airing states could not be cached");
        }
        finally
        {
            foreach (var id in ids)
                _inFlight.TryRemove(TmdbKey(id), out _);
            _tmdbGate.Release();
        }
    }

    private async Task StoreAsync(string key, ShowAiring? show, bool failed)
    {
        var lifetime = failed ? FailedLifetime : show == null ? UnknownLifetime : show.OnAir ? OnAirLifetime : FinishedLifetime;
        await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(show), lifetime);
        _inFlight.TryRemove(key, out _);
    }
}

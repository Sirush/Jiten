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

    /// <summary>Failures in a row after which the rest of a batch waits for <see cref="FailedLifetime"/> instead of being tried.</summary>
    private const int MaxTmdbFailures = 5;

    private readonly ConcurrentDictionary<string, byte> _inFlight = new();

    /// <summary>Taken per request, so a page that needs one lookup is not stuck behind a whole catalogue.</summary>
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

    /// <summary>Known states only; nothing is looked up.</summary>
    public async Task<Dictionary<int, ShowAiring?>> PeekAsync(IReadOnlyList<JimakuEntry> entries)
    {
        var cached = await ReadAsync(entries.Select(KeyOf).OfType<string>());
        var known = new Dictionary<int, ShowAiring?>();
        foreach (var entry in entries)
        {
            if (KeyOf(entry) is not { } key)
                known[entry.Id] = null;
            else if (cached.TryGetValue(key, out var airing))
                known[entry.Id] = airing;
        }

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

        ShowAiring? show = null;
        var failed = false;
        try
        {
            show = UsesAnilist(entry)
                ? (await lookup.AnilistShowsAsync([entry.AnilistId!.Value])).GetValueOrDefault(entry.AnilistId.Value)
                : await lookup.TmdbShowAsync(entry.TmdbId!);
        }
        catch (Exception ex)
        {
            failed = true;
            logger.LogWarning(ex, "Jimaku triage: lookup of {Key} failed", key);
        }

        await StoreAsync(key, show, failed);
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
        try
        {
            var known = await ReadAsync(ids.Select(AnilistKey));
            var failed = false;
            foreach (var chunk in ids.Where(id => !known.ContainsKey(AnilistKey(id))).Chunk(EpisodeAiringLookup.AnilistPageSize))
            {
                Dictionary<int, ShowAiring> shows = [];
                if (!failed)
                {
                    await _anilistGate.WaitAsync();
                    try
                    {
                        shows = await lookup.AnilistShowsAsync(chunk);
                    }
                    catch (Exception ex)
                    {
                        failed = true;
                        logger.LogWarning(ex, "Jimaku triage: AniList lookup of {Count} shows failed, the rest waits too", chunk.Length);
                    }
                    finally
                    {
                        await Task.Delay(EpisodeAiringLookup.AnilistSpacing);
                        _anilistGate.Release();
                    }
                }

                foreach (var id in chunk)
                    await StoreAsync(AnilistKey(id), shows.GetValueOrDefault(id), failed);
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
        }
    }

    private async Task LoadTmdbAsync(List<string> ids)
    {
        try
        {
            var failures = 0;
            foreach (var id in ids)
            {
                ShowAiring? show = null;
                var failed = failures >= MaxTmdbFailures;
                if (!failed)
                {
                    await _tmdbGate.WaitAsync();
                    try
                    {
                        show = await lookup.TmdbShowAsync(id);
                        failures = 0;
                    }
                    catch (Exception ex)
                    {
                        failed = true;
                        failures++;
                        logger.LogWarning(ex, "Jimaku triage: TMDB lookup of {TmdbId} failed", id);
                    }
                    finally
                    {
                        _tmdbGate.Release();
                    }
                }

                await StoreAsync(TmdbKey(id), show, failed);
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
        }
    }

    private async Task StoreAsync(string key, ShowAiring? show, bool failed)
    {
        var lifetime = failed ? FailedLifetime : show == null ? UnknownLifetime : show.OnAir ? OnAirLifetime : FinishedLifetime;
        await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(show), lifetime);
        _inFlight.TryRemove(key, out _);
    }
}

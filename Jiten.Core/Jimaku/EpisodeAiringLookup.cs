using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jiten.Core.Jimaku;

public sealed record EpisodeAiring(int? Total, int? Aired, bool Finished);

/// <param name="Episodes">For a TMDB show with several seasons, the counts of the latest one that aired</param>
/// <param name="Season">Winter, Spring, Summer or Fall; only AniList reports it</param>
/// <param name="SeasonNumber">Set only when TMDB lists the show with several seasons</param>
public sealed record ShowAiring(EpisodeAiring Episodes, bool OnAir, int? Year, string? Season, int? SeasonNumber, string? CoverUrl);

/// <summary>
/// Episode totals for tracked shows. AniList answers for fifty shows per request; TMDB costs one request per show.
/// </summary>
public class EpisodeAiringLookup(HttpClient http, string tmdbApiKey, ILogger<EpisodeAiringLookup> logger)
{
    public const int AnilistPageSize = 50;
    private const string FilmPrefix = "movie:";
    private const int RecentlyAiredDays = 45;
    private const string TmdbImageBase = "https://image.tmdb.org/t/p/w154";

    /// <summary>Every page costs one unit of AniList's 30 a minute, aliased pages in one request included.</summary>
    public static readonly TimeSpan AnilistSpacing = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TmdbSpacing = TimeSpan.FromMilliseconds(300);

    private const string AnilistQuery = """
                                        query ($ids: [Int]) {
                                          Page(perPage: 50) {
                                            media(id_in: $ids, type: ANIME) {
                                              id
                                              episodes
                                              status
                                              season
                                              seasonYear
                                              startDate { year }
                                              coverImage { medium }
                                              nextAiringEpisode { episode }
                                            }
                                          }
                                        }
                                        """;

    public async Task<Dictionary<int, EpisodeAiring>> AnilistAsync(IReadOnlyCollection<int> anilistIds,
                                                                   CancellationToken cancellationToken = default) =>
        (await LoadAnilistAsync(anilistIds, strict: false, cancellationToken)).ToDictionary(x => x.Key, x => x.Value.Episodes);

    /// <summary>Shows missing from the result are unknown to AniList; a failed request throws.</summary>
    public Task<Dictionary<int, ShowAiring>> AnilistShowsAsync(IReadOnlyCollection<int> anilistIds, CancellationToken cancellationToken = default) =>
        LoadAnilistAsync(anilistIds, strict: true, cancellationToken);

    private async Task<Dictionary<int, ShowAiring>> LoadAnilistAsync(IReadOnlyCollection<int> anilistIds, bool strict,
                                                                     CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, ShowAiring>();
        var chunks = anilistIds.Distinct().Chunk(AnilistPageSize).ToList();

        for (var i = 0; i < chunks.Count; i++)
        {
            if (i > 0)
                await Task.Delay(AnilistSpacing, cancellationToken);

            using var document = await PostAnilistAsync(chunks[i], cancellationToken);
            if (document == null)
            {
                if (strict)
                    throw new HttpRequestException("AniList did not answer the show lookup.");
                continue;
            }

            foreach (var media in document.RootElement.GetProperty("data").GetProperty("Page").GetProperty("media").EnumerateArray())
                result[media.GetProperty("id").GetInt32()] = ParseAnilist(media);
        }

        return result;
    }

    internal static ShowAiring ParseAnilist(JsonElement media)
    {
        var total = Int(media, "episodes");
        var finished = Text(media, "status") is "FINISHED" or "CANCELLED";
        var next = Object(media, "nextAiringEpisode") is { } n ? Int(n, "episode") : null;
        var aired = next != null ? next - 1 : finished ? total : null;

        var year = Int(media, "seasonYear") ?? (Object(media, "startDate") is { } start ? Int(start, "year") : null);
        var season = Text(media, "season") is { Length: > 1 } name ? name[0] + name[1..].ToLowerInvariant() : null;
        var cover = Object(media, "coverImage") is { } image ? Text(image, "medium") : null;

        return new ShowAiring(new EpisodeAiring(total, aired, finished), !finished, year, season, null, cover);
    }

    private async Task<JsonDocument?> PostAnilistAsync(int[] ids, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var body = JsonSerializer.Serialize(new { query = AnilistQuery, variables = new { ids } });
            using var response = await http.PostAsync("https://graphql.anilist.co",
                                                      new StringContent(body, Encoding.UTF8, "application/json"), cancellationToken);

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt == 1)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60);
                logger.LogWarning("AniList rate limit hit, waiting {Seconds:0}s", wait.TotalSeconds);
                await Task.Delay(wait > TimeSpan.FromMinutes(2) ? TimeSpan.FromMinutes(2) : wait, cancellationToken);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("AniList episode lookup failed with {Status}", (int)response.StatusCode);
                return null;
            }

            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        }

        return null;
    }

    /// <param name="tmdbId">Jimaku encoding, tv:1234</param>
    public async Task<EpisodeAiring?> TmdbAsync(string tmdbId, IReadOnlyCollection<int> seasons, CancellationToken cancellationToken = default)
    {
        using var document = await GetTmdbAsync(tmdbId, strict: false, cancellationToken);
        return document == null ? null : ParseTmdb(document.RootElement, seasons);
    }

    /// <summary>Null for a show TMDB does not have; a failed request throws.</summary>
    /// <param name="tmdbId">Jimaku encoding, tv:1234 or movie:1234</param>
    public async Task<ShowAiring?> TmdbShowAsync(string tmdbId, CancellationToken cancellationToken = default)
    {
        using var document = await GetTmdbAsync(tmdbId, strict: true, cancellationToken);
        if (document == null)
            return null;

        return IsFilm(tmdbId)
            ? ParseTmdbFilm(document.RootElement)
            : ParseTmdbShow(document.RootElement, DateOnly.FromDateTime(DateTime.UtcNow));
    }

    private static bool IsFilm(string tmdbId) => tmdbId.StartsWith(FilmPrefix, StringComparison.OrdinalIgnoreCase);

    private async Task<JsonDocument?> GetTmdbAsync(string tmdbId, bool strict, CancellationToken cancellationToken)
    {
        var film = IsFilm(tmdbId);
        var id = film ? tmdbId[FilmPrefix.Length..] : tmdbId.StartsWith("tv:", StringComparison.OrdinalIgnoreCase) ? tmdbId[3..] : tmdbId;
        if (!int.TryParse(id, out var numericId))
            return null;

        await Task.Delay(TmdbSpacing, cancellationToken);
        using var response = await http.GetAsync($"https://api.themoviedb.org/3/{(film ? "movie" : "tv")}/{numericId}?api_key={tmdbApiKey}", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("TMDB episode lookup for {TmdbId} failed with {Status}", tmdbId, (int)response.StatusCode);
            if (strict && response.StatusCode != HttpStatusCode.NotFound)
                throw new HttpRequestException($"TMDB answered {(int)response.StatusCode} for {tmdbId}.", null, response.StatusCode);
            return null;
        }

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    internal static ShowAiring ParseTmdbFilm(JsonElement film)
    {
        var poster = Text(film, "poster_path");
        return new ShowAiring(new EpisodeAiring(1, 1, true), false, Date(film, "release_date")?.Year, null, null,
                              poster == null ? null : TmdbImageBase + poster);
    }

    /// <summary>TMDB keeps a dormant show "Returning" for years, so a show counts as on air only around its episode dates.</summary>
    internal static ShowAiring ParseTmdbShow(JsonElement show, DateOnly today)
    {
        var seasons = show.TryGetProperty("seasons", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(e => Int(e, "season_number") > 0).ToList()
            : [];

        var last = Object(show, "last_episode_to_air");
        var latest = seasons.Count > 1 ? (last is { } l ? Int(l, "season_number") : null) ?? 1 : (int?)null;
        var latestSeason = seasons.Where(e => Int(e, "season_number") == latest).Select(e => (JsonElement?)e).FirstOrDefault();

        var lastAired = last is { } episode ? Date(episode, "air_date") : null;
        var started = (latestSeason is { } s ? Date(s, "air_date") : null) ?? Date(show, "first_air_date");
        var onAir = Object(show, "next_episode_to_air") != null || started > today || lastAired >= today.AddDays(-RecentlyAiredDays);

        var episodes = ParseTmdb(show, latest is { } number ? [number] : []);
        var poster = Text(show, "poster_path");
        return new ShowAiring(episodes, onAir && !episodes.Finished, started?.Year, null, latest,
                              poster == null ? null : TmdbImageBase + poster);
    }

    /// <param name="wanted">Seasons to add up; empty takes the only season, or the whole show when there are several</param>
    internal static EpisodeAiring ParseTmdb(JsonElement show, IReadOnlyCollection<int> wanted)
    {
        var status = show.TryGetProperty("status", out var s) ? s.GetString() : null;
        var ended = status is "Ended" or "Canceled";

        var seasons = show.TryGetProperty("seasons", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
                  .Select(e => (Number: Int(e, "season_number") ?? 0, Episodes: Int(e, "episode_count")))
                  .Where(e => e.Number > 0)
                  .ToList()
            : [];

        if (wanted.Count == 0 && seasons.Count == 1)
            wanted = [seasons[0].Number];

        int? lastSeason = null, lastEpisode = null;
        if (show.TryGetProperty("last_episode_to_air", out var last) && last.ValueKind == JsonValueKind.Object)
        {
            lastSeason = Int(last, "season_number");
            lastEpisode = Int(last, "episode_number");
        }

        if (wanted.Count == 0)
            return new EpisodeAiring(Int(show, "number_of_episodes"), null, ended);

        var parts = wanted.Distinct().Select(Season).ToList();
        return new EpisodeAiring(Sum(parts.Select(p => p.Total)), Sum(parts.Select(p => p.Aired)), parts.All(p => p.Finished));

        EpisodeAiring Season(int number)
        {
            var total = seasons.Where(e => e.Number == number).Select(e => e.Episodes).FirstOrDefault();
            int? aired = lastSeason == null ? null : lastSeason > number ? total : lastSeason == number ? lastEpisode : 0;
            var finished = ended || lastSeason > number || (total != null && aired >= total && !HasNextEpisodeIn(show, number));
            return new EpisodeAiring(total, aired, finished);
        }

        static int? Sum(IEnumerable<int?> counts) => counts.Aggregate((int?)0, (sum, count) => sum + count);
    }

    private static bool HasNextEpisodeIn(JsonElement show, int season) =>
        show.TryGetProperty("next_episode_to_air", out var next) && next.ValueKind == JsonValueKind.Object &&
        Int(next, "season_number") == season;

    private static JsonElement? Object(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateOnly? Date(JsonElement element, string property) =>
        DateOnly.TryParseExact(Text(element, property), "yyyy-MM-dd", out var date) ? date : null;

    private static int? Int(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;
}

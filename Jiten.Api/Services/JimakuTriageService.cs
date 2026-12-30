using System.Text;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Providers;
using Jiten.Core.Data.Providers.Jimaku;
using Jiten.Core.Jimaku;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

public enum JimakuKind
{
    Anime,
    Drama,
    /// <summary>Animated and live-action films, which Jimaku lists among anime and drama</summary>
    Film
}

public enum JimakuTriageView
{
    Airing,
    /// <summary>No longer airing, no deck</summary>
    Missing,
    /// <summary>No longer airing, deck exists</summary>
    OnJiten
}

/// <summary>SeasonUncertain marks a match resting on a TMDB link, which covers every season of a show.</summary>
public sealed record JimakuDeckMatch(int DeckId, string OriginalTitle, string? RomajiTitle, string? EnglishTitle, string? CoverName,
                                     int EpisodeCount, bool SeasonUncertain, int? ReleaseYear);

/// <summary>The request with the most votes when several ask for the show.</summary>
public sealed record JimakuRequestMatch(int Id, int Votes);

public sealed record JimakuTriageEntry(int Id, string Name, string? JapaneseName, string? EnglishName, DateTime LastModified, bool Hidden,
                                       JimakuTriageView View, ShowAiring? Airing, JimakuDeckMatch? Deck, bool DeckIncomplete,
                                       JimakuRequestMatch? Request)
{
    public const string HiddenView = "Hidden";

    /// <summary>False while the lookup is outstanding; a known show can still have no airing data.</summary>
    public bool AiringKnown { get; init; } = true;

    public int? Year => Airing?.Year ?? Deck?.ReleaseYear;

    /// <summary>The list the entry belongs in: a hidden entry leaves its view.</summary>
    public string Listing => Hidden ? HiddenView : View.ToString();
}

/// <summary>Listing is a view name or "Hidden"; Ids, when given, picks the entries instead of the first Limit of the listing.</summary>
public sealed record JimakuCatalogueFilter(string? Listing, string? Query, int? YearFrom, int? YearTo, int Limit, IReadOnlyCollection<int>? Ids = null);

/// <summary>Counts are by listing. Pending counts the entries without a deck still being looked up; they are listed all the same.</summary>
public sealed record JimakuCatalogueResult(List<JimakuTriageEntry> Entries, Dictionary<string, int> Counts, int Pending);

/// <summary>Pending counts the entries left out because their airing state is still being looked up.</summary>
public sealed record JimakuTriageResult(List<JimakuTriageEntry> Entries, int Pending);

/// <summary>Sorts untracked Jimaku entries by what an admin would do with them.</summary>
public class JimakuTriageService(JitenDbContext context, JimakuAiringCache airingCache)
{
    public static bool IsOfKind(JimakuEntry entry, JimakuKind kind) => kind switch
    {
        JimakuKind.Film => entry.Flags.Movie,
        JimakuKind.Anime => entry.Flags is { Movie: false, Anime: true },
        _ => entry.Flags is { Movie: false, Anime: false }
    };

    public static MediaType MediaTypeOf(JimakuEntry entry) =>
        entry.Flags.Anime ? MediaType.Anime : entry.Flags.Movie ? MediaType.Movie : MediaType.Drama;

    public async Task<JimakuTriageResult> TriageAsync(IReadOnlyList<JimakuEntry> entries)
    {
        var (hidden, decks, requests) = await LoadMatchesAsync(entries);
        var airing = await airingCache.GetAsync(ByLookupPriority(entries, requests));

        var triaged = entries.Where(e => airing.ContainsKey(e.Id)).Select(e => Triage(e, hidden, decks, requests, airing));
        return new JimakuTriageResult(Rank(triaged), entries.Count - airing.Count);
    }

    /// <summary>
    /// The whole of Jimaku, filtered and cut to one page. Only shows without a deck and the rows being returned are
    /// looked up: the thousands already on Jiten would cost AniList and TMDB requests for nothing.
    /// </summary>
    public async Task<JimakuCatalogueResult> CatalogueAsync(IReadOnlyList<JimakuEntry> entries, JimakuCatalogueFilter filter)
    {
        var (hidden, decks, requests) = await LoadMatchesAsync(entries);
        var missing = entries.Where(e => !hidden.Contains(e.Id) && !decks.ContainsKey(e.Id)).ToList();
        var airing = await airingCache.GetAsync(ByLookupPriority(missing, requests));
        var pending = missing.Count - airing.Count;
        foreach (var (id, show) in await airingCache.PeekAsync(entries.Where(e => hidden.Contains(e.Id) || decks.ContainsKey(e.Id)).ToList()))
            airing[id] = show;

        var query = Normalise(filter.Query);
        var matching = entries.Where(e => query.Length == 0 || new[] { e.Name, e.JapaneseName, e.EnglishName }.Any(n => Normalise(n).Contains(query, StringComparison.Ordinal)))
                              .Select(e => Triage(e, hidden, decks, requests, airing))
                              .Where(e => (filter.YearFrom == null || e.Year >= filter.YearFrom) && (filter.YearTo == null || e.Year <= filter.YearTo))
                              .ToList();

        var page = filter.Ids is { } ids
            ? matching.Where(e => ids.Contains(e.Id)).ToList()
            : Rank(matching.Where(e => e.Listing == filter.Listing)).Take(filter.Limit).ToList();

        var unknown = page.Where(e => !e.AiringKnown).Select(e => e.Id).ToHashSet();
        if (unknown.Count > 0)
            await airingCache.GetAsync(entries.Where(e => unknown.Contains(e.Id)).ToList());

        return new JimakuCatalogueResult(page, matching.GroupBy(e => e.Listing).ToDictionary(g => g.Key, g => g.Count()), pending);
    }

    private static string Normalise(string? text) => text?.Trim().Normalize(NormalizationForm.FormKC).ToLowerInvariant() ?? "";

    private async Task<(HashSet<int> Hidden, Dictionary<int, JimakuDeckMatch> Decks, Dictionary<int, JimakuRequestMatch> Requests)> LoadMatchesAsync(
        IReadOnlyList<JimakuEntry> entries)
    {
        var hidden = (await context.JimakuHiddenEntries.Select(h => h.JimakuEntryId).ToListAsync()).ToHashSet();
        var decks = await FindDecksAsync(entries);
        return (hidden, decks, await FindRequestsAsync(entries, decks));
    }

    /// <summary>AniList and TMDB ids grow over time, so the shows airing now are looked up in the first requests.</summary>
    private static List<JimakuEntry> ByLookupPriority(IEnumerable<JimakuEntry> entries, IReadOnlyDictionary<int, JimakuRequestMatch> requests) =>
        entries.OrderByDescending(e => requests.ContainsKey(e.Id))
               .ThenByDescending(e => e.AnilistId ?? TmdbRef(e)?.Id)
               .ToList();

    private static JimakuTriageEntry Triage(JimakuEntry entry, IReadOnlySet<int> hidden, IReadOnlyDictionary<int, JimakuDeckMatch> decks,
                                            IReadOnlyDictionary<int, JimakuRequestMatch> requests, IReadOnlyDictionary<int, ShowAiring?> airing)
    {
        var known = airing.TryGetValue(entry.Id, out var show);
        var deck = decks.GetValueOrDefault(entry.Id);
        if (deck is { SeasonUncertain: true } && show is { SeasonNumber: null })
            deck = deck with { SeasonUncertain = false };

        return new JimakuTriageEntry(entry.Id, entry.Name, entry.JapaneseName, entry.EnglishName, entry.LastModified, hidden.Contains(entry.Id),
                                     ViewOf(entry.Flags.Movie ? null : show, deck), show, deck, !entry.Flags.Movie && IsIncomplete(show, deck),
                                     requests.GetValueOrDefault(entry.Id)) { AiringKnown = known };
    }

    internal static JimakuTriageView ViewOf(ShowAiring? show, JimakuDeckMatch? deck) =>
        show?.OnAir == true ? JimakuTriageView.Airing : deck == null ? JimakuTriageView.Missing : JimakuTriageView.OnJiten;

    /// <summary>A deck with no subdecks may hold the whole season as one text, so it is never called incomplete.</summary>
    internal static bool IsIncomplete(ShowAiring? show, JimakuDeckMatch? deck)
    {
        if (deck == null || deck.SeasonUncertain || deck.EpisodeCount == 0 || show == null)
            return false;

        return deck.EpisodeCount < (show.Episodes.Finished ? show.Episodes.Total : show.Episodes.Aired);
    }

    internal static List<JimakuTriageEntry> Rank(IEnumerable<JimakuTriageEntry> entries) =>
        entries.OrderByDescending(e => e.Request?.Votes ?? -1)
               .ThenByDescending(e => e.View == JimakuTriageView.OnJiten && e.DeckIncomplete)
               .ThenByDescending(e => e.Year ?? 0)
               .ThenByDescending(e => SeasonOrder(e.Airing?.Season))
               .ThenByDescending(e => e.LastModified)
               .ToList();

    private static int SeasonOrder(string? season) => season switch { "Winter" => 1, "Spring" => 2, "Summer" => 3, "Fall" => 4, _ => 0 };

    /// <summary>
    /// The deck of each entry, by catalogue link first and by Japanese title second. An exact title wins between
    /// decks sharing a link, which happens when each season of a drama has its own deck. A title only counts within
    /// its own media type: a live-action film often shares one with a series.
    /// </summary>
    public async Task<Dictionary<int, JimakuDeckMatch>> FindDecksAsync(IReadOnlyList<JimakuEntry> entries)
    {
        var keys = entries.ToDictionary(e => e.Id, KeyOf);
        var types = LinkedTypes(entries);

        var linkQuery = context.Set<Link>().AsNoTracking()
                               .Where(l => (l.LinkType == LinkType.Anilist || l.LinkType == LinkType.Tmdb) &&
                                           l.Deck.ParentDeckId == null && types.Contains(l.Deck.MediaType));
        if (entries.Count == 1 && keys[entries[0].Id]?.Token is { } token)
            linkQuery = linkQuery.Where(l => l.Url.Contains(token));

        var deckIdsByKey = (await linkQuery.Select(l => new { l.DeckId, l.Url }).ToListAsync())
                           .Select(l => (l.DeckId, Key: ExternalUrlParser.TryGetEntityKey(l.Url, out var key) ? key : (ExternalEntityKey?)null))
                           .Where(l => l.Key != null)
                           .ToLookup(l => l.Key!.Value, l => l.DeckId);

        var titles = entries.Select(e => e.JapaneseName).OfType<string>().Where(t => t.Length > 0).Distinct().ToList();
        var deckIdsByTitle = (await context.Decks.AsNoTracking()
                                           .Where(d => d.ParentDeckId == null && types.Contains(d.MediaType) && titles.Contains(d.OriginalTitle))
                                           .Select(d => new { d.DeckId, d.OriginalTitle, d.MediaType })
                                           .ToListAsync())
            .ToLookup(d => (d.OriginalTitle, d.MediaType), d => d.DeckId);

        var matches = new Dictionary<int, (int DeckId, bool SeasonUncertain)>();
        foreach (var entry in entries)
        {
            var byLink = keys[entry.Id] is { } key ? deckIdsByKey[key].Distinct().ToList() : [];
            var byTitle = entry.JapaneseName is { Length: > 0 } title ? deckIdsByTitle[(title, MediaTypeOf(entry))].ToList() : [];
            var best = byLink.Intersect(byTitle).ToList() is { Count: > 0 } both ? both : byLink.Count > 0 ? byLink : byTitle;

            if (best.Count > 0)
                matches[entry.Id] = (best.Max(), !entry.Flags.Movie && (!entry.Flags.Anime || keys[entry.Id] is { LinkType: LinkType.Tmdb }));
        }

        var deckIds = matches.Values.Select(m => m.DeckId).Distinct().ToList();
        var decks = await context.Decks.AsNoTracking()
                                 .Where(d => deckIds.Contains(d.DeckId))
                                 .Select(d => new
                                 {
                                     d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.CoverName, d.ReleaseDate, EpisodeCount = d.Children.Count
                                 })
                                 .ToDictionaryAsync(d => d.DeckId);

        return matches.Where(m => decks.ContainsKey(m.Value.DeckId))
                      .ToDictionary(m => m.Key, m =>
                      {
                          var d = decks[m.Value.DeckId];
                          return new JimakuDeckMatch(d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.CoverName, d.EpisodeCount,
                                                     m.Value.SeasonUncertain, d.ReleaseDate == default ? null : d.ReleaseDate.Year);
                      });
    }

    private async Task<Dictionary<int, JimakuRequestMatch>> FindRequestsAsync(IReadOnlyList<JimakuEntry> entries,
                                                                              IReadOnlyDictionary<int, JimakuDeckMatch> decks)
    {
        var types = LinkedTypes(entries);
        var requests = await context.MediaRequests.AsNoTracking()
                                    .WhereActive(null, fulfillableOnly: false)
                                    .Where(r => types.Contains(r.MediaType))
                                    .Select(r => new
                                    {
                                        r.Id,
                                        r.MediaType,
                                        r.TargetDeckId,
                                        r.ExternalUrl,
                                        r.Title,
                                        r.OriginalTitle,
                                        LinkUrls = r.Links.Select(l => l.Url).ToList(),
                                        Votes = r.UpvoteCount + r.BoostCount * MediaRequest.BoostWeight
                                    })
                                    .ToListAsync();

        var byKey = requests.SelectMany(r => r.LinkUrls.Append(r.ExternalUrl)
                                              .Select(url => (Request: r, Key: ExternalUrlParser.TryGetEntityKey(url, out var key) ? key : (ExternalEntityKey?)null)))
                            .Where(x => x.Key != null)
                            .ToLookup(x => x.Key!.Value, x => x.Request);
        var byTitle = requests.SelectMany(r => new[] { r.Title, r.OriginalTitle }.OfType<string>().Distinct().Select(t => (Request: r, Title: t.Trim())))
                              .ToLookup(x => x.Title, x => x.Request, StringComparer.OrdinalIgnoreCase);
        var byDeck = requests.Where(r => r.TargetDeckId != null).ToLookup(r => r.TargetDeckId!.Value);

        var result = new Dictionary<int, JimakuRequestMatch>();
        foreach (var entry in entries)
        {
            var type = MediaTypeOf(entry);
            var found = KeyOf(entry) is { } key ? byKey[key] : [];
            foreach (var name in new[] { entry.JapaneseName, entry.Name, entry.EnglishName }.OfType<string>())
                found = found.Concat(byTitle[name.Trim()].Where(r => r.MediaType == type));
            if (decks.TryGetValue(entry.Id, out var deck))
                found = found.Concat(byDeck[deck.DeckId]);

            if (found.MaxBy(r => r.Votes) is { } top)
                result[entry.Id] = new JimakuRequestMatch(top.Id, top.Votes);
        }

        return result;
    }

    /// <summary>Media types a catalogue link may sit on; an animated film is filed under either anime or film.</summary>
    private static List<MediaType> LinkedTypes(IReadOnlyList<JimakuEntry> entries)
    {
        var types = entries.Select(MediaTypeOf).ToHashSet();
        if (entries.Any(e => e.Flags.Movie))
            types.UnionWith([MediaType.Anime, MediaType.Movie]);
        return types.ToList();
    }

    private static ExternalEntityKey? KeyOf(JimakuEntry entry)
    {
        if (entry is { Flags.Anime: true, AnilistId: { } anilistId })
            return new ExternalEntityKey(LinkType.Anilist, ExternalUrlKind.Anime, anilistId.ToString());
        return TmdbRef(entry) is { } tmdb ? new ExternalEntityKey(LinkType.Tmdb, tmdb.Kind, tmdb.Id.ToString()) : null;
    }

    private static (ExternalUrlKind Kind, int Id)? TmdbRef(JimakuEntry entry) =>
        entry.TmdbId?.Split(':') is [var kind, var id] && int.TryParse(id, out var number)
            ? (kind == "movie" ? ExternalUrlKind.Movie : ExternalUrlKind.Tv, number)
            : null;
}

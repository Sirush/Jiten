using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Providers;
using Jiten.Core.Data.Providers.Jimaku;
using Jiten.Core.Jimaku;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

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
                                     int EpisodeCount, bool SeasonUncertain);

/// <summary>The request with the most votes when several ask for the show.</summary>
public sealed record JimakuRequestMatch(int Id, int Votes);

public sealed record JimakuTriageEntry(int Id, string Name, string? JapaneseName, string? EnglishName, DateTime LastModified, bool Hidden,
                                       JimakuTriageView View, ShowAiring? Airing, JimakuDeckMatch? Deck, bool DeckIncomplete,
                                       JimakuRequestMatch? Request);

/// <summary>Pending counts the entries left out because their airing state is still being looked up.</summary>
public sealed record JimakuTriageResult(List<JimakuTriageEntry> Entries, int Pending);

/// <summary>Sorts untracked Jimaku entries by what an admin would do with them.</summary>
public class JimakuTriageService(JitenDbContext context, JimakuAiringCache airingCache)
{
    public async Task<JimakuTriageResult> TriageAsync(IReadOnlyList<JimakuEntry> entries, MediaType mediaType)
    {
        var hidden = (await context.JimakuHiddenEntries.Select(h => h.JimakuEntryId).ToListAsync()).ToHashSet();
        var decks = await FindDecksAsync(entries, mediaType);
        var requests = await FindRequestsAsync(entries, mediaType, decks);

        // AniList and TMDB ids grow over time, so the shows airing now are looked up in the first requests
        var byPriority = entries.OrderByDescending(e => requests.ContainsKey(e.Id))
                                .ThenByDescending(e => e.AnilistId ?? NumericTmdbId(e))
                                .ToList();
        var airing = await airingCache.GetAsync(byPriority);

        var triaged = entries.Where(e => airing.ContainsKey(e.Id))
                             .Select(e =>
                             {
                                 var show = airing[e.Id];
                                 var deck = decks.GetValueOrDefault(e.Id);
                                 if (deck is { SeasonUncertain: true } && show is { SeasonNumber: null })
                                     deck = deck with { SeasonUncertain = false };
                                 return new JimakuTriageEntry(e.Id, e.Name, e.JapaneseName, e.EnglishName, e.LastModified, hidden.Contains(e.Id),
                                                              ViewOf(show, deck), show, deck, IsIncomplete(show, deck),
                                                              requests.GetValueOrDefault(e.Id));
                             });

        return new JimakuTriageResult(Rank(triaged), entries.Count - airing.Count);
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
               .ThenByDescending(e => e.Airing?.Year ?? 0)
               .ThenByDescending(e => SeasonOrder(e.Airing?.Season))
               .ThenByDescending(e => e.LastModified)
               .ToList();

    private static int SeasonOrder(string? season) => season switch { "Winter" => 1, "Spring" => 2, "Summer" => 3, "Fall" => 4, _ => 0 };

    /// <summary>
    /// The deck of each entry, by catalogue link first and by Japanese title second. An exact title wins between
    /// decks sharing a link, which happens when each season of a drama has its own deck.
    /// </summary>
    public async Task<Dictionary<int, JimakuDeckMatch>> FindDecksAsync(IReadOnlyList<JimakuEntry> entries, MediaType mediaType)
    {
        var keys = entries.ToDictionary(e => e.Id, KeyOf);
        var linkType = mediaType == MediaType.Anime ? LinkType.Anilist : LinkType.Tmdb;

        var linkQuery = context.Set<Link>().AsNoTracking()
                               .Where(l => l.LinkType == linkType && l.Deck.ParentDeckId == null && l.Deck.MediaType == mediaType);
        if (entries.Count == 1 && keys[entries[0].Id]?.Token is { } token)
            linkQuery = linkQuery.Where(l => l.Url.Contains(token));

        var deckIdsByKey = (await linkQuery.Select(l => new { l.DeckId, l.Url }).ToListAsync())
                           .Select(l => (l.DeckId, Key: ExternalUrlParser.TryGetEntityKey(l.Url, out var key) ? key : (ExternalEntityKey?)null))
                           .Where(l => l.Key != null)
                           .ToLookup(l => l.Key!.Value, l => l.DeckId);

        var titles = entries.Select(e => e.JapaneseName).OfType<string>().Where(t => t.Length > 0).Distinct().ToList();
        var deckIdsByTitle = (await context.Decks.AsNoTracking()
                                           .Where(d => d.ParentDeckId == null && d.MediaType == mediaType && titles.Contains(d.OriginalTitle))
                                           .Select(d => new { d.DeckId, d.OriginalTitle })
                                           .ToListAsync())
            .ToLookup(d => d.OriginalTitle, d => d.DeckId);

        var matches = new Dictionary<int, (int DeckId, bool SeasonUncertain)>();
        foreach (var entry in entries)
        {
            var byLink = keys[entry.Id] is { } key ? deckIdsByKey[key].Distinct().ToList() : [];
            var byTitle = entry.JapaneseName is { Length: > 0 } title ? deckIdsByTitle[title].ToList() : [];
            var both = byLink.Intersect(byTitle).ToList();

            if (both.Count > 0)
                matches[entry.Id] = (both.Max(), linkType == LinkType.Tmdb);
            else if (byLink.Count > 0)
                matches[entry.Id] = (byLink.Max(), linkType == LinkType.Tmdb);
            else if (byTitle.Count > 0)
                matches[entry.Id] = (byTitle.Max(), linkType == LinkType.Tmdb);
        }

        var deckIds = matches.Values.Select(m => m.DeckId).Distinct().ToList();
        var decks = await context.Decks.AsNoTracking()
                                 .Where(d => deckIds.Contains(d.DeckId))
                                 .Select(d => new { d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.CoverName, EpisodeCount = d.Children.Count })
                                 .ToDictionaryAsync(d => d.DeckId);

        return matches.Where(m => decks.ContainsKey(m.Value.DeckId))
                      .ToDictionary(m => m.Key, m =>
                      {
                          var d = decks[m.Value.DeckId];
                          return new JimakuDeckMatch(d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.CoverName, d.EpisodeCount,
                                                     m.Value.SeasonUncertain);
                      });
    }

    private async Task<Dictionary<int, JimakuRequestMatch>> FindRequestsAsync(IReadOnlyList<JimakuEntry> entries, MediaType mediaType,
                                                                              IReadOnlyDictionary<int, JimakuDeckMatch> decks)
    {
        var requests = await context.MediaRequests.AsNoTracking()
                                    .WhereActive(mediaType, fulfillableOnly: false)
                                    .Select(r => new
                                    {
                                        r.Id,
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
            var found = KeyOf(entry) is { } key ? byKey[key] : [];
            foreach (var name in new[] { entry.JapaneseName, entry.Name, entry.EnglishName }.OfType<string>())
                found = found.Concat(byTitle[name.Trim()]);
            if (decks.TryGetValue(entry.Id, out var deck))
                found = found.Concat(byDeck[deck.DeckId]);

            if (found.MaxBy(r => r.Votes) is { } top)
                result[entry.Id] = new JimakuRequestMatch(top.Id, top.Votes);
        }

        return result;
    }

    private static ExternalEntityKey? KeyOf(JimakuEntry entry)
    {
        if (entry.Flags.Anime)
            return entry.AnilistId is { } id ? new ExternalEntityKey(LinkType.Anilist, ExternalUrlKind.Anime, id.ToString()) : null;
        return NumericTmdbId(entry) is { } tmdbId ? new ExternalEntityKey(LinkType.Tmdb, ExternalUrlKind.Tv, tmdbId.ToString()) : null;
    }

    private static int? NumericTmdbId(JimakuEntry entry) =>
        entry.TmdbId?.StartsWith("tv:", StringComparison.OrdinalIgnoreCase) == true && int.TryParse(entry.TmdbId.AsSpan(3), out var id) ? id : null;
}

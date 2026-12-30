using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Jimaku;
using Jiten.Core.Data.Providers.Jimaku;
using Jiten.Core.Jimaku;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace Jiten.Parser.Tests.Integration;

public class JimakuTriageTests(JitenWebApplicationFactory factory) : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    private readonly CatalogueHandler _catalogue = new();
    private readonly IConnectionMultiplexer _redis = InMemoryRedis.Create();

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private sealed class CatalogueHandler : HttpMessageHandler
    {
        public Dictionary<string, string> Shows { get; } = [];
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host == "api.themoviedb.org")
            {
                var key = request.RequestUri.Segments[^2].Trim('/') + ":" + request.RequestUri.Segments[^1];
                Requests.Add(key);
                var show = Shows.GetValueOrDefault(key);
                return show == null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(show);
            }

            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Requests.Add(body);
            var ids = JsonDocument.Parse(body).RootElement.GetProperty("variables").GetProperty("ids").EnumerateArray().Select(i => i.GetInt32());
            var media = string.Join(",", ids.Select(i => Shows.GetValueOrDefault(i.ToString())).OfType<string>());
            return Json("{\"data\":{\"Page\":{\"media\":[" + media + "]}}}");
        }

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
    }

    private void Anime(int id, string status, int? episodes, int year, string season = "FALL", int? next = null) =>
        _catalogue.Shows[id.ToString()] = JsonSerializer.Serialize(new
        {
            id, status, episodes, seasonYear = year, season, startDate = new { year }, coverImage = new { medium = "https://img/x.jpg" },
            nextAiringEpisode = next == null ? null : new { episode = next }
        });

    private static JimakuEntry Entry(int id, int? anilistId = null, string? japanese = null, string? tmdbId = null, bool film = false) => new()
    {
        Id = id, Name = $"Show {id}", JapaneseName = japanese, AnilistId = anilistId, TmdbId = tmdbId,
        Flags = new JimakuFlags { Anime = tmdbId == null, Movie = film }, LastModified = DateTime.UtcNow
    };

    private async Task SeedDeck(int id, string title, string url, int episodes, MediaType type = MediaType.Anime)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var deck = new Deck { DeckId = id, OriginalTitle = title, MediaType = type };
        deck.Links.Add(new Link { LinkType = type == MediaType.Anime ? LinkType.Anilist : LinkType.Tmdb, Url = url });
        for (var i = 1; i <= episodes; i++)
            deck.Children.Add(new Deck { DeckId = id + i, OriginalTitle = $"Episode {i}", MediaType = type, DeckOrder = i });
        db.Decks.Add(deck);
        await db.SaveChangesAsync();
    }

    private async Task<JimakuTriageResult> Triage(params JimakuEntry[] entries)
    {
        using var scope = factory.Services.CreateScope();
        var service = Service(scope);

        for (var i = 0; i < 100; i++)
        {
            var result = await service.TriageAsync(entries);
            if (result.Pending == 0)
                return result;
            await Task.Delay(100);
        }

        throw new TimeoutException("The airing lookup never finished.");
    }

    private JimakuTriageService Service(IServiceScope scope) =>
        new(scope.ServiceProvider.GetRequiredService<JitenDbContext>(),
            new JimakuAiringCache(new EpisodeAiringLookup(new HttpClient(_catalogue), "key", NullLogger<EpisodeAiringLookup>.Instance),
                                  _redis, NullLogger<JimakuAiringCache>.Instance));

    private async Task<JimakuCatalogueResult> Catalogue(JimakuCatalogueFilter filter, params JimakuEntry[] entries)
    {
        using var scope = factory.Services.CreateScope();
        var service = Service(scope);
        for (var i = 0; i < 100; i++)
        {
            var result = await service.CatalogueAsync(entries, filter);
            if (result.Pending == 0 && result.Entries.All(e => e.AiringKnown))
                return result;
            await Task.Delay(100);
        }

        throw new TimeoutException("The catalogue lookup never finished.");
    }

    [Fact]
    public async Task TheCatalogueListsEveryEntryAndLooksUpOnlyWhatIsMissing()
    {
        Anime(10, "FINISHED", 12, 2010);
        Anime(20, "FINISHED", 12, 2020);
        Anime(30, "RELEASING", 12, 2026, next: 3);
        await SeedDeck(5000, "済", "https://anilist.co/anime/40", 12);
        JimakuEntry[] entries = [Entry(1, 10, "古い"), Entry(2, 20), Entry(3, 30), Entry(4, 40)];

        using (var scope = factory.Services.CreateScope())
        {
            var first = await Service(scope).CatalogueAsync(entries, new JimakuCatalogueFilter("Missing", null, null, null, 40));
            first.Pending.Should().Be(3);
            first.Entries.Should().HaveCount(3, "rows are listed before their lookup is done").And.OnlyContain(e => !e.AiringKnown);
        }

        var missing = await Catalogue(new JimakuCatalogueFilter("Missing", null, null, null, 40), entries);
        missing.Entries.Select(e => e.Id).Should().Equal(2, 1);
        missing.Counts.Should().BeEquivalentTo(new Dictionary<string, int> { ["Missing"] = 2, ["Airing"] = 1, ["OnJiten"] = 1 });
        string.Concat(_catalogue.Requests).Should().NotContain("40", "a show on Jiten is only looked up when its row is shown");

        (await Catalogue(new JimakuCatalogueFilter("Missing", null, 2015, null, 40), entries)).Entries.Select(e => e.Id).Should().Equal(2);
        (await Catalogue(new JimakuCatalogueFilter("Missing", null, null, 2015, 40), entries)).Entries.Select(e => e.Id).Should().Equal(1);
        (await Catalogue(new JimakuCatalogueFilter("Missing", " 古 ", null, null, 40), entries)).Entries.Select(e => e.Id).Should().Equal(1);
        (await Catalogue(new JimakuCatalogueFilter("Missing", "SHOW", null, null, 1), entries)).Entries.Should().ContainSingle();
        (await Catalogue(new JimakuCatalogueFilter("Missing", null, null, null, 0), entries)).Entries.Should().BeEmpty();
        (await Catalogue(new JimakuCatalogueFilter("Missing", null, null, null, 0, [3]), entries)).Entries.Select(e => e.Id).Should().Equal(3);
    }

    [Fact]
    public async Task FilmsMatchTheirOwnDecksAndNeverASeriesWithTheSameTitle()
    {
        _catalogue.Shows["movie:1"] = """{"release_date":"2004-05-01","poster_path":"/p.jpg"}""";
        Anime(50, "FINISHED", 1, 2016);
        await SeedDeck(5000, "映画", "https://www.themoviedb.org/movie/2-slug", 0, MediaType.Movie);
        await SeedDeck(6000, "同名", "https://anilist.co/anime/77", 12);
        await SeedDeck(7000, "動画", "https://anilist.co/anime/60", 0);

        var result = await Catalogue(new JimakuCatalogueFilter("Missing", null, null, null, 40),
                                     Entry(1, japanese: "同名", tmdbId: "movie:1", film: true), Entry(2, tmdbId: "movie:2", film: true),
                                     Entry(3, 50, film: true), Entry(4, 60, film: true));

        result.Entries.Select(e => (e.Id, e.Year)).Should().Equal((3, 2016), (1, 2004));
        result.Entries[1].Airing!.CoverUrl.Should().EndWith("/p.jpg");
        result.Counts["OnJiten"].Should().Be(2);
    }

    [Fact]
    public async Task SortsAnimeByAiringStateAndPresenceOnJiten()
    {
        Anime(10, "RELEASING", 12, 2026, next: 9);
        Anime(20, "FINISHED", 12, 2010);
        Anime(30, "FINISHED", 12, 2015);
        Anime(40, "FINISHED", 3, 2020);
        await SeedDeck(5000, "別名", "https://anilist.co/anime/30/Some-Slug", 8);
        await SeedDeck(6000, "全部", "https://anilist.co/anime/40", 3);

        var result = await Triage(Entry(1, 10), Entry(2, 20), Entry(3, 30), Entry(4, 40), Entry(5));

        var byId = result.Entries.ToDictionary(e => e.Id);
        byId[1].View.Should().Be(JimakuTriageView.Airing);
        byId[1].Airing!.Episodes.Should().Be(new EpisodeAiring(12, 8, false));
        byId[1].Airing!.Season.Should().Be("Fall");
        byId[2].View.Should().Be(JimakuTriageView.Missing);
        byId[3].View.Should().Be(JimakuTriageView.OnJiten);
        byId[3].DeckIncomplete.Should().BeTrue();
        byId[3].Deck!.EpisodeCount.Should().Be(8);
        byId[4].DeckIncomplete.Should().BeFalse();
        byId[5].View.Should().Be(JimakuTriageView.Missing);
        byId[5].Airing.Should().BeNull();
        result.Entries.FindIndex(e => e.Id == 3).Should().BeLessThan(result.Entries.FindIndex(e => e.Id == 4), "incomplete decks come first");
    }

    [Fact]
    public async Task MatchesADeckByTitleWhenItHasNoAnilistLink()
    {
        await SeedDeck(5000, "薬屋のひとりごと", "https://anilist.co/manga/99", 2);

        var result = await Triage(Entry(1, 99, "薬屋のひとりごと"), Entry(2, 98));

        result.Entries.Single(e => e.Id == 1).Deck!.DeckId.Should().Be(5000);
        result.Entries.Single(e => e.Id == 2).Deck.Should().BeNull();
    }

    [Fact]
    public async Task RequestedShowsComeFirstByVotes()
    {
        Anime(10, "FINISHED", 12, 2001);
        Anime(20, "FINISHED", 12, 2002);
        Anime(30, "FINISHED", 12, 2025);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.MediaRequests.AddRange(
                new MediaRequest { Title = "A", MediaType = MediaType.Anime, RequesterId = TestUsers.UserA, ExternalUrl = "https://anilist.co/anime/10/slug", UpvoteCount = 7 },
                new MediaRequest { Title = "二番", MediaType = MediaType.Anime, RequesterId = TestUsers.UserA, UpvoteCount = 9 },
                new MediaRequest { Title = "Show 3", MediaType = MediaType.Anime, RequesterId = TestUsers.UserA, UpvoteCount = 50, Status = MediaRequestStatus.Completed });
            await db.SaveChangesAsync();
        }

        var result = await Triage(Entry(1, 10), Entry(2, 20, "二番"), Entry(3, 30));

        result.Entries.Select(e => e.Id).Should().Equal(2, 1, 3);
        result.Entries[0].Request!.Votes.Should().Be(9);
        result.Entries[2].Request.Should().BeNull();
    }

    [Fact]
    public async Task ADramaWithSeveralSeasonsIsNotClaimedAsAMatchForItsSeason()
    {
        _catalogue.Shows["tv:1"] = """{"status":"Returning Series","first_air_date":"2015-01-01","seasons":[{"season_number":1,"episode_count":10,"air_date":"2015-01-01"},{"season_number":2,"episode_count":9,"air_date":"2018-01-01"}],"last_episode_to_air":{"season_number":2,"episode_number":9,"air_date":"2018-03-01"},"next_episode_to_air":null}""";
        _catalogue.Shows["tv:2"] = """{"status":"Returning Series","first_air_date":"2015-01-01","seasons":[{"season_number":1,"episode_count":10,"air_date":"2015-01-01"}],"last_episode_to_air":{"season_number":1,"episode_number":10,"air_date":"2015-03-01"},"next_episode_to_air":null}""";
        await SeedDeck(5000, "多", "https://www.themoviedb.org/tv/1-slug", 10, MediaType.Drama);
        await SeedDeck(6000, "単", "https://www.themoviedb.org/tv/2", 4, MediaType.Drama);

        var result = await Triage(Entry(1, tmdbId: "tv:1"), Entry(2, tmdbId: "tv:2"));

        var many = result.Entries.Single(e => e.Id == 1);
        many.View.Should().Be(JimakuTriageView.OnJiten, "the show has not aired for years even though TMDB calls it returning");
        many.Deck!.SeasonUncertain.Should().BeTrue();
        many.DeckIncomplete.Should().BeFalse();
        many.Airing!.SeasonNumber.Should().Be(2);
        many.Airing.Year.Should().Be(2018);

        var one = result.Entries.Single(e => e.Id == 2);
        one.Deck!.SeasonUncertain.Should().BeFalse();
        one.DeckIncomplete.Should().BeTrue();
    }

    [Fact]
    public async Task NewestShowsAreLookedUpFirstFiftyPerRequest()
    {
        var entries = Enumerable.Range(1, 60).Select(i => Entry(i, i)).ToArray();

        await Triage(entries);

        _catalogue.Requests.Should().HaveCount(2);
        JsonDocument.Parse(_catalogue.Requests[0]).RootElement.GetProperty("variables").GetProperty("ids").EnumerateArray()
                    .Select(i => i.GetInt32()).Should().Equal(Enumerable.Range(11, 50).Reverse());
    }

    [Fact]
    public async Task ALaterVisitAsksAnilistOnlyAboutNewShows()
    {
        Anime(10, "FINISHED", 12, 2010);
        Anime(20, "RELEASING", 12, 2026, next: 3);
        Anime(30, "FINISHED", 12, 2015);

        await Triage(Entry(1, 10), Entry(2, 20), Entry(3, 99));
        var again = await Triage(Entry(1, 10), Entry(2, 20), Entry(3, 99));
        _catalogue.Requests.Should().ContainSingle("a new cache instance, as after a deploy, still finds the stored states");
        again.Entries.Single(e => e.Id == 2).Airing!.Episodes.Should().Be(new EpisodeAiring(12, 2, false));
        again.Entries.Single(e => e.Id == 3).Airing.Should().BeNull();

        await Triage(Entry(1, 10), Entry(4, 30));
        _catalogue.Requests.Should().HaveCount(2);
        JsonDocument.Parse(_catalogue.Requests[1]).RootElement.GetProperty("variables").GetProperty("ids").EnumerateArray()
                    .Select(i => i.GetInt32()).Should().Equal(30);
    }

    [Fact]
    public async Task AnAdminCanCorrectAFilesNumberAndTitleUntilItIsInTheDeck()
    {
        await SeedDeck(500, "番組", "https://anilist.co/anime/5", 1);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.JimakuSources.Add(new JimakuSource
            {
                DeckId = 500, JimakuEntryId = 5, FilePattern = "Show*.srt",
                Files =
                [
                    new JimakuTrackedFile { FileName = "Show 1.srt", EpisodeNumber = 1, Status = JimakuFileStatus.Imported },
                    new JimakuTrackedFile { FileName = "Show 2.srt", EpisodeNumber = 22, Status = JimakuFileStatus.Held }
                ]
            });
            await db.SaveChangesAsync();
        }

        async Task<HttpResponseMessage> Edit(object body, bool admin = true)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/admin/jimaku-trackers/500/files/episode") { Content = JsonContent.Create(body) };
            return await _client.SendAsync(admin ? request.WithAdmin() : request.WithUser(TestUsers.UserA));
        }

        async Task<JimakuTrackedFile> Stored()
        {
            using var scope = factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<JitenDbContext>().JimakuTrackedFiles.SingleAsync(f => f.FileName == "Show 2.srt");
        }

        (await Edit(new { fileName = "Show 2.srt", episodeNumber = 2 }, admin: false)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Edit(new { fileName = "Show 2.srt", episodeNumber = -1 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Edit(new { fileName = "Show 1.srt", episodeNumber = 2 })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await Edit(new { fileName = "Show 2.srt", episodeTitle = " 二輪目 " })).StatusCode.Should().Be(HttpStatusCode.OK);
        var titled = await Stored();
        (titled.EpisodeNumber, titled.EpisodeNumberManual, titled.EpisodeTitle).Should().Be((22, false, "二輪目"));

        (await Edit(new { fileName = "Show 2.srt", episodeNumber = 2 })).StatusCode.Should().Be(HttpStatusCode.OK);
        var numbered = await Stored();
        (numbered.EpisodeNumber, numbered.EpisodeNumberManual, numbered.EpisodeTitle).Should().Be((2, true, null));
    }

    [Fact]
    public async Task HidingIsForAdminsAndCanBeUndone()
    {
        const string url = "/api/admin/jimaku-trackers/hidden/7";
        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, url).WithUser(TestUsers.UserA))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        for (var i = 0; i < 2; i++)
            (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, url).WithAdmin())).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Triage(Entry(7), Entry(8))).Entries.Where(e => e.Hidden).Select(e => e.Id).Should().Equal(7);

        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, url).WithAdmin())).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Triage(Entry(7))).Entries.Should().OnlyContain(e => !e.Hidden);
    }
}

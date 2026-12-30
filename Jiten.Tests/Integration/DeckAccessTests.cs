using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StackExchange.Redis;

namespace Jiten.Parser.Tests.Integration;

public class DeckAccessTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private const int DeckId = 71;
    private const int SeriesId = 71;

    private readonly HttpClient _client = factory.CreateClient();
    private int _studyDeckId;

    private IDatabase Redis => factory.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        await db.DeckWords.ExecuteDeleteAsync();
        await db.Definitions.ExecuteDeleteAsync();
        await db.WordForms.ExecuteDeleteAsync();
        await db.JMDictWords.ExecuteDeleteAsync();
        await db.WordKanjis.ExecuteDeleteAsync();
        await db.Kanjis.ExecuteDeleteAsync();
        db.Kanjis.Add(new Kanji { Character = "語", StrokeCount = 14, Meanings = ["word"], OnReadings = [], KunReadings = [] });

        db.Decks.Add(new Deck { DeckId = DeckId, OriginalTitle = "Deck", MediaType = MediaType.Novel, WordCount = 10, DifficultyOverride = -1 });
        for (var wordId = 1; wordId <= 3; wordId++)
        {
            db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["n"] });
            db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 0, Text = $"語{wordId}", RubyText = $"語{wordId}", FormType = JmDictFormType.KanjiForm });
            db.WordKanjis.Add(new WordKanji { WordId = wordId, ReadingIndex = 0, KanjiCharacter = "語", Position = 0 });
            db.DeckWords.Add(new DeckWord { DeckId = DeckId, WordId = wordId, ReadingIndex = 0, Occurrences = wordId });
        }

        await db.SaveChangesAsync();
        var series = new Series { SeriesId = SeriesId, OriginalTitle = "Series", Kind = SeriesKind.Series };
        series.Members.Add(new SeriesMember { SeriesId = SeriesId, DeckId = DeckId });
        db.Series.Add(series);
        await db.SaveChangesAsync();

        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var studyDeck = new UserStudyDeck { UserId = TestUsers.UserA, DeckType = StudyDeckType.MediaDeck, DeckId = DeckId, Name = "Deck", DownloadType = (int)DeckDownloadType.Full };
        userDb.UserStudyDecks.Add(studyDeck);
        userDb.UserDeckPreferences.Add(new UserDeckPreference { UserId = TestUsers.UserA, DeckId = DeckId, Status = DeckStatus.Ongoing });
        await userDb.SaveChangesAsync();
        _studyDeckId = studyDeck.UserStudyDeckId;
        await factory.ConfigureProfileAsync(TestUsers.UserA, isPublic: true, isMediaListPublic: true);
    }

    public Task DisposeAsync()
    {
        SetQuotaResult(0);
        return Task.CompletedTask;
    }

    private void SetQuotaResult(int result) =>
        Mock.Get(Redis).Setup(db => db.ScriptEvaluateAsync(It.IsAny<string>(), It.IsAny<RedisKey[]>(), It.IsAny<RedisValue[]>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisResult.Create(new RedisValue[] { result, DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() }));

    private HttpRequestMessage ListRequest(string route) => route switch
    {
        "deck" => new(HttpMethod.Get, $"/api/media-deck/{DeckId}/vocabulary"),
        "kanji" => new(HttpMethod.Get, $"/api/media-deck/{DeckId}/kanji"),
        "group" => new(HttpMethod.Get, $"/api/media-group/vocabulary?kind=2&id={SeriesId}"),
        "study" => new(HttpMethod.Get, $"/api/srs/study-decks/{_studyDeckId}/vocabulary"),
        "study-download" => Download($"/api/srs/study-decks/{_studyDeckId}/download"),
        "profile-download" => Download($"/api/user/profile/{TestUsers.UserA}/media-list/{(int)DeckStatus.Ongoing}/download"),
        "deck-download" => Download($"/api/media-deck/{DeckId}/download"),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    private static HttpRequestMessage Download(string url) =>
        new HttpRequestMessage(HttpMethod.Post, url).WithJsonContent(new DeckDownloadRequest { Format = DeckFormat.Csv, DownloadType = DeckDownloadType.Full, Order = DeckOrder.Chronological });

    [Theory]
    [InlineData("deck")]
    [InlineData("group")]
    [InlineData("study")]
    [InlineData("study-download")]
    [InlineData("profile-download")]
    [InlineData("deck-download")]
    public async Task EveryListRoute_CountsTheSourceDeck_AndStopsAtTheDeckQuota(string route)
    {
        SetQuotaResult(1);

        var response = await _client.SendAsync(ListRequest(route).WithUser(TestUsers.UserA));

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter.Should().NotBeNull();
        Mock.Get(Redis).Verify(db => db.ScriptEvaluateAsync(It.IsAny<string>(), It.IsAny<RedisKey[]>(),
                                                          It.Is<RedisValue[]>(a => a[0] == DeckId.ToString() && a[8] == (route.EndsWith("download") ? 1 : 0) && a[10] == 0), It.IsAny<CommandFlags>()));
    }

    [Theory]
    [InlineData("deck")]
    [InlineData("group")]
    [InlineData("deck-download")]
    [InlineData("profile-download")]
    public async Task AGuestPastTheFreeDecks_IsAskedForTheCaptcha(string route)
    {
        SetQuotaResult(3);

        var response = await _client.SendAsync(ListRequest(route));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("guestCheck").GetBoolean().Should().BeTrue();
        body.GetProperty("message").GetString().Should().Contain("API key");
        Mock.Get(Redis).Verify(db => db.ScriptEvaluateAsync(It.IsAny<string>(), It.IsAny<RedisKey[]>(),
                                                          It.Is<RedisValue[]>(a => a[10] == DeckAccessBudget.GuestDecksBeforeCheck), It.IsAny<CommandFlags>()));
    }

    [Theory]
    [InlineData("solved", HttpStatusCode.NoContent)]
    [InlineData(StubRecaptchaHandler.ForeignSiteToken, HttpStatusCode.BadRequest)]
    [InlineData("", HttpStatusCode.BadRequest)]
    public async Task ASolvedCaptcha_SavesAPassForTheVisitor(string token, HttpStatusCode expected)
    {
        Mock.Get(Redis).Invocations.Clear();

        var response = await _client.PostAsync("/api/guest-pass", System.Net.Http.Json.JsonContent.Create(new { recaptchaResponse = token }));

        response.StatusCode.Should().Be(expected);
        var saved = Mock.Get(Redis).Invocations.Count(i => i.Method.Name == nameof(IDatabase.StringSetAsync) && i.Arguments[0].ToString()!.StartsWith("deckpass:ip:"));
        saved.Should().Be(expected == HttpStatusCode.NoContent ? 1 : 0);
    }

    [Theory]
    [InlineData("deck", 3)]
    [InlineData("group", 3)]
    [InlineData("study", 3)]
    public async Task EveryPagedList_CountsItsRows_AndStopsAtTheRowBudget(string route, int rows)
    {
        var user = Guid.NewGuid().ToString();
        if (route == "study") user = TestUsers.UserA;
        var key = $"deckrowsday:{DateTime.UtcNow:yyyyMMdd}:user:user:{user}";
        await Redis.KeyDeleteAsync(key);

        var first = await _client.SendAsync(ListRequest(route).WithUser(user));
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        ((int)await Redis.StringGetAsync(key)).Should().Be(rows);

        await Redis.StringIncrementAsync(key, 60_000);
        var second = await _client.SendAsync(ListRequest(route).WithUser(user));
        await Redis.KeyDeleteAsync(key);

        second.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await second.Content.ReadAsStringAsync()).Should().StartWith("Daily limit of 60,000 list words reached.");
    }

    [Theory]
    [InlineData("deck")]
    [InlineData("kanji")]
    [InlineData("group")]
    [InlineData("deck-download")]
    [InlineData("profile-download")]
    public async Task AnInvalidToken_IsRefusedOnPublicListRoutes_WhereAGuestIsServed(string route)
    {
        var forged = ListRequest(route);
        forged.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "junk");
        (await _client.SendAsync(forged)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await _client.SendAsync(ListRequest(route))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TheKanjiList_HasItsOwnDailyQuota_AndCountsNoRows()
    {
        var rowsKey = $"deckrowsday:{DateTime.UtcNow:yyyyMMdd}:user:user:{TestUsers.UserA}";
        var before = await Redis.StringGetAsync(rowsKey);

        (await _client.SendAsync(ListRequest("kanji"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsync(ListRequest("kanji").WithUser(TestUsers.UserA))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Redis.StringGetAsync(rowsKey)).Should().Be(before);
        Mock.Get(Redis).Verify(db => db.ScriptEvaluateAsync(It.IsAny<string>(), It.Is<RedisKey[]>(k => k[0].ToString().StartsWith("kanjiopens:") && k[0].ToString().Contains(":ip:")),
                                                          It.Is<RedisValue[]>(a => a[0] == DeckId.ToString() && a[5] == 0 && a[8] == 0 && a[10] == 0), It.IsAny<CommandFlags>()));

        SetQuotaResult(1);
        (await _client.SendAsync(ListRequest("kanji"))).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }
}

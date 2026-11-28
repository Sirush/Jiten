using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class KanjiCardManagementTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    private static readonly string[] Characters = ["鬱", "鬻", "魑", "魍", "魎", "魘", "鮟", "鯨", "鰻", "鱈"];
    private const string UnknownCharacter = "猫";
    private static readonly int[] WordIds = [7_320_001, 7_320_002, 7_320_003, 7_320_004, 7_320_005];

    private DateTime _now;

    public async Task InitializeAsync()
    {
        _now = DateTime.UtcNow;
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.FsrsReviewLogs.ExecuteDeleteAsync();
        await userDb.FsrsCards.ExecuteDeleteAsync();
        await userDb.UserFsrsSettings.ExecuteDeleteAsync();
        await userDb.UserKanjiFsrsSettings.ExecuteDeleteAsync();
        await userDb.UserKanjiGrids.ExecuteDeleteAsync();

        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        if (!await db.Kanjis.AnyAsync(k => k.Character == Characters[0]))
        {
            db.Kanjis.Add(Kanji(Characters[0], "gloom", grade: 6));
            db.Kanjis.AddRange(Characters.Skip(1).Select(c => Kanji(c, "rare")));
            foreach (var wordId in WordIds)
            {
                db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["noun"] });
                db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = ["thing"], PartsOfSpeech = ["noun"] });
                db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 0, Text = $"語{wordId}", RubyText = $"語{wordId}", FormType = JmDictFormType.KanjiForm });
            }

            await db.SaveChangesAsync();
        }

        scope.ServiceProvider.GetRequiredService<Jiten.Api.Services.IKanjiKnowledgeService>().InvalidateAll(TestUsers.UserA);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static Kanji Kanji(string character, string meaning, short? grade = null) =>
        new()
        {
            Character = character, Meanings = [meaning], OnReadings = ["ウツ"], KunReadings = ["ふさぐ"], StrokeCount = 29, Grade = grade,
            JlptLevel = TestKanji.JlptLevelOf(character)
        };

    private async Task<long> SeedKanji(string character, FsrsState state, double? stability = null, double? difficulty = null, int lapses = 0,
                                       double dueDays = 0, double? lastReviewDays = null, double createdDays = 0, bool withLog = false,
                                       string userId = TestUsers.UserA)
    {
        var card = FsrsCard.ForKanji(userId, character, state, due: _now.AddDays(dueDays),
                                     lastReview: lastReviewDays == null ? null : _now.AddDays(lastReviewDays.Value));
        card.Stability = stability;
        card.Difficulty = difficulty;
        card.Lapses = lapses;
        card.CreatedAt = _now.AddDays(-createdDays);
        return await Persist(card, withLog);
    }

    private async Task<long> SeedWord(int wordId, FsrsState state, double? stability = null, int lapses = 0, double dueDays = 0,
                                      double? lastReviewDays = null, bool withLog = false)
    {
        var card = new FsrsCard(TestUsers.UserA, wordId, 0, state: state, due: _now.AddDays(dueDays),
                                lastReview: lastReviewDays == null ? null : _now.AddDays(lastReviewDays.Value))
                   {
                       Stability = stability, Lapses = lapses
                   };
        return await Persist(card, withLog);
    }

    private async Task<long> Persist(FsrsCard card, bool withLog)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();
        if (withLog)
        {
            userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Good, _now.AddDays(-30)) { State = FsrsState.Review });
            await userDb.SaveChangesAsync();
        }

        return card.CardId;
    }

    private async Task<FsrsCard> KanjiCard(string character, string userId = TestUsers.UserA)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.KanjiCards.AsNoTracking().SingleAsync(c => c.UserId == userId && c.KanjiCharacter == character);
    }

    private async Task<int> KanjiCardCount()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.KanjiCards.CountAsync();
    }

    private async Task<string> WordSnapshot()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var rows = await userDb.WordCards.AsNoTracking()
                               .OrderBy(c => c.CardId)
                               .Select(c => new { c.CardId, c.UserId, c.State, c.Step, c.Stability, c.Difficulty, c.StabilityFast, c.Due, c.LastReview, c.Lapses })
                               .ToListAsync();
        return JsonSerializer.Serialize(rows);
    }

    private Task<HttpResponseMessage> Post(string path, object body, string userId = TestUsers.UserA)
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, path).WithUser(userId).WithJsonContent(body));

    private async Task<JsonElement> Json(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> List(string query = "")
        => await Json(await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/srs/kanji/cards{query}").WithUser(TestUsers.UserA)));

    private static List<string> CharactersOf(JsonElement page)
        => page.GetProperty("data").EnumerateArray().Select(r => r.GetProperty("character").GetString()!).ToList();

    private async Task<JsonElement> Preview(object body) => await Json(await Post("/api/srs/kanji/mass-action/preview", body));

    private async Task<int> Execute(object body)
    {
        var result = await Json(await Post("/api/srs/kanji/mass-action/execute", body));
        return result.GetProperty("affectedCount").GetInt32();
    }

    private async Task SeedListCards()
    {
        await SeedKanji(Characters[0], FsrsState.Review, 10, 5, 0, dueDays: 1, lastReviewDays: -3, createdDays: 10);
        await SeedKanji(Characters[1], FsrsState.Review, 30, 3, 2, dueDays: 5, lastReviewDays: -1, createdDays: 5);
        await SeedKanji(Characters[2], FsrsState.Suspended, 8, 7, 4, dueDays: 3, lastReviewDays: -2, createdDays: 8);
        await SeedKanji(Characters[3], FsrsState.Learning, dueDays: 0, createdDays: 1);
        await SeedKanji(Characters[4], FsrsState.Mastered, dueDays: 30, lastReviewDays: -4, createdDays: 20);
        await SeedKanji(Characters[5], FsrsState.Review, 2, 9, 1, dueDays: -1, lastReviewDays: -2, createdDays: 2);
    }

    [Fact]
    public async Task List_PagesFiltersAndSorts_ForTheCurrentUsersKanjiCardsOnly()
    {
        await SeedListCards();
        await SeedKanji(Characters[6], FsrsState.Review, 5, 5, 0, dueDays: 1, userId: TestUsers.UserB);
        await SeedWord(WordIds[0], FsrsState.Review, 5);

        var all = await List();
        all.GetProperty("totalItems").GetInt32().Should().Be(6);
        CharactersOf(all).Should().Equal(Characters[5], Characters[3], Characters[0], Characters[2], Characters[1], Characters[4]);

        var page = await List("?limit=2&offset=2");
        page.GetProperty("totalItems").GetInt32().Should().Be(6);
        page.GetProperty("pageSize").GetInt32().Should().Be(2);
        page.GetProperty("currentOffset").GetInt32().Should().Be(2);
        CharactersOf(page).Should().Equal(Characters[0], Characters[2]);

        (await List("?limit=1000")).GetProperty("pageSize").GetInt32().Should().Be(100);

        var review = await List($"?stateFilter={(int)FsrsState.Review}");
        review.GetProperty("totalItems").GetInt32().Should().Be(3);
        CharactersOf(review).Should().BeEquivalentTo(Characters[0], Characters[1], Characters[5]);

        var reviewOrSuspended = await List($"?stateFilter={(int)FsrsState.Review}&stateFilter={(int)FsrsState.Suspended}");
        reviewOrSuspended.GetProperty("totalItems").GetInt32().Should().Be(4);

        CharactersOf(await List($"?stateFilter={(int)FsrsState.Review}&sortBy=stability&sortOrder=Descending"))
            .Should().Equal(Characters[1], Characters[0], Characters[5]);
        CharactersOf(await List($"?stateFilter={(int)FsrsState.Review}&sortBy=difficulty&sortOrder=Descending"))
            .Should().Equal(Characters[5], Characters[0], Characters[1]);
        CharactersOf(await List($"?stateFilter={(int)FsrsState.Review}&sortBy=lastReview&sortOrder=Descending"))
            .Should().Equal(Characters[1], Characters[5], Characters[0]);
        CharactersOf(await List("?sortBy=created")).Should().Equal(Characters[4], Characters[0], Characters[2], Characters[1], Characters[5], Characters[3]);
        CharactersOf(await List("?sortBy=lapses&sortOrder=Descending&limit=3")).Should().Equal(Characters[2], Characters[1], Characters[5]);

        CharactersOf(await List("?minLapses=2")).Should().BeEquivalentTo(Characters[1], Characters[2]);
        CharactersOf(await List("?maxLapses=0")).Should().BeEquivalentTo(Characters[0], Characters[3], Characters[4]);

        var today = DateOnly.FromDateTime(_now);
        var windowed = await List($"?dateType=due&dateFrom={today.AddDays(4):yyyy-MM-dd}&dateTo={today.AddDays(7):yyyy-MM-dd}");
        CharactersOf(windowed).Should().BeEquivalentTo(Characters[1]);
    }

    [Fact]
    public async Task List_ReturnsKanjiShapedRows_WithMeaningGradeAndJlpt()
    {
        await SeedListCards();

        var rows = (await List("?sortBy=created")).GetProperty("data").EnumerateArray().ToList();
        var gloom = rows.Single(r => r.GetProperty("character").GetString() == Characters[0]);
        gloom.GetProperty("meanings")[0].GetString().Should().Be("gloom");
        gloom.GetProperty("grade").GetInt32().Should().Be(6);
        gloom.GetProperty("jlptLevel").ValueKind.Should().Be(JsonValueKind.Null, "鬱 is in no JLPT level");
        gloom.GetProperty("state").GetInt32().Should().Be((int)FsrsState.Review);
        gloom.GetProperty("difficulty").GetDouble().Should().Be(5);
        gloom.GetProperty("stability").GetDouble().Should().BeGreaterThan(0);
        gloom.GetProperty("lapses").GetInt32().Should().Be(0);
        gloom.GetProperty("lastReview").ValueKind.Should().Be(JsonValueKind.String);
        gloom.TryGetProperty("wordId", out _).Should().BeFalse();

        var fresh = rows.Single(r => r.GetProperty("character").GetString() == Characters[3]);
        fresh.GetProperty("meanings")[0].GetString().Should().Be("rare");
        fresh.GetProperty("grade").ValueKind.Should().Be(JsonValueKind.Null);
        fresh.GetProperty("stability").ValueKind.Should().Be(JsonValueKind.Null);
        fresh.GetProperty("lastReview").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("?sortBy=bogus")]
    [InlineData("?stateFilter=99")]
    [InlineData("?dateType=bogus")]
    [InlineData("?minLapses=-1")]
    [InlineData("?minLapses=3&maxLapses=1")]
    public async Task List_RejectsInvalidFilters(string query)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/srs/kanji/cards{query}").WithUser(TestUsers.UserA));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task SeedMixed()
    {
        await SeedKanji(Characters[0], FsrsState.Review, 10, 5, 3, dueDays: 2, lastReviewDays: -1, withLog: true);
        await SeedKanji(Characters[1], FsrsState.Review, 20, 4, 0, dueDays: 4, lastReviewDays: -2, withLog: true);
        await SeedKanji(Characters[2], FsrsState.Suspended, 8, 6, 0, dueDays: 6, lastReviewDays: -3, withLog: true);
        await SeedKanji(Characters[3], FsrsState.Suspended, dueDays: 0);
        await SeedKanji(Characters[4], FsrsState.Mastered, dueDays: 0);
        await SeedKanji(Characters[5], FsrsState.Blacklisted, lapses: 2, dueDays: 0, withLog: true);
        await SeedKanji(Characters[6], FsrsState.Learning, dueDays: 0);
        await SeedKanji(Characters[7], FsrsState.Review, 15, 5, 1, dueDays: 3, lastReviewDays: -1, withLog: true, userId: TestUsers.UserB);

        await SeedWord(WordIds[0], FsrsState.Review, 10, lapses: 3, dueDays: 2, lastReviewDays: -1, withLog: true);
        await SeedWord(WordIds[1], FsrsState.Review, 20, dueDays: 4, lastReviewDays: -2, withLog: true);
        await SeedWord(WordIds[2], FsrsState.Suspended, 8, dueDays: 6, lastReviewDays: -3, withLog: true);
        await SeedWord(WordIds[3], FsrsState.Mastered, dueDays: 0);
        await SeedWord(WordIds[4], FsrsState.Blacklisted, lapses: 2, dueDays: 0);
    }

    [Fact]
    public async Task ChangeState_PreviewCountEqualsExecute_AndOnlyKanjiCardsOfTheUserChange()
    {
        await SeedMixed();
        var wordsBefore = await WordSnapshot();
        var otherUserBefore = await KanjiCard(Characters[7], TestUsers.UserB);

        var body = new { action = "change-state", targetState = (int)FsrsState.Suspended, stateFilter = new[] { (int)FsrsState.Review } };
        (await Preview(body)).GetProperty("totalItems").GetInt32().Should().Be(2);
        (await Execute(body)).Should().Be(2);

        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Suspended);
        (await KanjiCard(Characters[1])).State.Should().Be(FsrsState.Suspended);
        (await KanjiCard(Characters[2])).State.Should().Be(FsrsState.Suspended);
        (await KanjiCard(Characters[4])).State.Should().Be(FsrsState.Mastered);
        (await KanjiCard(Characters[7], TestUsers.UserB)).Should().BeEquivalentTo(otherUserBefore, o => o.Excluding(c => c.ReviewLogs));
        (await WordSnapshot()).Should().Be(wordsBefore);
    }

    [Fact]
    public async Task ChangeState_ToLearning_StartsTheCardNow()
    {
        await SeedMixed();

        var body = new { action = "change-state", targetState = (int)FsrsState.Learning, stateFilter = new[] { (int)FsrsState.Mastered } };
        (await Execute(body)).Should().Be(1);

        var card = await KanjiCard(Characters[4]);
        card.State.Should().Be(FsrsState.Learning);
        card.Step.Should().Be(0);
    }

    [Fact]
    public async Task ClearLapses_PreviewCountsOnlyCardsWithLapses_AndWordsAreUntouched()
    {
        await SeedMixed();
        var wordsBefore = await WordSnapshot();

        var body = new { action = "clear-lapses" };
        (await Preview(body)).GetProperty("totalItems").GetInt32().Should().Be(2);
        (await Execute(body)).Should().Be(2);

        (await KanjiCard(Characters[0])).Lapses.Should().Be(0);
        (await KanjiCard(Characters[5])).Lapses.Should().Be(0);
        (await WordSnapshot()).Should().Be(wordsBefore);
    }

    [Fact]
    public async Task PushDue_MovesMatchingKanjiCards_AndStaggersByBatch()
    {
        await SeedMixed();
        var wordsBefore = await WordSnapshot();
        var first = await KanjiCard(Characters[0]);
        var second = await KanjiCard(Characters[1]);

        var plain = new { action = "push-due", pushDays = 3, stateFilter = new[] { (int)FsrsState.Review } };
        (await Preview(plain)).GetProperty("totalItems").GetInt32().Should().Be(2);
        (await Execute(plain)).Should().Be(2);
        (await KanjiCard(Characters[0])).Due.Should().BeCloseTo(first.Due.AddDays(3), TimeSpan.FromSeconds(2));
        (await KanjiCard(Characters[1])).Due.Should().BeCloseTo(second.Due.AddDays(3), TimeSpan.FromSeconds(2));

        var staggered = new { action = "push-due", pushDays = 1, staggerBatchSize = 1, stateFilter = new[] { (int)FsrsState.Review } };
        (await Execute(staggered)).Should().Be(2);
        (await KanjiCard(Characters[0])).Due.Should().BeCloseTo(first.Due.AddDays(4), TimeSpan.FromSeconds(2));
        (await KanjiCard(Characters[1])).Due.Should().BeCloseTo(second.Due.AddDays(5), TimeSpan.FromSeconds(2));
        (await WordSnapshot()).Should().Be(wordsBefore);
    }

    [Fact]
    public async Task ResetSchedule_ClearsTheScheduleOfMatchingKanjiCards_AndNeedsAFilter()
    {
        await SeedMixed();
        var wordsBefore = await WordSnapshot();

        (await Post("/api/srs/kanji/mass-action/execute", new { action = "reset-schedule" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Post("/api/srs/kanji/mass-action/execute", new { action = "restore-state" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = new { action = "reset-schedule", stateFilter = new[] { (int)FsrsState.Suspended } };
        (await Preview(body)).GetProperty("totalItems").GetInt32().Should().Be(2);
        (await Execute(body)).Should().Be(2);

        var reset = await KanjiCard(Characters[2]);
        reset.State.Should().Be(FsrsState.Learning);
        reset.Stability.Should().BeNull();
        reset.Difficulty.Should().BeNull();
        reset.LastReview.Should().BeNull();
        reset.Lapses.Should().Be(0);
        (await KanjiCard(Characters[0])).Stability.Should().Be(10);
        (await WordSnapshot()).Should().Be(wordsBefore);
    }

    [Fact]
    public async Task RestoreState_MirrorsTheWordAction_NeverDeletesAndNeverLeavesANewCard()
    {
        await SeedMixed();
        var wordsBefore = await WordSnapshot();
        var cardsBefore = await KanjiCardCount();

        var held = new[] { (int)FsrsState.Suspended, (int)FsrsState.Mastered, (int)FsrsState.Blacklisted };
        var body = new { action = "restore-state", stateFilter = held };
        (await Preview(body)).GetProperty("totalItems").GetInt32().Should().Be(4);
        (await Execute(body)).Should().Be(4);

        (await KanjiCard(Characters[2])).State.Should().Be(FsrsState.Review);
        (await KanjiCard(Characters[5])).State.Should().Be(FsrsState.Learning);
        (await KanjiCard(Characters[3])).State.Should().Be(FsrsState.Learning);
        (await KanjiCard(Characters[4])).State.Should().Be(FsrsState.Learning);
        (await KanjiCard(Characters[4])).Step.Should().Be(0);
        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Review);
        (await KanjiCardCount()).Should().Be(cardsBefore);
        (await WordSnapshot()).Should().Be(wordsBefore);
    }

    [Fact]
    public async Task RestoreState_PreviewIgnoresCardsThatAreNotHeld()
    {
        await SeedMixed();

        var body = new { action = "restore-state", stateFilter = new[] { (int)FsrsState.Review, (int)FsrsState.Suspended } };
        (await Preview(body)).GetProperty("totalItems").GetInt32().Should().Be(2);
        (await Execute(body)).Should().Be(2);
        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Review);
    }

    [Fact]
    public async Task LapseAndDateFilters_NarrowPreviewAndExecuteAlike()
    {
        await SeedMixed();
        var today = DateOnly.FromDateTime(_now);

        var lapses = new { action = "change-state", targetState = (int)FsrsState.Blacklisted, minLapses = 1, maxLapses = 3 };
        (await Preview(lapses)).GetProperty("totalItems").GetInt32().Should().Be(2);
        (await Execute(lapses)).Should().Be(2);
        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Blacklisted);

        var window = new
                     {
                         action = "change-state", targetState = (int)FsrsState.Suspended, dateType = "due",
                         dateFrom = today.AddDays(3), dateTo = today.AddDays(8)
                     };
        var previewed = (await Preview(window)).GetProperty("totalItems").GetInt32();
        previewed.Should().Be(2);
        (await Execute(window)).Should().Be(previewed);
        (await KanjiCard(Characters[1])).State.Should().Be(FsrsState.Suspended);
        (await KanjiCard(Characters[2])).State.Should().Be(FsrsState.Suspended);
    }

    [Theory]
    [InlineData("delete-cards")]
    [InlineData("forget")]
    [InlineData("nonsense")]
    public async Task ArchiveAndDeleteActions_AreRejected_AndNothingChanges(string action)
    {
        await SeedMixed();
        var cardsBefore = await KanjiCardCount();

        var body = new { action, stateFilter = new[] { (int)FsrsState.Review } };
        (await Post("/api/srs/kanji/mass-action/preview", body)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Post("/api/srs/kanji/mass-action/execute", body)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await KanjiCardCount()).Should().Be(cardsBefore);
    }

    [Fact]
    public async Task Execute_ValidatesItsParameters()
    {
        await SeedMixed();

        (await Post("/api/srs/kanji/mass-action/execute", new { action = "change-state", targetState = (int)FsrsState.Review }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Post("/api/srs/kanji/mass-action/execute", new { action = "push-due" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Post("/api/srs/kanji/mass-action/execute", new { action = "push-due", pushDays = 1000 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Preview_PagesTheMatchingCards_InDueOrder()
    {
        await SeedMixed();

        var page = await Preview(new { action = "change-state", stateFilter = new[] { (int)FsrsState.Review }, limit = 1, offset = 1 });
        page.GetProperty("totalItems").GetInt32().Should().Be(2);
        page.GetProperty("pageSize").GetInt32().Should().Be(1);
        CharactersOf(page).Should().Equal(Characters[1]);
        page.GetProperty("data")[0].GetProperty("meanings")[0].GetString().Should().Be("rare");
    }

    [Fact]
    public async Task WordMassActionPreview_IsUnchangedByKanjiCards()
    {
        await SeedWord(WordIds[0], FsrsState.Review, 10, lapses: 1, dueDays: 2, lastReviewDays: -1, withLog: true);
        await SeedWord(WordIds[1], FsrsState.Suspended, 8, dueDays: 6, lastReviewDays: -3, withLog: true);
        await SeedWord(WordIds[2], FsrsState.Mastered, dueDays: 0);

        var bodies = new object[]
                     {
                         new { action = "change-state" },
                         new { action = "clear-lapses" },
                         new { action = "change-state", stateFilter = new[] { (int)FsrsState.Review, (int)FsrsState.Suspended } },
                         new { action = "reset-schedule", stateFilter = new[] { (int)FsrsState.Mastered } }
                     };

        var before = new List<string>();
        foreach (var body in bodies)
            before.Add(await (await Post("/api/srs/mass-action/preview", body)).Content.ReadAsStringAsync());

        await SeedKanji(Characters[0], FsrsState.Review, 10, 5, 3, dueDays: 2, lastReviewDays: -1, withLog: true);
        await SeedKanji(Characters[1], FsrsState.Suspended, 8, 6, 1, dueDays: 1, lastReviewDays: -1, withLog: true);
        await SeedKanji(Characters[2], FsrsState.Mastered, dueDays: 0);

        for (var i = 0; i < bodies.Length; i++)
            (await (await Post("/api/srs/mass-action/preview", bodies[i])).Content.ReadAsStringAsync()).Should().Be(before[i]);

        (await Post("/api/srs/mass-action/execute", new { action = "clear-lapses" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await KanjiCard(Characters[0])).Lapses.Should().Be(3);
    }

    [Fact]
    public async Task BulkSetState_HandlesTrackedUntrackedAndUnknownCharacters()
    {
        await SeedKanji(Characters[0], FsrsState.Review, 10, 5, 2, dueDays: 1, lastReviewDays: -1, withLog: true);
        await SeedKanji(Characters[1], FsrsState.Suspended, dueDays: 0);
        await SeedWord(WordIds[0], FsrsState.Review, 10, dueDays: 1, lastReviewDays: -1, withLog: true);
        var wordsBefore = await WordSnapshot();

        var characters = new[] { Characters[0], Characters[1], Characters[8], Characters[8], UnknownCharacter };
        var added = await Json(await Post("/api/srs/kanji/set-state-bulk", new { characters, state = "neverForget-add" }));
        added.GetProperty("affectedCount").GetInt32().Should().Be(3);
        added.GetProperty("skippedUnknown").GetInt32().Should().Be(1);

        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Mastered);
        (await KanjiCard(Characters[1])).State.Should().Be(FsrsState.Mastered);
        var created = await KanjiCard(Characters[8]);
        created.State.Should().Be(FsrsState.Mastered);
        created.CardType.Should().Be(CardType.Kanji);
        created.WordId.Should().BeNull();
        created.Source.Should().Be(CardSource.MassAction);
        created.LastReview.Should().NotBeNull();
        (await KanjiCardCount()).Should().Be(3);

        var again = await Json(await Post("/api/srs/kanji/set-state-bulk", new { characters, state = "neverForget-add" }));
        again.GetProperty("affectedCount").GetInt32().Should().Be(0);

        var released = await Json(await Post("/api/srs/kanji/set-state-bulk", new { characters, state = "neverForget-remove" }));
        released.GetProperty("affectedCount").GetInt32().Should().Be(3);
        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Review);
        (await KanjiCardCount()).Should().Be(1, "a released kanji card without reviews is deleted, as a word card is");

        (await WordSnapshot()).Should().Be(wordsBefore);
    }

    [Fact]
    public async Task BulkSetState_BlacklistSuspendResetAndClearLapses()
    {
        await SeedKanji(Characters[0], FsrsState.Review, 10, 5, 2, dueDays: 1, lastReviewDays: -1, withLog: true);

        var blacklisted = await Json(await Post("/api/srs/kanji/set-state-bulk",
                                                new { characters = new[] { Characters[0], Characters[1] }, state = "blacklist-add" }));
        blacklisted.GetProperty("affectedCount").GetInt32().Should().Be(2);
        (await KanjiCard(Characters[1])).State.Should().Be(FsrsState.Blacklisted);

        await Post("/api/srs/kanji/set-state-bulk", new { characters = new[] { Characters[0] }, state = "blacklist-remove" });
        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Review);

        var suspended = await Json(await Post("/api/srs/kanji/set-state-bulk", new { characters = new[] { Characters[0] }, state = "suspend-add" }));
        suspended.GetProperty("affectedCount").GetInt32().Should().Be(1);
        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Suspended);

        var cleared = await Json(await Post("/api/srs/kanji/set-state-bulk",
                                            new { characters = new[] { Characters[0], Characters[9] }, state = "clear-lapses" }));
        cleared.GetProperty("affectedCount").GetInt32().Should().Be(1);
        (await KanjiCard(Characters[0])).Lapses.Should().Be(0);

        var reset = await Json(await Post("/api/srs/kanji/set-state-bulk",
                                          new { characters = new[] { Characters[0], Characters[9] }, state = "reset-schedule" }));
        reset.GetProperty("affectedCount").GetInt32().Should().Be(1);
        var card = await KanjiCard(Characters[0]);
        card.State.Should().Be(FsrsState.Learning);
        card.Stability.Should().BeNull();
        (await KanjiCardCount()).Should().Be(2);
    }

    [Fact]
    public async Task BulkSetState_RejectsBadInput_AndTheArchiveBasedState()
    {
        await SeedKanji(Characters[0], FsrsState.Review, 10, 5, 0, dueDays: 1, lastReviewDays: -1, withLog: true);

        (await Post("/api/srs/kanji/set-state-bulk", new { characters = Array.Empty<string>(), state = "suspend-add" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Post("/api/srs/kanji/set-state-bulk", new { characters = new[] { "ab" }, state = "suspend-add" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Post("/api/srs/kanji/set-state-bulk", new { characters = new[] { Characters[0] }, state = "forget-add" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Post("/api/srs/kanji/set-state-bulk", new { characters = new[] { Characters[0] }, state = "bogus" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Review);
        (await KanjiCardCount()).Should().Be(1);
    }

    [Fact]
    public async Task BulkSetState_NeverTouchesAnotherUsersCards()
    {
        await SeedKanji(Characters[0], FsrsState.Review, 10, 5, 0, dueDays: 1, lastReviewDays: -1, userId: TestUsers.UserB);

        var result = await Json(await Post("/api/srs/kanji/set-state-bulk", new { characters = new[] { Characters[0] }, state = "suspend-add" }));
        result.GetProperty("affectedCount").GetInt32().Should().Be(1);

        (await KanjiCard(Characters[0], TestUsers.UserB)).State.Should().Be(FsrsState.Review);
        (await KanjiCard(Characters[0])).State.Should().Be(FsrsState.Suspended);
    }
}

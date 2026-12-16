using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

/// <summary>Dictionary tables outlive ResetDatabaseAsync, so the kanji and word rows are seeded once per fixture.</summary>
public class NewCardPauseTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    private readonly string _middayZone = TestZones.WithLocalHour(DateTime.UtcNow, 12);
    private DateTime TodayStart => FsrsSettingsHelper.LocalDayStartUtc(DateTime.UtcNow, _middayZone);

    private static readonly int[] NewWords = [7_810_001, 7_810_002, 7_810_003];
    private static readonly int[] DueWords = [7_810_011, 7_810_012, 7_810_013];
    private static readonly string[] DueKanji = ["壬", "癸"];
    private const string NewKanji = "戊";

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.FsrsReviewLogs.ExecuteDeleteAsync();
        await userDb.FsrsCards.ExecuteDeleteAsync();
        await userDb.UserFsrsSettings.ExecuteDeleteAsync();
        await userDb.UserKanjiFsrsSettings.ExecuteDeleteAsync();
        await userDb.UserReviewDailies.ExecuteDeleteAsync();
        await userDb.UserStudyDeckWords.ExecuteDeleteAsync();
        await userDb.UserStudyDecks.ExecuteDeleteAsync();

        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        if (await db.Kanjis.AnyAsync(k => k.Character == NewKanji))
            return;

        db.Kanjis.AddRange(DueKanji.Append(NewKanji).Select((character, i) => new Kanji
        {
            Character = character, Meanings = ["stem"], OnReadings = ["ジン"], KunReadings = ["みずのえ"], StrokeCount = 4, ComponentOrder = i + 1
        }));
        foreach (var wordId in NewWords.Concat(DueWords))
        {
            db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["noun"] });
            db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = ["meaning"], PartsOfSpeech = ["noun"] });
            db.WordForms.Add(new JmDictWordForm
            {
                WordId = wordId, ReadingIndex = 0, Text = $"word{wordId}", RubyText = $"word{wordId}", FormType = JmDictFormType.KanaForm
            });
        }
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<JsonElement> Send(HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, path).WithUser(TestUsers.UserA);
        if (body != null)
            request = request.WithJsonContent(body);
        var response = await _client.SendAsync(request);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task PutSettings(int maxReviews, bool? pause = true, StudyReviewFrom reviewFrom = StudyReviewFrom.AllTracked, int kanjiMaxReviews = 100,
                             bool kanji = false)
        => Send(HttpMethod.Put, "/api/srs/study-settings", new StudySettingsDto
        {
            MaxReviewsPerDay = maxReviews, KanjiMaxReviewsPerDay = kanjiMaxReviews, PauseNewCardsOverReviewLimit = pause, ReviewFrom = reviewFrom,
            KanjiStudyEnabled = kanji, Timezone = _middayZone
        });

    private async Task AddNewWordsDeck()
    {
        var deck = await Send(HttpMethod.Post, "/api/srs/study-decks", new { deckType = (int)StudyDeckType.StaticWordList, name = "New", order = 4 });
        var id = deck.GetProperty("userStudyDeckId").GetInt32();
        foreach (var wordId in NewWords)
            await Send(HttpMethod.Post, $"/api/srs/study-decks/{id}/words", new { wordId, readingIndex = 0 });
    }

    private async Task SeedDue(params FsrsCard[] cards)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        foreach (var card in cards)
        {
            card.Stability = 20;
            card.Difficulty = 5;
            card.ReviewLogs.Add(new FsrsReviewLog { Rating = FsrsRating.Good, ReviewDateTime = TodayStart.AddDays(-20) });
        }
        userDb.FsrsCards.AddRange(cards);
        await userDb.SaveChangesAsync();
    }

    private Task SeedDueWords(int count)
        => SeedDue(DueWords.Take(count).Select(id => new FsrsCard(TestUsers.UserA, id, 0, state: FsrsState.Review, due: TodayStart.AddHours(-2),
                                                                  lastReview: TodayStart.AddDays(-20))).ToArray());

    private Task Review(int wordId, FsrsRating rating)
        => Send(HttpMethod.Post, "/api/srs/review", new { wordId, readingIndex = 0, rating, clientRequestId = Guid.NewGuid().ToString("N") });

    private async Task<(int New, int Reviews, int NewCardsRemaining)> Batch(string query = "")
    {
        var batch = await Send(HttpMethod.Get, $"/api/srs/study-batch?limit=50{query}");
        var isNew = batch.GetProperty("cards").EnumerateArray().Select(c => c.GetProperty("isNewCard").GetBoolean()).ToList();
        return (isNew.Count(n => n), isNew.Count(n => !n), batch.GetProperty("newCardsRemaining").GetInt32());
    }

    private static bool IsPaused(JsonElement summary) => summary.TryGetProperty("newCardsPaused", out var paused) && paused.GetBoolean();

    private async Task AssertPaused(bool expected)
    {
        var summary = await Send(HttpMethod.Get, "/api/srs/due-summary");
        IsPaused(summary).Should().Be(expected);
        var batch = await Batch();
        batch.New.Should().Be(summary.GetProperty("newCardsAvailable").GetInt32(), "the batch serves what the summary promises");
        if (expected)
            (batch.New, batch.NewCardsRemaining).Should().Be((0, 0));
        else
            batch.New.Should().BePositive();
    }

    [Theory]
    [InlineData(true, 3, 2, true)]
    [InlineData(true, 2, 2, false)]
    [InlineData(false, 3, 2, false)]
    public async Task NewCardsPause_OnlyWhenTurnedOnAndMoreReviewsAreDueThanTheLimit(bool enabled, int due, int limit, bool paused)
    {
        await PutSettings(limit, enabled);
        await AddNewWordsDeck();
        await SeedDueWords(due);

        await AssertPaused(paused);
        (await Batch()).Reviews.Should().Be(2, "reviews keep their own limit");
    }

    [Fact]
    public async Task Pause_HoldsWhileTheLimitIsWorkedThrough_AndEndsWithTheBacklog()
    {
        await PutSettings(2);
        await AddNewWordsDeck();
        await SeedDueWords(3);

        await Review(DueWords[0], FsrsRating.Good);
        await AssertPaused(true);
        await Review(DueWords[1], FsrsRating.Good);
        await AssertPaused(true);
        await Review(DueWords[2], FsrsRating.Good);
        await AssertPaused(false);
    }

    [Fact]
    public async Task FailedReviewsAndLearningStepsOfToday_DoNotStartThePause()
    {
        await PutSettings(2);
        await AddNewWordsDeck();
        await SeedDueWords(2);

        await Review(DueWords[0], FsrsRating.Again);
        await Review(DueWords[0], FsrsRating.Again);
        await Review(NewWords[0], FsrsRating.Again);
        await AssertPaused(false);
        await Review(DueWords[1], FsrsRating.Again);
        await AssertPaused(false);
    }

    [Fact]
    public async Task StudyMore_AddsNewCardsDuringThePause()
    {
        await PutSettings(1);
        await AddNewWordsDeck();
        await SeedDueWords(3);

        (await Batch("&extraNewCards=2")).New.Should().Be(2);
        (await Send(HttpMethod.Get, "/api/srs/study-more-count?mode=extraNew&extraNewCards=2")).GetProperty("count").GetInt32().Should().Be(2);
        (await Batch("&extraReviews=2")).New.Should().Be(0, "only new cards asked for get past the pause");
    }

    [Fact]
    public async Task ReviewsOutsideTheStudyDecks_DoNotCountWhenReviewsAreLimitedToThem()
    {
        await PutSettings(1, reviewFrom: StudyReviewFrom.StudyDecksOnly);
        await AddNewWordsDeck();
        await SeedDueWords(3);

        await AssertPaused(false);
    }

    [Fact]
    public async Task WordsAndKanji_PauseAgainstTheirOwnLimits()
    {
        await PutSettings(200, kanjiMaxReviews: 1, kanji: true);
        await AddNewWordsDeck();
        await Send(HttpMethod.Post, "/api/srs/study-decks", new
        {
            deckType = (int)StudyDeckType.KanjiDynamic, name = "Kanji", kanjiSource = (int)KanjiDeckSource.List, kanjiCharacters = new[] { NewKanji }
        });
        await SeedDue(DueKanji.Select(character => FsrsCard.ForKanji(TestUsers.UserA, character, FsrsState.Review, due: TodayStart.AddHours(-2),
                                                                     lastReview: TodayStart.AddDays(-20))).ToArray());

        var summary = await Send(HttpMethod.Get, "/api/srs/due-summary?mode=Interleaved");
        IsPaused(summary.GetProperty("kanji")).Should().BeTrue();
        IsPaused(summary.GetProperty("words")).Should().BeFalse();
        (await Batch("&mode=Interleaved")).New.Should().Be(NewWords.Length);
        (await Batch("&mode=Kanji")).New.Should().Be(0);

        await PutSettings(200, pause: false, kanjiMaxReviews: 1, kanji: true);
        (await Batch("&mode=Kanji")).New.Should().Be(1);
    }

    [Fact]
    public async Task ASaveWithoutTheSetting_KeepsTheStoredOne()
    {
        (await Send(HttpMethod.Get, "/api/srs/study-settings")).GetProperty("pauseNewCardsOverReviewLimit").GetBoolean().Should().BeFalse();
        await PutSettings(2);
        await PutSettings(3, pause: null);
        (await Send(HttpMethod.Get, "/api/srs/study-settings")).GetProperty("pauseNewCardsOverReviewLimit").GetBoolean().Should().BeTrue();
    }
}

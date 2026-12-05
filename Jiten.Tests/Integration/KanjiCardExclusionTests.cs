using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

/// <summary>
/// Two users hold the same word cards and one of them also holds kanji cards in every state. Every word endpoint
/// must answer both identically, so kanji cards never leak into word numbers, lists or exports.
/// </summary>
public class KanjiCardExclusionTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    private readonly DateTime _now = DateTime.UtcNow;
    private int _deckId;

    private static readonly string[] VolatileKeys = ["sessionId", "serverTime", "exportDate", "userId", "cardId"];

    /// <summary>The due summary tells the client whether kanji exist at all; every word number beside it must still match.</summary>
    private static readonly string[] KanjiPresenceKeys = ["hasKanji"];

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.FsrsReviewLogs.ExecuteDeleteAsync();
        await userDb.FsrsCards.ExecuteDeleteAsync();
        await userDb.FsrsCardArchives.ExecuteDeleteAsync();
        await userDb.UserFsrsSettings.ExecuteDeleteAsync();
        await userDb.UserKanjiFsrsSettings.ExecuteDeleteAsync();
        await userDb.UserReviewDailies.ExecuteDeleteAsync();
        await userDb.UserCoverageChunks.ExecuteDeleteAsync();
        await userDb.UserWordSetStates.ExecuteDeleteAsync();

        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var deck = new Deck { OriginalTitle = "Exclusion Deck", MediaType = MediaType.Anime, DifficultyOverride = -1 };
        db.Decks.Add(deck);
        await db.SaveChangesAsync();
        _deckId = deck.DeckId;

        foreach (var userId in new[] { TestUsers.UserA, TestUsers.UserB })
            await SeedWordCards(userDb, userId);
        await SeedKanjiCards(userDb, TestUsers.UserB);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Nine cards keep the user just under the ten-card coverage gate, so one leaked kanji card would open it.</summary>
    private async Task SeedWordCards(UserDbContext userDb, string userId)
    {
        var specs = new (FsrsState State, double DueDays, double? LastReviewDays, int Lapses)[]
        {
            (FsrsState.New, -1, null, 0),
            (FsrsState.Learning, -0.1, -0.2, 0),
            (FsrsState.Review, -1, -4, 0),
            (FsrsState.Review, 40, -2, 0),
            (FsrsState.Review, 1, -3, 9),
            (FsrsState.Relearning, -0.05, -0.1, 2),
            (FsrsState.Mastered, 0, -1, 0),
            (FsrsState.Blacklisted, 0, null, 0),
            (FsrsState.Suspended, 2, -5, 1),
        };

        for (var i = 0; i < specs.Length; i++)
        {
            var spec = specs[i];
            var card = new FsrsCard(userId, 7_400_001 + i, 0, state: spec.State,
                                    stability: spec.LastReviewDays != null ? 4 + i : null, difficulty: spec.LastReviewDays != null ? 5 : null,
                                    due: _now.AddDays(spec.DueDays), lastReview: spec.LastReviewDays is { } d ? _now.AddDays(d) : null)
                       { Lapses = spec.Lapses, CreatedAt = _now.AddDays(-10), Step = spec.State == FsrsState.Learning ? 0 : null };
            userDb.FsrsCards.Add(card);
            await userDb.SaveChangesAsync();
            if (spec.LastReviewDays is { } reviewed)
            {
                userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Again, _now.AddDays(reviewed - 1), 4000) { State = FsrsState.Learning });
                userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Good, _now.AddDays(reviewed), 3000) { State = FsrsState.Review });
            }
        }

        await userDb.SaveChangesAsync();
    }

    private async Task SeedKanjiCards(UserDbContext userDb, string userId)
    {
        var specs = new (string Kanji, FsrsState State, double DueDays, double? LastReviewDays, int Lapses)[]
        {
            ("一", FsrsState.Learning, 0, null, 0),
            ("二", FsrsState.Learning, -0.1, -0.2, 0),
            ("三", FsrsState.Review, -1, -4, 0),
            ("四", FsrsState.Review, 30, -2, 9),
            ("九", FsrsState.Review, 0.5, -2, 0),
            ("五", FsrsState.Relearning, -0.05, -0.1, 3),
            ("六", FsrsState.Mastered, 0, -1, 0),
            ("七", FsrsState.Blacklisted, 0, null, 0),
            ("八", FsrsState.Suspended, 1, -5, 1),
        };

        foreach (var spec in specs)
        {
            var card = FsrsCard.ForKanji(userId, spec.Kanji, spec.State, due: _now.AddDays(spec.DueDays),
                                         lastReview: spec.LastReviewDays is { } d ? _now.AddDays(d) : null);
            card.Lapses = spec.Lapses;
            card.Stability = spec.LastReviewDays != null ? 6 : null;
            card.Difficulty = spec.LastReviewDays != null ? 5 : null;
            userDb.FsrsCards.Add(card);
            await userDb.SaveChangesAsync();
            if (spec.LastReviewDays is { } reviewed)
            {
                userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Again, _now.AddDays(reviewed - 0.5), 2000) { State = FsrsState.Review });
                userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Hard, _now.AddDays(reviewed), 2500) { State = FsrsState.Relearning });
            }
        }

        await userDb.SaveChangesAsync();
    }

    private async Task<(HttpStatusCode Status, string Body)> Send(string userId, HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, path).WithUser(userId);
        if (body != null)
            request = request.WithJsonContent(body);
        var response = await _client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string Normalise(string body)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(body);
        }
        catch (System.Text.Json.JsonException)
        {
            return body;
        }

        Strip(node);
        return node?.ToJsonString() ?? "";
    }

    private static void Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in VolatileKeys.Concat(KanjiPresenceKeys))
                    obj.Remove(key);
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    if (obj[key] is JsonValue value && value.TryGetValue<double>(out var number) && number % 1 != 0)
                        obj[key] = Math.Round(number, 4);
                    else
                        Strip(obj[key]);
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue item && item.TryGetValue<double>(out var number) && number % 1 != 0)
                        array[i] = Math.Round(number, 4);
                    else
                        Strip(array[i]);
                }
                break;
        }
    }

    public static TheoryData<string, string, string?> WordEndpoints => new()
    {
        { "GET", "/api/user/vocabulary/known-ids", null },
        { "GET", "/api/user/vocabulary/known-ids/amount", null },
        { "GET", "/api/user/vocabulary/cards", null },
        { "GET", "/api/user/vocabulary/export-words", null },
        { "GET", "/api/srs/due-summary", null },
        { "GET", "/api/srs/review-forecast", null },
        { "GET", "/api/srs/review-forecast-30d", null },
        { "GET", "/api/srs/card-stats", null },
        { "GET", "/api/srs/workload-curve?includeNewCards=true", null },
        { "GET", "/api/srs/retention", null },
        { "GET", "/api/srs/review-history", null },
        { "GET", "/api/srs/study-batch?limit=100", null },
        { "GET", "/api/srs/study-more-count?mode=extraReview&extraReviews=50", null },
        { "GET", "/api/srs/study-more-count?mode=ahead&aheadMinutes=10080", null },
        { "GET", "/api/srs/study-more-count?mode=mistakes&mistakeDays=7", null },
        { "GET", "/api/srs/study-more-count?mode=extraNew&extraNewCards=10", null },
        { "GET", "/api/srs/study-batch?limit=100&mistakeDays=7", null },
        { "GET", "/api/srs/study-batch?limit=100&aheadMinutes=10080", null },
        { "GET", "/api/srs/settings", null },
        { "GET", "/api/srs/settings/health", null },
        { "POST", "/api/srs/mass-action/preview", """{"action":"clear-lapses"}""" },
        { "POST", "/api/srs/mass-action/preview", """{"action":"reset-schedule","stateFilter":[0,1,2,3,4,5,6]}""" },
        { "POST", "/api/srs/mass-action/preview", """{"action":"change-state","targetState":5,"stateFilter":[2]}""" },
    };

    [Theory]
    [MemberData(nameof(WordEndpoints))]
    public async Task WordEndpoint_AnswersAsIfTheKanjiCardsDidNotExist(string method, string path, string? body)
    {
        var json = body != null ? System.Text.Json.JsonSerializer.Deserialize<JsonNode>(body) : null;
        var withoutKanji = await Send(TestUsers.UserA, new HttpMethod(method), path, json);
        var withKanji = await Send(TestUsers.UserB, new HttpMethod(method), path, json);

        withoutKanji.Status.Should().Be(HttpStatusCode.OK, withoutKanji.Body);
        withKanji.Status.Should().Be(withoutKanji.Status, withKanji.Body);
        Normalise(withKanji.Body).Should().Be(Normalise(withoutKanji.Body));
    }

    [Fact]
    public async Task Backup_KeepsTheWordSectionsIdentical_AndCarriesKanjiOnlyInTheKanjiSections()
    {
        const string path = "/api/user/vocabulary/export?includeWordText=true";
        var withoutKanji = await Send(TestUsers.UserA, HttpMethod.Get, path, null);
        var withKanji = await Send(TestUsers.UserB, HttpMethod.Get, path, null);
        withoutKanji.Status.Should().Be(HttpStatusCode.OK, withoutKanji.Body);
        withKanji.Status.Should().Be(HttpStatusCode.OK, withKanji.Body);

        var plain = JsonNode.Parse(withoutKanji.Body)!.AsObject();
        var mixed = JsonNode.Parse(withKanji.Body)!.AsObject();
        plain.ContainsKey("kanjiCards").Should().BeFalse();
        plain.ContainsKey("kanjiArchive").Should().BeFalse();

        mixed["kanjiCards"]!.AsArray().Select(c => c!["c"]!.GetValue<string>())
                            .Should().BeEquivalentTo(["一", "二", "三", "四", "九", "五", "六", "七", "八"]);
        mixed.Remove("kanjiCards");
        mixed.Remove("kanjiArchive");

        Normalise(mixed.ToJsonString()).Should().Be(Normalise(plain.ToJsonString()));
    }

    [Fact]
    public async Task CoverageEligibility_IgnoresKanjiCards()
    {
        var withoutKanji = await Send(TestUsers.UserA, HttpMethod.Post, $"/api/media-deck/{_deckId}/coverage/refresh", null);
        var withKanji = await Send(TestUsers.UserB, HttpMethod.Post, $"/api/media-deck/{_deckId}/coverage/refresh", null);

        withoutKanji.Status.Should().Be(HttpStatusCode.OK, withoutKanji.Body);
        withoutKanji.Body.Should().Contain("not_eligible");
        withKanji.Status.Should().Be(HttpStatusCode.OK, withKanji.Body);
        withKanji.Body.Should().Contain("not_eligible");
    }
}

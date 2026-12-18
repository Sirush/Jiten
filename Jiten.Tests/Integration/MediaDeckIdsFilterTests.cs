using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class MediaDeckIdsFilterTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();

        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.UserCoverageChunks.ExecuteDeleteAsync();
        foreach (var user in await userDb.Users.ToListAsync())
        {
            user.StripeSubscriptionActive = false;
            user.IsLifetime = false;
            user.AdminPremiumOverride = user.Id == TestUsers.UserA;
        }
        await userDb.SaveChangesAsync();

        var jitenPlus = scope.ServiceProvider.GetRequiredService<IJitenPlusService>();
        foreach (var id in new[] { TestUsers.UserA, TestUsers.UserB, TestUsers.Admin })
            jitenPlus.InvalidateTier(id);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task SeedBasicAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        db.Decks.AddRange(
            new Deck { DeckId = 1, OriginalTitle = "Deck One", MediaType = MediaType.Anime, Difficulty = 2.0f },
            new Deck { DeckId = 2, OriginalTitle = "Deck Two", MediaType = MediaType.Novel, Difficulty = 3.0f },
            new Deck { DeckId = 3, OriginalTitle = "Deck Three", MediaType = MediaType.Anime, Difficulty = 2.5f },
            new Deck { DeckId = 4, OriginalTitle = "Ignored Deck", MediaType = MediaType.Anime, Difficulty = 1.5f },
            new Deck { DeckId = 10, ParentDeckId = 1, OriginalTitle = "Episode 1", MediaType = MediaType.Anime, Difficulty = 2.0f });
        await db.SaveChangesAsync();

        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserDeckPreferences.AddRange(
            new UserDeckPreference { UserId = TestUsers.UserA, DeckId = 1, Status = DeckStatus.Planning, UpdatedAt = DateTime.UtcNow },
            new UserDeckPreference { UserId = TestUsers.UserA, DeckId = 4, Status = DeckStatus.None, IsIgnored = true, UpdatedAt = DateTime.UtcNow });

        foreach (var userId in new[] { TestUsers.UserA, TestUsers.UserB })
        {
            userDb.UserCoverageChunks.Add(Chunk(userId, UserCoverageMetric.MatureCoverage, (1, 72.5f), (2, 41.0f)));
            userDb.UserCoverageChunks.Add(Chunk(userId, UserCoverageMetric.ReadableSentences, (1, 61.25f), (2, 22.5f)));
            userDb.UserCoverageChunks.Add(Chunk(userId, UserCoverageMetric.IPlusOneSentences, (1, 14.5f), (2, 18.0f)));
        }
        await userDb.SaveChangesAsync();
    }

    private static UserCoverageChunk Chunk(string userId, UserCoverageMetric metric, params (int DeckId, float Percent)[] entries)
    {
        var values = new short[1024];
        if (metric is UserCoverageMetric.ReadableSentences or UserCoverageMetric.IPlusOneSentences)
            Array.Fill(values, SentenceCoverageWriter.NoData);
        foreach (var (deckId, percent) in entries)
            values[deckId] = (short)(percent * 100);
        return new UserCoverageChunk { UserId = userId, Metric = (short)metric, ChunkIndex = 0, Values = values };
    }

    private async Task<JsonElement> GetDecksAsync(string query, string? userId = TestUsers.UserA, bool noCache = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/media-deck/get-media-decks{query}");
        if (userId != null)
            request.WithUser(userId);
        if (noCache)
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };

        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<int> ReadIds(JsonElement body) =>
        body.GetProperty("data").EnumerateArray().Select(d => d.GetProperty("deckId").GetInt32()).OrderBy(id => id).ToList();

    [Fact]
    public async Task DeckIds_ReturnsOnlyRequestedTopLevelDecks()
    {
        await SeedBasicAsync();

        var body = await GetDecksAsync("?deckIds=1,3,10,999");

        ReadIds(body).Should().Equal(1, 3);
        body.GetProperty("totalItems").GetInt32().Should().Be(2);
    }

    [Theory]
    [InlineData("?deckIds=")]
    [InlineData("?deckIds=%20")]
    [InlineData("?deckIds=abc")]
    [InlineData("?deckIds=0,-1,nope")]
    public async Task DeckIds_WithNoValidPositiveIds_ReturnsEmptyPage(string query)
    {
        await SeedBasicAsync();

        var body = await GetDecksAsync(query);

        ReadIds(body).Should().BeEmpty();
        body.GetProperty("totalItems").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task DeckIds_DeduplicatesAndCapsAtFifty()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.Decks.AddRange(Enumerable.Range(1, 60).Select(id => new Deck
            {
                DeckId = id, OriginalTitle = $"Deck {id}", MediaType = MediaType.Anime, Difficulty = 2.0f
            }));
            await db.SaveChangesAsync();
        }

        var raw = string.Join(",", Enumerable.Range(1, 5).Concat(Enumerable.Range(1, 60)));
        var body = await GetDecksAsync($"?deckIds={raw}");

        ReadIds(body).Should().HaveCount(50);
        ReadIds(body).Should().Equal(Enumerable.Range(1, 50));
        body.GetProperty("totalItems").GetInt32().Should().Be(50);
    }

    [Fact]
    public async Task DeckIds_IncludesIgnoredDecksByDefault_AndRespectsExplicitStatus()
    {
        await SeedBasicAsync();

        var unfiltered = await GetDecksAsync("?deckIds=1,4");
        ReadIds(unfiltered).Should().Equal(1, 4);
        var ignored = unfiltered.GetProperty("data").EnumerateArray().Single(d => d.GetProperty("deckId").GetInt32() == 4);
        ignored.GetProperty("isIgnored").GetBoolean().Should().BeTrue();

        var filtered = await GetDecksAsync("?deckIds=1,4&status=planning");
        ReadIds(filtered).Should().Equal(1);
    }

    [Fact]
    public async Task DeckIds_ReturnsCoverageAndSentenceMetricsForJitenPlus()
    {
        await SeedBasicAsync();

        var plusBody = await GetDecksAsync("?deckIds=1,2", userId: TestUsers.UserA);
        var plusById = plusBody.GetProperty("data").EnumerateArray().ToDictionary(d => d.GetProperty("deckId").GetInt32());
        plusById[1].GetProperty("coverage").GetSingle().Should().BeApproximately(72.5f, 0.01f);
        plusById[1].GetProperty("readableSentences").GetSingle().Should().BeApproximately(61.25f, 0.01f);
        plusById[1].GetProperty("iPlusOneSentences").GetSingle().Should().BeApproximately(14.5f, 0.01f);

        var freeBody = await GetDecksAsync("?deckIds=1,2", userId: TestUsers.UserB);
        var freeById = freeBody.GetProperty("data").EnumerateArray().ToDictionary(d => d.GetProperty("deckId").GetInt32());
        freeById[1].GetProperty("coverage").GetSingle().Should().BeApproximately(72.5f, 0.01f);
        freeById[1].GetProperty("readableSentences").ValueKind.Should().Be(JsonValueKind.Null);
        freeById[1].GetProperty("iPlusOneSentences").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task DeckIds_UnauthenticatedResponsesVaryByQueryKey()
    {
        await SeedBasicAsync();

        var first = await GetDecksAsync("?deckIds=1", userId: null, noCache: false);
        var second = await GetDecksAsync("?deckIds=2", userId: null, noCache: false);

        ReadIds(first).Should().Equal(1);
        ReadIds(second).Should().Equal(2);
    }
}

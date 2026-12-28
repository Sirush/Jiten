using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class SubdeckFilterTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>DifficultyOverride must be -1 to opt out of the override, matching what ParseJob writes.</summary>
    private static Deck Child(int parentId, string original, int order, float difficulty) => new()
    {
        OriginalTitle = original, MediaType = MediaType.Anime, ParentDeckId = parentId, DeckOrder = order,
        Difficulty = difficulty, DifficultyOverride = -1,
    };

    private async Task<int> SeedSeries()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        var parent = new Deck { OriginalTitle = "Test Series", MediaType = MediaType.Anime, DifficultyOverride = -1 };
        db.Decks.Add(parent);
        await db.SaveChangesAsync();

        var first = Child(parent.DeckId, "第1話", 1, 4.0f);
        first.EnglishTitle = "Episode 1";
        var second = Child(parent.DeckId, "第2話", 2, 2.0f);
        second.EnglishTitle = "Episode 2 Special";
        var third = Child(parent.DeckId, "総集編", 3, 6.0f);
        third.RomajiTitle = "Soushuuhen";

        db.Decks.AddRange(first, second, third);
        await db.SaveChangesAsync();

        return parent.DeckId;
    }

    private async Task<JsonElement> GetDetail(int deckId, string query = "")
    {
        var response = await _client.GetAsync($"/api/media-deck/{deckId}/detail{query}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<string> SubdeckTitles(JsonElement body) =>
        body.GetProperty("data").GetProperty("subDecks")
            .EnumerateArray()
            .Select(d => d.GetProperty("originalTitle").GetString()!)
            .ToList();

    [Fact]
    public async Task Detail_WithoutParams_ReturnsAllChildrenInDeckOrder()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId);

        SubdeckTitles(body).Should().Equal("第1話", "第2話", "総集編");
        body.GetProperty("totalItems").GetInt32().Should().Be(3);
        body.GetProperty("pageSize").GetInt32().Should().Be(25);
    }

    [Fact]
    public async Task Detail_SubdeckFilter_MatchesOriginalTitleSubstring()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckFilter=第2");

        SubdeckTitles(body).Should().Equal("第2話");
        body.GetProperty("totalItems").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Detail_SubdeckFilter_MatchesEnglishTitleCaseInsensitively()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckFilter=SPECIAL");

        SubdeckTitles(body).Should().Equal("第2話");
    }

    [Fact]
    public async Task Detail_SubdeckFilter_MatchesRomajiTitle()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckFilter=soushuu");

        SubdeckTitles(body).Should().Equal("総集編");
    }

    [Fact]
    public async Task Detail_SubdeckFilter_TreatsWildcardsLiterally()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckFilter=%25");

        SubdeckTitles(body).Should().BeEmpty();
        body.GetProperty("totalItems").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Detail_SubdeckFilter_NoMatchesStillReturnsDeck()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckFilter=nothingmatchesthis");

        body.GetProperty("data").GetProperty("mainDeck").GetProperty("originalTitle").GetString().Should().Be("Test Series");
        SubdeckTitles(body).Should().BeEmpty();
    }

    [Fact]
    public async Task Detail_SubdeckSortDifficulty_OrdersEasiestFirst()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckSort=Difficulty");

        SubdeckTitles(body).Should().Equal("第2話", "第1話", "総集編");
    }

    [Fact]
    public async Task Detail_SubdeckSortDifficultyDescending_OrdersHardestFirst()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckSort=Difficulty&subdeckSortOrder=Descending");

        SubdeckTitles(body).Should().Equal("総集編", "第1話", "第2話");
    }

    [Fact]
    public async Task Detail_SubdeckSortOrderDescending_ReversesDeckOrder()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckSortOrder=Descending");

        SubdeckTitles(body).Should().Equal("総集編", "第2話", "第1話");
    }

    [Fact]
    public async Task Detail_SubdeckFilter_BareNumberMatchesPosition()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckFilter=3");

        SubdeckTitles(body).Should().Equal("総集編");
    }

    [Fact]
    public async Task Detail_SubdeckFilter_EpisodeMarkerMatchesPositionAndTitle()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckFilter=ep%202");

        SubdeckTitles(body).Should().Equal("第2話");
    }

    [Fact]
    public async Task Detail_PageSize_ClampsToAllowedValues()
    {
        var parentId = await SeedSeries();

        (await GetDetail(parentId, "?pageSize=100")).GetProperty("pageSize").GetInt32().Should().Be(100);
        (await GetDetail(parentId, "?pageSize=37")).GetProperty("pageSize").GetInt32().Should().Be(25);
    }

    [Fact]
    public async Task Detail_SubdeckSortLength_UsesCharacterCountWithoutRuntime()
    {
        var parentId = await SeedSeries();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var children = db.Decks.Where(d => d.ParentDeckId == parentId).OrderBy(d => d.DeckOrder).ToList();
            children[0].CharacterCount = 300;
            children[1].CharacterCount = 100;
            children[2].CharacterCount = 200;
            await db.SaveChangesAsync();
        }

        var body = await GetDetail(parentId, "?subdeckSort=Length");

        SubdeckTitles(body).Should().Equal("第2話", "総集編", "第1話");
    }

    [Fact]
    public async Task Detail_RuntimeRange_FiltersOnChildRuntime()
    {
        var parentId = await SeedSeries();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var children = db.Decks.Where(d => d.ParentDeckId == parentId).OrderBy(d => d.DeckOrder).ToList();
            children[0].RuntimeSeconds = 600;
            children[1].RuntimeSeconds = 1200;
            children[2].RuntimeSeconds = 3600;
            await db.SaveChangesAsync();
        }

        var body = await GetDetail(parentId, "?runtimeMin=900&runtimeMax=1800");

        SubdeckTitles(body).Should().Equal("第2話");
    }

    /// <summary>Episode 1 ongoing, episode 2 completed, episode 3 without a preference row.</summary>
    private async Task<int> SeedSeriesWithStatuses(bool ignoreFirst = false)
    {
        var parentId = await SeedSeries();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var childIds = db.Decks.Where(d => d.ParentDeckId == parentId).OrderBy(d => d.DeckOrder).Select(d => d.DeckId).ToList();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserDeckPreferences.AddRange(
            new UserDeckPreference { UserId = TestUsers.UserA, DeckId = childIds[0], Status = DeckStatus.Ongoing, IsIgnored = ignoreFirst },
            new UserDeckPreference { UserId = TestUsers.UserA, DeckId = childIds[1], Status = DeckStatus.Completed });
        await userDb.SaveChangesAsync();
        return parentId;
    }

    private async Task<JsonElement> GetDetailAs(string userId, int deckId, string query)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/media-deck/{deckId}/detail{query}").WithUser(userId));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Theory]
    [InlineData("", new[] { "第1話", "第2話", "総集編" })]
    [InlineData("?status=ongoing", new[] { "第1話" })]
    [InlineData("?status=paused", new string[0])]
    [InlineData("?status=ongoing,completed", new[] { "第1話", "第2話" })]
    [InlineData("?status=nostatus", new[] { "総集編" })]
    [InlineData("?status=planning,ongoing,paused,dropped,nostatus,ignore", new[] { "第1話", "総集編" })]
    public async Task Detail_Status_KeepsMatchingChildrenForUser(string query, string[] expected)
    {
        var parentId = await SeedSeriesWithStatuses();

        var body = await GetDetailAs(TestUsers.UserA, parentId, query);

        SubdeckTitles(body).Should().Equal(expected);
        body.GetProperty("totalItems").GetInt32().Should().Be(expected.Length);
    }

    [Theory]
    [InlineData("?status=ongoing", new string[0])]
    [InlineData("?status=ongoing,ignore", new[] { "第1話" })]
    [InlineData("", new[] { "第1話", "第2話", "総集編" })]
    public async Task Detail_Status_HidesIgnoredChildrenUnlessListed(string query, string[] expected)
    {
        var parentId = await SeedSeriesWithStatuses(ignoreFirst: true);

        SubdeckTitles(await GetDetailAs(TestUsers.UserA, parentId, query)).Should().Equal(expected);
    }

    [Fact]
    public async Task Detail_Status_IsIgnoredForGuests()
    {
        var parentId = await SeedSeriesWithStatuses();

        SubdeckTitles(await GetDetail(parentId, "?status=ongoing")).Should().HaveCount(3);
    }

    [Fact]
    public async Task Detail_SubdeckFilterWithSort_AppliesBoth()
    {
        var parentId = await SeedSeries();

        var body = await GetDetail(parentId, "?subdeckFilter=episode&subdeckSort=Difficulty");

        SubdeckTitles(body).Should().Equal("第2話", "第1話");
        body.GetProperty("totalItems").GetInt32().Should().Be(2);
    }
}

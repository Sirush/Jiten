using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Enums;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class MediaDeckWordExampleTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    private const int Target = 1000001, Other = 1000002;

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static ExampleSentence Sentence(int deckId, string text, params int[] wordIds)
    {
        var tokens = wordIds.Select((w, i) => new SentenceToken(w, 0, (byte)(i * 2), 2, IsTarget: i == 0, IsFunctionWord: false)).ToArray();
        return new ExampleSentence
        {
            DeckId = deckId, Text = text, Difficulty = 1,
            Tokens = ExampleSentenceTokens.Encode(tokens),
            WordKeys = ExampleSentenceTokens.WordKeys(tokens, 0)
        };
    }

    private async Task<(int Series, int Novel, int Bare)> SeedAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var series = new Deck { OriginalTitle = "Series", MediaType = MediaType.Anime };
        var novel = new Deck { OriginalTitle = "Novel", MediaType = MediaType.Novel };
        var bare = new Deck { OriginalTitle = "Bare", MediaType = MediaType.Novel };
        db.Decks.AddRange(series, novel, bare);
        await db.SaveChangesAsync();

        var episode1 = new Deck { OriginalTitle = "Episode 1", MediaType = MediaType.Anime, ParentDeckId = series.DeckId, DeckOrder = 1 };
        var episode2 = new Deck { OriginalTitle = "Episode 2", MediaType = MediaType.Anime, ParentDeckId = series.DeckId, DeckOrder = 2 };
        db.Decks.AddRange(episode1, episode2);
        foreach (var deck in new[] { series, novel, bare })
            db.DeckWords.Add(new DeckWord { DeckId = deck.DeckId, WordId = Target, ReadingIndex = 0, Occurrences = 1 });
        await db.SaveChangesAsync();

        db.ExampleSentences.Add(Sentence(episode2.DeckId, "二話目", Target, Other));
        await db.SaveChangesAsync();
        db.ExampleSentences.AddRange(
            Sentence(episode1.DeckId, "一話目", Target),
            Sentence(novel.DeckId, "無関係", Other),
            Sentence(novel.DeckId, "小説", Other, Target),
            Sentence(bare.DeckId, "なし", Other));
        await db.SaveChangesAsync();

        return (series.DeckId, novel.DeckId, bare.DeckId);
    }

    [Fact]
    public async Task WordFilter_AttachesTheEarliestSentenceAcrossEachTitlesSubdecks()
    {
        var (series, novel, bare) = await SeedAsync();

        var response = await _client.GetAsync($"/api/media-deck/get-media-decks?wordId={Target}&readingIndex=0");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var decks = body.GetProperty("data").EnumerateArray().ToDictionary(d => d.GetProperty("deckId").GetInt32());
        decks.Keys.Should().BeEquivalentTo([series, novel, bare]);

        decks[series].GetProperty("exampleSentence").GetProperty("text").GetString().Should().Be("二話目");
        decks[novel].GetProperty("exampleSentence").GetProperty("text").GetString().Should().Be("小説");
        decks[novel].GetProperty("exampleSentence").GetProperty("wordPosition").GetInt32().Should().Be(2);
        decks[bare].GetProperty("exampleSentence").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task WordFilter_SortsTitlesByOccurrencesInBothDirections()
    {
        var (series, novel, bare) = await SeedAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.DeckWords.First(dw => dw.DeckId == novel && dw.WordId == Target).Occurrences = 9;
            await db.SaveChangesAsync();
        }

        async Task<List<(int, int)>> Browse(SortOrder order, int offset = 0)
        {
            var body = await _client.GetFromJsonAsync<JsonElement>(
                $"/api/media-deck/get-media-decks?wordId={Target}&readingIndex=0&sortBy=occurrences&sortOrder={(int)order}&offset={offset}");
            body.GetProperty("totalItems").GetInt32().Should().Be(3);
            return body.GetProperty("data").EnumerateArray()
                       .Select(d => (d.GetProperty("deckId").GetInt32(), d.GetProperty("selectedWordOccurrences").GetInt32()))
                       .ToList();
        }

        (await Browse(SortOrder.Descending)).Should().Equal((novel, 9), (series, 1), (bare, 1));
        (await Browse(SortOrder.Ascending)).Should().Equal((series, 1), (bare, 1), (novel, 9));
        (await Browse(SortOrder.Descending, offset: 1)).Should().Equal((series, 1), (bare, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RelevanceSortWithoutASearch_PagesByDeckId(bool filterByWord)
    {
        var (series, novel, bare) = await SeedAsync();
        var wordFilter = filterByWord ? $"&wordId={Target}&readingIndex=0" : "";

        async Task<int> DeckAt(int offset)
        {
            var body = await _client.GetFromJsonAsync<JsonElement>(
                $"/api/media-deck/get-media-decks?sortBy=filter&limit=1&offset={offset}{wordFilter}");
            return body.GetProperty("data").EnumerateArray().Single().GetProperty("deckId").GetInt32();
        }

        new[] { await DeckAt(0), await DeckAt(1), await DeckAt(2) }.Should().Equal(new[] { series, novel, bare }.Order());
    }

    [Fact]
    public async Task MediaFrequency_CountsTitlesAndLeavesSubdecksOut()
    {
        var (series, _, _) = await SeedAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var episode = db.Decks.First(d => d.ParentDeckId == series);
            db.DeckWords.Add(new DeckWord { DeckId = episode.DeckId, WordId = Target, ReadingIndex = 0, Occurrences = 1 });
            await db.SaveChangesAsync();
        }

        var counts = await _client.GetFromJsonAsync<Dictionary<int, int>>($"/api/vocabulary/{Target}/0/media-frequency");

        counts.Should().BeEquivalentTo(new Dictionary<int, int> { [(int)MediaType.Anime] = 1, [(int)MediaType.Novel] = 2 });
    }

    private async Task<JsonElement[]> GetWordDecksAsync(string query)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/media-deck/get-media-decks?wordId={Target}&readingIndex=0&{query}")
            .WithUser(TestUsers.UserA);
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var decks = body.GetProperty("data").EnumerateArray().ToArray();
        body.GetProperty("totalItems").GetInt32().Should().Be(decks.Length);
        return decks;
    }

    private static IEnumerable<int> Ids(JsonElement[] decks) => decks.Select(d => d.GetProperty("deckId").GetInt32());

    private async Task SeedCoverageAsync(params (int DeckId, float Percent)[] coverage)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.UserCoverageChunks.ExecuteDeleteAsync();

        var values = new short[1024];
        foreach (var (deckId, percent) in coverage)
            values[deckId] = (short)(percent * 100);

        foreach (var metric in new[] { UserCoverageMetric.MatureCoverage, UserCoverageMetric.MatureUniqueCoverage })
            userDb.UserCoverageChunks.Add(new UserCoverageChunk
                                          {
                                              UserId = TestUsers.UserA, Metric = (short)metric, ChunkIndex = 0, Values = values
                                          });
        await userDb.SaveChangesAsync();
    }

    [Theory]
    [InlineData("coverageMin")]
    [InlineData("uniqueCoverageMin")]
    [InlineData("totalCoverageMin")]
    [InlineData("uTotalCoverageMin")]
    public async Task WordFilter_AppliesCoverageFilters(string filter)
    {
        var (series, novel, bare) = await SeedAsync();
        await SeedCoverageAsync((series, 80), (novel, 20), (bare, 70));

        Ids(await GetWordDecksAsync($"{filter}=60&sortBy=occurrences")).Should().BeEquivalentTo([series, bare]);
    }

    [Fact]
    public async Task WordFilter_KeepsExampleSentencesWhenSortedByCoverage()
    {
        var (series, novel, bare) = await SeedAsync();
        await SeedCoverageAsync((series, 20), (novel, 80), (bare, 50));

        var decks = await GetWordDecksAsync("sortBy=coverage&sortOrder=1");

        Ids(decks).Should().Equal(novel, bare, series);
        decks[0].GetProperty("exampleSentence").GetProperty("text").GetString().Should().Be("小説");
        decks[1].GetProperty("exampleSentence").ValueKind.Should().Be(JsonValueKind.Null);
        decks[2].GetProperty("exampleSentence").GetProperty("text").GetString().Should().Be("二話目");
    }

    [Theory]
    [InlineData("extRating")]
    [InlineData("subdeckCount")]
    public async Task WordFilter_AppliesSort(string sortBy)
    {
        var (series, novel, bare) = await SeedAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.Decks.Add(new Deck { OriginalTitle = "Volume 1", MediaType = MediaType.Novel, ParentDeckId = bare, DeckOrder = 1 });
            await db.SaveChangesAsync();

            foreach (var (deckId, title, rank) in new[] { (novel, "C", 1), (bare, "A", 2), (series, "B", 3) })
            {
                await db.Decks.Where(d => d.DeckId == deckId)
                        .ExecuteUpdateAsync(u => u.SetProperty(d => d.RomajiTitle, title)
                                                  .SetProperty(d => d.ExternalRating, (byte)(rank * 10)));
            }
        }

        Ids(await GetWordDecksAsync($"sortBy={sortBy}&sortOrder=0")).Should().Equal(novel, bare, series);
        Ids(await GetWordDecksAsync($"sortBy={sortBy}&sortOrder=1")).Should().Equal(series, bare, novel);
    }

    [Fact]
    public async Task WordFilter_LeavesOutHiddenDialoguePercentages()
    {
        var (series, novel, bare) = await SeedAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            await db.Decks.ExecuteUpdateAsync(u => u.SetProperty(d => d.DialoguePercentage, 50f));
            await db.Decks.Where(d => d.DeckId == bare).ExecuteUpdateAsync(u => u.SetProperty(d => d.HideDialoguePercentage, true));
        }

        Ids(await GetWordDecksAsync("sortBy=dialoguePercentage")).Should().BeEquivalentTo([series, novel]);
    }
}

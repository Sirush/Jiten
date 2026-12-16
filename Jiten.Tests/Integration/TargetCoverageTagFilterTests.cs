using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class TargetCoverageTagFilterTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    private const int DeckId = 1;
    private const string Verbs = """["v1","v5k"]""";
    private const string Nouns = """["n"]""";
    private const string ClassicalVerbs = """["v4r","v2a-s"]""";

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        await Seed();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>100 tokens: particle 1 (50, mastered), verb 2 (20), noun 3 (15), verb 4 (10), noun 5 (5).</summary>
    private async Task Seed()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        await userDb.FsrsReviewLogs.ExecuteDeleteAsync();
        await userDb.FsrsCards.ExecuteDeleteAsync();
        await db.DeckWords.ExecuteDeleteAsync();
        await db.Definitions.ExecuteDeleteAsync();
        await db.WordForms.ExecuteDeleteAsync();
        await db.JMDictWords.ExecuteDeleteAsync();

        db.Decks.Add(new Deck
        {
            DeckId = DeckId, OriginalTitle = "Book", MediaType = MediaType.Novel, CreationDate = DateTime.UtcNow,
            CharacterCount = 1000, WordCount = 100, UniqueWordCount = 5
        });
        await db.SaveChangesAsync();

        (int WordId, string Pos, int Occurrences)[] words = [(1, "prt", 50), (2, "v1", 20), (3, "n", 15), (4, "v5k", 10), (5, "n", 5)];
        foreach (var (wordId, pos, occurrences) in words)
        {
            db.DeckWords.Add(new DeckWord { DeckId = DeckId, WordId = wordId, ReadingIndex = 0, Occurrences = occurrences });
            db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = [pos] });
            db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = [$"meaning{wordId}"], PartsOfSpeech = [pos] });
            db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 0, Text = $"語{wordId}", RubyText = $"語{wordId}", FormType = JmDictFormType.KanjiForm });
            await db.SaveChangesAsync();
        }

        userDb.FsrsCards.Add(new FsrsCard(TestUsers.UserA, 1, 0, state: FsrsState.Mastered));
        await userDb.SaveChangesAsync();
    }

    private async Task<int> PreviewTotalAsync(float target, string posFilter, bool startFromKnown, int downloadType = 5)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/srs/study-decks/preview-count")
                                               .WithUser(TestUsers.UserA)
                                               .WithJsonContent(new
                                               {
                                                   deckId = DeckId, downloadType, order = 3, targetPercentage = target, posFilter,
                                                   startFromKnown
                                               }));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("total").GetInt32();
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, url).WithUser(TestUsers.UserA);
        if (body != null) request = request.WithJsonContent(body);
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Unfiltered 85% needs words 2 and 3; only 2 is a verb.</summary>
    [Fact]
    public async Task TagFilter_NarrowsTheWholeDeckCoverageSet()
    {
        (await PreviewTotalAsync(85, Verbs, startFromKnown: false)).Should().Be(1);
    }

    /// <summary>The mastered particle already covers 50%, so noun 3 alone reaches 65%.</summary>
    [Fact]
    public async Task StartFromKnown_CountsKnownWordsOutsideTheFilter()
    {
        (await PreviewTotalAsync(60, Nouns, startFromKnown: true)).Should().Be(1);
    }

    [Fact]
    public async Task StartFromKnown_PicksNothingOnceTheTargetIsMet()
    {
        (await PreviewTotalAsync(50, Nouns, startFromKnown: true)).Should().Be(0);
    }

    [Fact]
    public async Task UnreachableTarget_TakesEveryMatchingWord()
    {
        (await PreviewTotalAsync(95, Nouns, startFromKnown: true)).Should().Be(2);
    }

    /// <summary>The top two nouns (3 and 5) rank third and fifth in the deck, so a range cut before the tags would hold neither.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task DeckRange_CountsTheSameTaggedWordsEverywhere(int downloadType)
    {
        var deck = new { deckType = 0, deckId = DeckId, downloadType, order = 3, minFrequency = 0, maxFrequency = 2, posFilter = Nouns };
        (await SendAsync(HttpMethod.Post, "/api/srs/study-decks/preview-count", deck)).GetProperty("total").GetInt32().Should().Be(2);

        var id = (await SendAsync(HttpMethod.Post, "/api/srs/study-decks", deck)).GetProperty("userStudyDeckId").GetInt32();

        (await SendAsync(HttpMethod.Get, "/api/srs/study-decks"))[0].GetProperty("totalWords").GetInt32().Should().Be(2);
        (await SendAsync(HttpMethod.Get, $"/api/srs/study-decks/{id}/vocabulary")).GetProperty("totalItems").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task StudyDeckOccurrenceCount_KeepsTheDeckTags()
    {
        var deck = new { deckType = 0, deckId = DeckId, downloadType = 1, order = 3, posFilter = Nouns };
        var id = (await SendAsync(HttpMethod.Post, "/api/srs/study-decks", deck)).GetProperty("userStudyDeckId").GetInt32();

        (await SendAsync(HttpMethod.Get, $"/api/srs/study-decks/{id}/vocabulary-count-occurrences?minOccurrences=10")).GetInt32().Should().Be(1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task TagFilterMatchingNothing_ReportsAZeroTotal(int downloadType)
    {
        (await PreviewTotalAsync(85, ClassicalVerbs, startFromKnown: false, downloadType)).Should().Be(0);
    }
}

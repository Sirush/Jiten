using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Jiten.Api.Services.SmartDeck;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Jiten.Core.Services.SmartDeck;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class WordExampleSentencesTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    private const int WordId = 4242;
    private int[] _studyDeckIds = [];
    private int[] _otherDeckIds = [];
    private long[] _studySentenceIds = [];

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();

        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        await jitenDb.DeckWords.Where(dw => dw.WordId == WordId).ExecuteDeleteAsync();
        await jitenDb.ExampleSentences.ExecuteDeleteAsync();
        await jitenDb.JMDictWords.Where(w => w.WordId == WordId).ExecuteDeleteAsync();
        await userDb.UserStudyDecks.Where(d => d.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        await userDb.UserExampleSentences.Where(e => e.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        await userDb.UserFsrsSettings.Where(s => s.UserId == TestUsers.UserA).ExecuteDeleteAsync();

        jitenDb.JMDictWords.Add(new JmDictWord { WordId = WordId, PartsOfSpeech = ["noun"] });

        var studyA = NewDeck("Study Deck A");
        var studyB = NewDeck("Study Deck B");
        var otherA = NewDeck("Other A");
        var otherB = NewDeck("Other B");
        var otherC = NewDeck("Other C");
        jitenDb.Decks.AddRange(studyA, studyB, otherA, otherB, otherC);
        await jitenDb.SaveChangesAsync();

        _studyDeckIds = [studyA.DeckId, studyB.DeckId];
        _otherDeckIds = [otherA.DeckId, otherB.DeckId, otherC.DeckId];

        _studySentenceIds =
        [
            await AddSentence(jitenDb, studyA.DeckId, "study deck A sentence", 0.2f),
            await AddSentence(jitenDb, studyB.DeckId, "study deck B sentence", 0.2f),
        ];
        foreach (var (deckId, i) in _otherDeckIds.Select((d, i) => (d, i)))
            await AddSentence(jitenDb, deckId, $"general sentence {i}", 0.2f);

        // Inserted directly: the tracked Deck entities would otherwise be re-inserted by this save and
        // the DeckWord foreign keys rewritten to the new ids.
        foreach (var deckId in _otherDeckIds.Concat(_studyDeckIds))
        {
            await jitenDb.Database.ExecuteSqlRawAsync(
                "INSERT INTO DeckWords (DeckId, WordId, ReadingIndex, Occurrences) VALUES ({0}, {1}, 0, 1)",
                deckId, WordId);
        }

        foreach (var (deckId, i) in _studyDeckIds.Select((d, i) => (d, i)))
        {
            userDb.UserStudyDecks.Add(new UserStudyDeck
            {
                UserId = TestUsers.UserA,
                DeckType = StudyDeckType.MediaDeck,
                Name = $"Study Deck {i}",
                DeckId = deckId,
            });
        }
        await userDb.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static Deck NewDeck(string title) => new()
    {
        OriginalTitle = title,
        MediaType = MediaType.Novel,
        ReleaseDate = new DateOnly(2020, 1, 1),
    };

    private static async Task<long> AddSentence(JitenDbContext db, int deckId, string text, float difficulty)
    {
        var sentence = NewSentence(deckId, text, difficulty, WordId);
        db.ExampleSentences.Add(sentence);
        await db.SaveChangesAsync();
        return sentence.SentenceId;
    }

    private static ExampleSentence NewSentence(int deckId, string text, float difficulty, int wordId)
    {
        SentenceToken[] tokens = [new(wordId, 0, 0, 2, IsTarget: true, IsFunctionWord: false)];
        return new ExampleSentence
        {
            DeckId = deckId, Text = text, Difficulty = difficulty,
            Tokens = ExampleSentenceTokens.Encode(tokens),
            WordKeys = ExampleSentenceTokens.WordKeys(tokens, Random.Shared.Next(ExampleSentenceTokens.FineBucketCount)),
        };
    }

    private async Task<SentencesResponse> Query(object payload, string? userId = TestUsers.UserA)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/srs/word-example-sentences")
            .WithJsonContent(payload);
        if (userId != null) request.WithUser(userId);
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<SentencesResponse>())!;
    }

    [Fact]
    public async Task Random_PutsStudyDeckSentenceFirst()
    {
        var result = await Query(new { wordId = WordId, readingIndex = 0, sorting = "Random", take = 3 });

        result.Sentences.Should().HaveCount(3);
        result.Sentences.Take(2).Should().OnlyContain(s => s.FromStudyDeck);
        result.Sentences.Take(2).Select(s => s.SentenceId).Should().BeEquivalentTo(_studySentenceIds);
        result.Sentences[2].FromStudyDeck.Should().BeFalse();
        result.Sentences.Select(s => s.SourceDeck!.DeckId).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Random_HonoursExcludedDeckIds()
    {
        var result = await Query(new
        {
            wordId = WordId, readingIndex = 0, sorting = "Random", take = 3,
            excludedDeckIds = _studyDeckIds.Append(_otherDeckIds[0]).ToArray(),
        });

        result.Sentences.Should().HaveCount(2);
        result.Sentences.Should().NotContain(s => s.FromStudyDeck);
        result.Sentences.Select(s => s.SourceDeck!.DeckId).Should().NotIntersectWith(_studyDeckIds);
    }

    [Fact]
    public async Task Random_WithoutStudyDecks_ReturnsGeneralSentencesOnly()
    {
        var result = await Query(new { wordId = WordId, readingIndex = 0, sorting = "Random", take = 4 },
                                 TestUsers.UserB);

        result.Sentences.Should().HaveCount(4);
        result.Sentences.Should().NotContain(s => s.FromStudyDeck);
    }

    [Fact]
    public async Task Random_WithRandomSource_IgnoresStudyDecks()
    {
        await SetExampleSentenceSource("Random");

        var seenStudyDeckFirst = false;
        for (var i = 0; i < 20 && !seenStudyDeckFirst; i++)
        {
            var result = await Query(new { wordId = WordId, readingIndex = 0, sorting = "Random", take = 3 });
            result.Sentences.Should().HaveCount(3);
            result.Sentences.Should().NotContain(s => s.FromStudyDeck);
            seenStudyDeckFirst = !_studyDeckIds.Contains(result.Sentences[0].SourceDeck!.DeckId);
        }

        seenStudyDeckFirst.Should().BeTrue("with five candidate decks a general one leads within 20 draws");
    }

    [Fact]
    public async Task Random_InactiveStudyDeck_IsNotPrioritised()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            await userDb.UserStudyDecks
                .Where(d => d.UserId == TestUsers.UserA && d.DeckId == _studyDeckIds[1])
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.IsActive, false));
        }

        var result = await Query(new { wordId = WordId, readingIndex = 0, sorting = "Random", take = 3 });

        result.Sentences.Count(s => s.FromStudyDeck).Should().Be(1);
        result.Sentences[0].SourceDeck!.DeckId.Should().Be(_studyDeckIds[0]);
    }

    [Fact]
    public async Task Difficulty_PrefersStudyDeckWithinTheBand()
    {
        var result = await Query(new
        {
            wordId = WordId, readingIndex = 0, sorting = "EasiestFirst",
            minDifficulty = 0f, maxDifficulty = 0.5f, descending = false, take = 3,
        });

        result.Sentences.Should().NotBeEmpty();
        result.Sentences[0].FromStudyDeck.Should().BeTrue();
        _studySentenceIds.Should().Contain(result.Sentences[0].SentenceId);
    }

    [Fact]
    public async Task Difficulty_Descending_ReturnsTheBandCursorItReached()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            await AddSentence(jitenDb, _otherDeckIds[0], "hard sentence", 2.2f);
        }

        // Only one sentence sits in [2.0, 2.5): the server must walk down into [0, 0.5) to fill the page
        var result = await Query(new
        {
            wordId = WordId, readingIndex = 0, sorting = "HardestFirst",
            minDifficulty = 2.0f, maxDifficulty = 2.5f, descending = true, take = 3,
        });

        result.Sentences.Should().HaveCount(3);
        result.SearchedBandMin.Should().BeLessThan(2.0f, "the cursor must move past the bands already consumed");
        result.SearchedBandMin.Should().BeLessOrEqualTo(0.5f);
    }

    [Theory]
    [InlineData("EasiestFirst", false, 0f, 0.5f)]
    [InlineData("HardestFirst", true, 999f, 999.5f)]
    public async Task Difficulty_NextPageResumesTheBandThatFilledThePage(string sorting, bool descending, float min, float max)
    {
        var first = await Query(new { wordId = WordId, readingIndex = 0, sorting, minDifficulty = min, maxDifficulty = max, descending, take = 3 });
        first.Sentences.Should().HaveCount(3);

        var nextMin = descending ? first.SearchedBandMin - 0.5f : first.SearchedBandMax;
        var nextMax = descending ? first.SearchedBandMin : first.SearchedBandMax + 0.5f;
        var second = await Query(new
        {
            wordId = WordId, readingIndex = 0, sorting, minDifficulty = nextMin, maxDifficulty = nextMax, descending, take = 3,
            excludedDeckIds = first.Sentences.Select(s => s.SourceDeck!.DeckId).ToList(),
        });

        second.Sentences.Should().HaveCount(2, "all five sentences sit in [0, 0.5) and the first page took only three");
    }

    [Fact]
    public async Task Random_CollapsesSubdecksOfOneTitleToASingleSentence()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var parent = NewDeck("Parent");
            jitenDb.Decks.Add(parent);
            await jitenDb.SaveChangesAsync();
            var routes = Enumerable.Range(0, 6).Select(i => new Deck
            {
                OriginalTitle = $"Route {i}", MediaType = MediaType.Novel, ReleaseDate = new DateOnly(2020, 1, 1),
                ParentDeckId = parent.DeckId,
            }).ToList();
            jitenDb.Decks.AddRange(routes);
            await jitenDb.SaveChangesAsync();
            foreach (var route in routes)
                await AddSentence(jitenDb, route.DeckId, $"route sentence {route.DeckId}", 0.2f);
        }

        var result = await Query(new
        {
            wordId = WordId, readingIndex = 0, sorting = "Random", take = 3,
            excludedDeckIds = _studyDeckIds.Concat(_otherDeckIds).ToArray(),
        }, TestUsers.UserB);

        result.Sentences.Should().HaveCount(1, "six route subdecks share one parent title");
    }

    [Theory]
    [InlineData("?mediaTypes=1", 0)]
    [InlineData("?mediaTypes=1&mediaTypes=4", 3)]
    [InlineData("/1?mediaTypes=4", 3)]
    [InlineData("", 3)]
    public async Task Anonymous_FiltersBySeveralMediaTypes(string filter, int expected)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/vocabulary/{WordId}/0/random-example-sentences{filter}")
            .WithJsonContent(Array.Empty<int>());
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<List<SentenceDto>>())!.Should().HaveCount(expected);
    }

    [Fact]
    public async Task Anonymous_RejectsOversizedExclusionList()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/vocabulary/{WordId}/0/random-example-sentences")
            .WithJsonContent(Enumerable.Range(1, 501).ToArray());
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var ok = new HttpRequestMessage(HttpMethod.Post, $"/api/vocabulary/{WordId}/0/random-example-sentences")
            .WithJsonContent(Array.Empty<int>());
        (await _client.SendAsync(ok)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 64)]
    [InlineData(1 << 24, 0)]
    public async Task WordIdsCollidingWithSamplingBuckets_ReturnNothing(int wordId, int readingIndex)
    {
        using (var scope = factory.Services.CreateScope())
        {
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            SentenceToken[] tokens = [new(WordId, 0, 0, 2, IsTarget: true, IsFunctionWord: false)];
            jitenDb.ExampleSentences.Add(new ExampleSentence
            {
                DeckId = _otherDeckIds[0], Text = "first bucket sentence", Difficulty = 0.2f,
                Tokens = ExampleSentenceTokens.Encode(tokens), WordKeys = ExampleSentenceTokens.WordKeys(tokens, 0),
            });
            await jitenDb.SaveChangesAsync();
        }

        var random = await _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, $"/api/vocabulary/{wordId}/{readingIndex}/random-example-sentences")
                .WithJsonContent(Array.Empty<int>()));
        random.StatusCode.Should().Be(HttpStatusCode.OK);
        (await random.Content.ReadFromJsonAsync<List<SentenceDto>>()).Should().BeEmpty();

        var byDifficulty = await _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, $"/api/vocabulary/{wordId}/{readingIndex}/example-sentences-by-difficulty")
                .WithJsonContent(Array.Empty<int>()));
        byDifficulty.StatusCode.Should().Be(HttpStatusCode.OK);
        (await byDifficulty.Content.ReadFromJsonAsync<SentencesResponse>())!.Sentences.Should().BeEmpty();
    }

    [Theory]
    [InlineData("random-example-sentences", false, 4)]
    [InlineData("random-example-sentences", true, 10)]
    [InlineData("example-sentences-by-difficulty", false, 4)]
    [InlineData("example-sentences-by-difficulty", true, 10)]
    public async Task Vocabulary_CapsTakeByCaller(string endpoint, bool authenticated, int expected)
    {
        await AddGeneralSentences(10);

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/vocabulary/{WordId}/0/{endpoint}?take=20")
            .WithJsonContent(Array.Empty<int>());
        if (authenticated) request.WithUser(TestUsers.UserA);
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var sentences = endpoint == "random-example-sentences"
            ? await response.Content.ReadFromJsonAsync<List<SentenceDto>>()
            : (await response.Content.ReadFromJsonAsync<SentencesResponse>())!.Sentences;
        sentences.Should().HaveCount(expected);
    }

    [Theory]
    [InlineData("Random")]
    [InlineData("EasiestFirst")]
    public async Task Srs_CapsTake(string sorting)
    {
        await AddGeneralSentences(10);

        var result = await Query(new { wordId = WordId, readingIndex = 0, sorting, take = 20 });

        result.Sentences.Should().HaveCount(10);
    }

    private async Task AddGeneralSentences(int count)
    {
        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var decks = Enumerable.Range(0, count).Select(i => NewDeck($"Extra {i}")).ToList();
        jitenDb.Decks.AddRange(decks);
        await jitenDb.SaveChangesAsync();
        foreach (var deck in decks)
            await AddSentence(jitenDb, deck.DeckId, $"extra sentence {deck.DeckId}", 0.2f);
    }

    private async Task SetExampleSentenceSource(string source)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var settings = await userDb.UserFsrsSettings.FirstOrDefaultAsync(s => s.UserId == TestUsers.UserA);
        if (settings == null)
        {
            settings = new UserFsrsSettings { UserId = TestUsers.UserA };
            userDb.UserFsrsSettings.Add(settings);
        }
        settings.SettingsJson = $"{{\"exampleSentenceSource\":\"{source}\"}}";
        await userDb.SaveChangesAsync();
    }

    private async Task<long?> CardExampleSentenceId()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/srs/card-examples")
            .WithUser(TestUsers.UserA)
            .WithJsonContent(new { pairs = new[] { new { wordId = WordId, readingIndex = 0 } } });
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var payload = await response.Content.ReadFromJsonAsync<CardExamplesPayload>();
        return payload!.Examples.GetValueOrDefault($"{WordId}-0")?.SentenceId;
    }

    [Fact]
    public async Task CardExamples_RandomSource_VariesAcrossCalls()
    {
        await SetExampleSentenceSource("Random");

        var seen = new HashSet<long>();
        for (var i = 0; i < 20; i++)
        {
            var id = await CardExampleSentenceId();
            id.Should().NotBeNull();
            seen.Add(id!.Value);
        }

        seen.Should().HaveCountGreaterThan(1);
    }

    [Fact]
    public async Task CardExamples_StudyDeckSource_VariesBetweenStudyDecks()
    {
        await SetExampleSentenceSource("StudyDecks");

        var seen = new HashSet<long>();
        for (var i = 0; i < 20; i++)
        {
            var id = await CardExampleSentenceId();
            id.Should().NotBeNull();
            seen.Add(id!.Value);
        }

        seen.Should().HaveCount(2);
        seen.Should().BeSubsetOf(_studySentenceIds);
    }

    [Fact]
    public async Task StudyDeckSeries_DrawsFromItsVolumes()
    {
        await SetExampleSentenceSource("StudyDecks");

        long volumeSentenceId;
        using (var scope = factory.Services.CreateScope())
        {
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

            var series = NewDeck("Series");
            jitenDb.Decks.Add(series);
            await jitenDb.SaveChangesAsync();
            var volume = NewDeck("Volume 1");
            volume.ParentDeckId = series.DeckId;
            jitenDb.Decks.Add(volume);
            await jitenDb.SaveChangesAsync();

            volumeSentenceId = await AddSentence(jitenDb, volume.DeckId, "volume sentence", 0.2f);
            await jitenDb.Database.ExecuteSqlRawAsync(
                "INSERT INTO DeckWords (DeckId, WordId, ReadingIndex, Occurrences) VALUES ({0}, {1}, 0, 1)",
                volume.DeckId, WordId);

            await userDb.UserStudyDecks.Where(d => d.UserId == TestUsers.UserA).ExecuteDeleteAsync();
            userDb.UserStudyDecks.Add(new UserStudyDeck
            {
                UserId = TestUsers.UserA, DeckType = StudyDeckType.MediaDeck, Name = "Series", DeckId = series.DeckId,
            });
            await userDb.SaveChangesAsync();
        }

        for (var i = 0; i < 10; i++)
            (await CardExampleSentenceId()).Should().Be(volumeSentenceId);

        var more = await Query(new { wordId = WordId, readingIndex = 0, sorting = "Random", take = 3 });
        more.Sentences[0].SentenceId.Should().Be(volumeSentenceId);
        more.Sentences[0].FromStudyDeck.Should().BeTrue();
    }

    [Fact]
    public async Task SmartDeckOnly_DrawsFromItsSourceTitles()
    {
        await SetExampleSentenceSource("StudyDecks");

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            await userDb.UserStudyDecks.Where(d => d.UserId == TestUsers.UserA).ExecuteDeleteAsync();
            await userDb.UserDeckPreferences.Where(p => p.UserId == TestUsers.UserA).ExecuteDeleteAsync();
            await userDb.UserSettings.Where(s => s.UserId == TestUsers.UserA).ExecuteDeleteAsync();

            userDb.UserStudyDecks.Add(new UserStudyDeck
            {
                UserId = TestUsers.UserA, DeckType = StudyDeckType.Smart, Name = "Smart Deck", IsActive = true,
            });
            userDb.UserDeckPreferences.Add(new UserDeckPreference
            {
                UserId = TestUsers.UserA, DeckId = _studyDeckIds[0], Status = DeckStatus.Ongoing,
            });
            userDb.UserSettings.Add(new UserSettings
            {
                UserId = TestUsers.UserA, SmartDeckJson = new SmartDeckSettings { Enabled = true }.Serialize(),
            });
            await userDb.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<ISmartDeckBuilder>().ForgetSources(TestUsers.UserA);
        }

        for (var i = 0; i < 10; i++)
            (await CardExampleSentenceId()).Should().Be(_studySentenceIds[0]);

        var more = await Query(new { wordId = WordId, readingIndex = 0, sorting = "Random", take = 3 });
        more.Sentences[0].SentenceId.Should().Be(_studySentenceIds[0]);
        more.Sentences.Count(s => s.FromStudyDeck).Should().Be(1);
    }

    [Fact]
    public async Task CardExamples_RandomSource_StillPrefersCustomSentences()
    {
        await SetExampleSentenceSource("Random");

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            await userDb.UserExampleSentences.Where(e => e.UserId == TestUsers.UserA && e.WordId == WordId).ExecuteDeleteAsync();
            userDb.UserExampleSentences.Add(new UserExampleSentence
            {
                UserId = TestUsers.UserA, WordId = WordId, ReadingIndex = 0,
                Text = "これは**猫**です", SortOrder = 0, CreatedAt = DateTime.UtcNow,
            });
            await userDb.SaveChangesAsync();
        }

        for (var i = 0; i < 5; i++)
            (await CardExampleSentenceId()).Should().BeNegative();
    }

    [Fact]
    public async Task CardExamples_SentenceIdAboveIntMax_RoundTrips()
    {
        const int bigWordId = 5555;
        const long bigSentenceId = 3_000_000_000;
        using (var scope = factory.Services.CreateScope())
        {
            var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            await jitenDb.JMDictWords.Where(w => w.WordId == bigWordId).ExecuteDeleteAsync();
            jitenDb.JMDictWords.Add(new JmDictWord { WordId = bigWordId, PartsOfSpeech = ["noun"] });
            var sentence = NewSentence(_otherDeckIds[0], "big id sentence", 0.2f, bigWordId);
            sentence.SentenceId = bigSentenceId;
            jitenDb.ExampleSentences.Add(sentence);
            await jitenDb.SaveChangesAsync();
        }

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/srs/card-examples")
            .WithUser(TestUsers.UserA)
            .WithJsonContent(new { pairs = new[] { new { wordId = bigWordId, readingIndex = 0 } } });
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var payload = await response.Content.ReadFromJsonAsync<CardExamplesPayload>();
        payload!.Examples.GetValueOrDefault($"{bigWordId}-0")!.SentenceId.Should().Be(bigSentenceId);
    }

    [Fact]
    public async Task Anonymous_IsRejected()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/srs/word-example-sentences")
            .WithJsonContent(new { wordId = WordId, readingIndex = 0, sorting = "Random" });
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private class SentencesResponse
    {
        public float SearchedBandMin { get; set; }
        public float SearchedBandMax { get; set; }
        public List<SentenceDto> Sentences { get; set; } = [];
    }

    private class SentenceDto
    {
        public long SentenceId { get; set; }
        public string Text { get; set; } = "";
        public bool FromStudyDeck { get; set; }
        public DeckRef? SourceDeck { get; set; }
    }

    private class DeckRef
    {
        public int DeckId { get; set; }
    }

    private class CardExamplesPayload
    {
        public Dictionary<string, SentenceDto> Examples { get; set; } = new();
    }
}

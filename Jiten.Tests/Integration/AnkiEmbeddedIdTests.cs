using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AnkiNet;
using FluentAssertions;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class AnkiEmbeddedIdTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        await userDb.UserStudyDeckWords.ExecuteDeleteAsync();
        await userDb.UserStudyDecks.ExecuteDeleteAsync();
        await userDb.FsrsReviewLogs.ExecuteDeleteAsync();
        await userDb.FsrsCards.ExecuteDeleteAsync();
        await userDb.FsrsCardArchives.ExecuteDeleteAsync();
        await userDb.CardBatches.ExecuteDeleteAsync();
        await userDb.UserReviewDailies.ExecuteDeleteAsync();
        await userDb.UserFsrsSettings.ExecuteDeleteAsync();
        await userDb.UserMetadatas.ExecuteDeleteAsync();

        await jitenDb.WordFormFrequencies.ExecuteDeleteAsync();
        await jitenDb.Definitions.ExecuteDeleteAsync();
        await jitenDb.WordForms.ExecuteDeleteAsync();
        await jitenDb.JMDictWords.ExecuteDeleteAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task SeedHomographsAsync()
    {
        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        // Two distinct words sharing the kana surface はし: bridge (1001) and chopsticks (1002),
        // plus a kanji word 空 (2001, reading そら) for reading-mismatch guard tests.
        jitenDb.JMDictWords.AddRange(
            new JmDictWord { WordId = 1001, PartsOfSpeech = ["noun"] },
            new JmDictWord { WordId = 1002, PartsOfSpeech = ["noun"] },
            new JmDictWord { WordId = 2001, PartsOfSpeech = ["noun"] });

        jitenDb.Definitions.AddRange(
            new JmDictDefinition { WordId = 1001, SenseIndex = 0, EnglishMeanings = ["bridge"], PartsOfSpeech = ["noun"] },
            new JmDictDefinition { WordId = 1002, SenseIndex = 0, EnglishMeanings = ["chopsticks"], PartsOfSpeech = ["noun"] },
            new JmDictDefinition { WordId = 2001, SenseIndex = 0, EnglishMeanings = ["sky"], PartsOfSpeech = ["noun"] });

        jitenDb.WordForms.AddRange(
            new JmDictWordForm { WordId = 1001, ReadingIndex = 0, Text = "橋", RubyText = "橋[はし]", FormType = JmDictFormType.KanjiForm },
            new JmDictWordForm { WordId = 1001, ReadingIndex = 1, Text = "はし", RubyText = "はし", FormType = JmDictFormType.KanaForm },
            new JmDictWordForm { WordId = 1002, ReadingIndex = 0, Text = "箸", RubyText = "箸[はし]", FormType = JmDictFormType.KanjiForm },
            new JmDictWordForm { WordId = 1002, ReadingIndex = 2, Text = "はし", RubyText = "はし", FormType = JmDictFormType.KanaForm },
            new JmDictWordForm { WordId = 2001, ReadingIndex = 0, Text = "空", RubyText = "空[そら]", FormType = JmDictFormType.KanjiForm },
            new JmDictWordForm { WordId = 2001, ReadingIndex = 1, Text = "そら", RubyText = "そら", FormType = JmDictFormType.KanaForm });

        jitenDb.WordFormFrequencies.AddRange(
            new JmDictWordFormFrequency { WordId = 1001, ReadingIndex = 0, FrequencyRank = 500 },
            new JmDictWordFormFrequency { WordId = 1001, ReadingIndex = 1, FrequencyRank = 1500 },
            new JmDictWordFormFrequency { WordId = 1002, ReadingIndex = 0, FrequencyRank = 600 },
            new JmDictWordFormFrequency { WordId = 1002, ReadingIndex = 2, FrequencyRank = 1600 },
            new JmDictWordFormFrequency { WordId = 2001, ReadingIndex = 0, FrequencyRank = 200 });

        await jitenDb.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<IWordFormSiblingCache>().Reload();
    }

    private Task<HttpResponseMessage> ImportAnki(object payload) =>
        _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/user/vocabulary/import-from-anki")
            .WithUser(TestUsers.UserA)
            .WithJsonContent(payload));

    private async Task<List<FsrsCard>> UserCardsAsync()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.WordCards
            .Include(c => c.ReviewLogs)
            .Where(c => c.UserId == TestUsers.UserA)
            .OrderBy(c => c.WordId)
            .ThenBy(c => c.ReadingIndex)
            .ToListAsync();
    }

    [Fact]
    public async Task AnkiDownload_EmbedsJitenWordIdCommentInMiscInfo()
    {
        await SeedHomographsAsync();

        int deckId;
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var deck = new UserStudyDeck
            {
                UserId = TestUsers.UserA,
                DeckType = StudyDeckType.StaticWordList,
                Name = "Homographs",
            };
            userDb.UserStudyDecks.Add(deck);
            await userDb.SaveChangesAsync();
            deckId = deck.UserStudyDeckId;

            userDb.UserStudyDeckWords.AddRange(
                new UserStudyDeckWord { UserStudyDeckId = deckId, WordId = 1001, ReadingIndex = 0, SortOrder = 0, Occurrences = 10 },
                new UserStudyDeckWord { UserStudyDeckId = deckId, WordId = 1002, ReadingIndex = 2, SortOrder = 1, Occurrences = 5 });
            await userDb.SaveChangesAsync();
        }

        // DeckFormat.Anki = 1, DownloadType.Full = 1, Order.ImportOrder = 4
        var response = await _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, $"/api/srs/study-decks/{deckId}/download")
                .WithUser(TestUsers.UserA)
                .WithJsonContent(new { format = 1, downloadType = 1, order = 4 }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        using var stream = new MemoryStream(bytes);
        var collection = await AnkiFileReader.ReadFromStreamAsync(stream);

        var noteType = collection.NoteTypes.Single();
        var exprIndex = Array.IndexOf(noteType.FieldNames, "Expression");
        var miscIndex = Array.IndexOf(noteType.FieldNames, "MiscInfo");
        exprIndex.Should().BeGreaterThanOrEqualTo(0);
        miscIndex.Should().BeGreaterThanOrEqualTo(0);

        var notes = collection.Decks.SelectMany(d => d.Cards).Select(c => c.Note).DistinctBy(n => n.Id).ToList();
        var notesByExpr = notes.ToDictionary(n => n.Fields[exprIndex], n => n.Fields[miscIndex]);
        notesByExpr.Should().ContainKey("橋");
        notesByExpr["橋"].Should().Contain("<!-- jiten:1001:0 -->");
        notesByExpr.Should().ContainKey("はし");
        notesByExpr["はし"].Should().Contain("<!-- jiten:1002:2 -->");
    }

    [Fact]
    public async Task ImportFromAnki_UsesValidatedEmbeddedIdsToDisambiguateHomographs()
    {
        await SeedHomographsAsync();

        var reviewedAt1 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var reviewedAt2 = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

        var response = await ImportAnki(new
        {
            overwrite = true,
            parseWords = false,
            cards = new object[]
            {
                new
                {
                    card = new
                    {
                        word = "はし", reading = "はし", wordId = 1001, readingIndex = 1,
                        state = FsrsState.Review, stability = 5.0, difficulty = 5.0,
                        due = reviewedAt1.AddDays(5), lastReview = reviewedAt1,
                    },
                    reviewLogs = new[] { new { rating = FsrsRating.Good, reviewDateTime = reviewedAt1, reviewDuration = 1200 } },
                },
                new
                {
                    card = new
                    {
                        word = "はし", reading = "はし", wordId = 1002, readingIndex = 2,
                        state = FsrsState.Review, stability = 12.0, difficulty = 4.0,
                        due = reviewedAt2.AddDays(12), lastReview = reviewedAt2,
                    },
                    reviewLogs = new[] { new { rating = FsrsRating.Easy, reviewDateTime = reviewedAt2, reviewDuration = 800 } },
                },
            },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("imported").GetInt32().Should().Be(2);
        body.GetProperty("skipped").GetInt32().Should().Be(0);

        var cards = await UserCardsAsync();
        cards.Should().HaveCount(2);
        cards[0].WordId.Should().Be(1001);
        cards[0].ReadingIndex.Should().Be(1);
        cards[0].Stability.Should().Be(5.0);
        cards[0].ReviewLogs.Should().ContainSingle(l => l.Rating == FsrsRating.Good);

        cards[1].WordId.Should().Be(1002);
        cards[1].ReadingIndex.Should().Be(2);
        cards[1].Stability.Should().Be(12.0);
        cards[1].ReviewLogs.Should().ContainSingle(l => l.Rating == FsrsRating.Easy);
    }

    [Fact]
    public async Task ImportFromAnki_WithParseWordsTrue_StillUsesValidatedEmbeddedIds()
    {
        await SeedHomographsAsync();

        var reviewedAt = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        var response = await ImportAnki(new
        {
            overwrite = true,
            parseWords = true,
            cards = new object[]
            {
                new
                {
                    card = new
                    {
                        word = "はし", reading = "はし", wordId = 1002, readingIndex = 2,
                        state = FsrsState.Review, stability = 8.0, difficulty = 4.5,
                        due = reviewedAt.AddDays(8), lastReview = reviewedAt,
                    },
                    reviewLogs = new[] { new { rating = FsrsRating.Good, reviewDateTime = reviewedAt, reviewDuration = 1000 } },
                },
            },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("imported").GetInt32().Should().Be(1);

        var cards = await UserCardsAsync();
        cards.Should().ContainSingle();
        cards[0].WordId.Should().Be(1002);
        cards[0].ReadingIndex.Should().Be(2);
    }

    [Fact]
    public async Task ImportFromAnki_UpdatesExistingCardMatchedByEmbeddedId()
    {
        await SeedHomographsAsync();

        var t1 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

        var first = await ImportAnki(new
        {
            overwrite = true,
            cards = new[]
            {
                new
                {
                    card = new
                    {
                        word = "はし", reading = "はし", wordId = 1001, readingIndex = 1,
                        state = FsrsState.Review, stability = 3.0, difficulty = 5.0,
                        due = t1.AddDays(3), lastReview = t1,
                    },
                    reviewLogs = new[] { new { rating = FsrsRating.Good, reviewDateTime = t1, reviewDuration = 1000 } },
                },
            },
        });
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        var second = await ImportAnki(new
        {
            overwrite = true,
            cards = new[]
            {
                new
                {
                    card = new
                    {
                        word = "はし", reading = "はし", wordId = 1001, readingIndex = 1,
                        state = FsrsState.Review, stability = 10.0, difficulty = 4.5,
                        due = t2.AddDays(10), lastReview = t2,
                    },
                    reviewLogs = new[]
                    {
                        new { rating = FsrsRating.Good, reviewDateTime = t1, reviewDuration = 1000 },
                        new { rating = FsrsRating.Good, reviewDateTime = t2, reviewDuration = 900 },
                    },
                },
            },
        });
        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());

        var body = await second.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("imported").GetInt32().Should().Be(0);
        body.GetProperty("updated").GetInt32().Should().Be(1);

        var cards = await UserCardsAsync();
        cards.Should().ContainSingle();
        cards[0].Stability.Should().Be(10.0);
        cards[0].ReviewLogs.Should().HaveCount(2);
    }

    [Fact]
    public async Task ResolveEmbeddedWordIds_RejectsStaleOrInvalidIdsAndKeepsValidMatches()
    {
        await SeedHomographsAsync();

        var validBridge = new AnkiCardWrapper { Card = new AnkiCardImport { Word = "橋", Reading = "はし", WordId = 1001, ReadingIndex = 0 } };
        var validNoReading = new AnkiCardWrapper { Card = new AnkiCardImport { Word = "はし", Reading = "", WordId = 1002, ReadingIndex = 2 } };
        var editedWord = new AnkiCardWrapper { Card = new AnkiCardImport { Word = "箸", Reading = "はし", WordId = 1001, ReadingIndex = 0 } };
        var editedReading = new AnkiCardWrapper { Card = new AnkiCardImport { Word = "空", Reading = "から", WordId = 2001, ReadingIndex = 0 } };
        var missingWordId = new AnkiCardWrapper { Card = new AnkiCardImport { Word = "橋", Reading = "はし", WordId = 999999, ReadingIndex = 0 } };
        var wrongIndex = new AnkiCardWrapper { Card = new AnkiCardImport { Word = "橋", Reading = "はし", WordId = 1001, ReadingIndex = 9 } };
        var partialHint = new AnkiCardWrapper { Card = new AnkiCardImport { Word = "橋", Reading = "はし", WordId = 1001, ReadingIndex = null } };
        var nonPositiveId = new AnkiCardWrapper { Card = new AnkiCardImport { Word = "橋", Reading = "はし", WordId = 0, ReadingIndex = 0 } };
        var outOfRangeIndex = new AnkiCardWrapper { Card = new AnkiCardImport { Word = "橋", Reading = "はし", WordId = 1001, ReadingIndex = 999 } };

        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        var resolved = await AnkiWordIdGuard.ResolveAsync(jitenDb, [
            validBridge, validNoReading, editedWord, editedReading, missingWordId, wrongIndex, partialHint, nonPositiveId, outOfRangeIndex,
        ]);

        resolved.Should().HaveCount(2);
        resolved[validBridge].Should().Be((1001, (byte)0));
        resolved[validNoReading].Should().Be((1002, (byte)2));
        resolved.Should().NotContainKey(editedWord);
        resolved.Should().NotContainKey(editedReading);
        resolved.Should().NotContainKey(missingWordId);
        resolved.Should().NotContainKey(wrongIndex);
        resolved.Should().NotContainKey(partialHint);
        resolved.Should().NotContainKey(nonPositiveId);
        resolved.Should().NotContainKey(outOfRangeIndex);
    }
}

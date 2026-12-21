using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

/// <summary>Dictionary tables outlive ResetDatabaseAsync and the kanji catalog is cached per factory, so every kanji, word and anchor is seeded once per fixture. Scale positions come from the shipped lists: 壱 弐 伍 are N1, 参 is N3, 肆 has no JLPT level. Parts: 伍 is 弐 (through a variant shape) and 肆, 肆 is 参, and 参 loops back to 伍.</summary>
public class KanjiDeckTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    private readonly string _middayZone = TestZones.WithLocalHour(DateTime.UtcNow, 12);
    private DateTime TodayStart => FsrsSettingsHelper.LocalDayStartUtc(DateTime.UtcNow, _middayZone);

    private const string Ichi = "壱";
    private const string Ni = "弐";
    private const string San = "参";
    private const string Shi = "肆";
    private const string Go = "伍";

    private const int IchiWord = 7_500_001;
    private const int NiWord = 7_500_002;
    private const int SanWord = 7_500_003;
    private const int GoWord = 7_500_004;
    private const int SanDeckWord = 7_500_101;
    private const int GoDeckWord = 7_500_102;
    private const int ShiDeckWord = 7_500_103;
    private const int OtherWord = 7_599_999;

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
        await userDb.UserKanjiGrids.ExecuteDeleteAsync();
        await userDb.UserStudyDecks.ExecuteDeleteAsync();

        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        if (!await db.Kanjis.AnyAsync(k => k.Character == Ichi))
        {
            db.Kanjis.AddRange(Kanji(Ichi, grade: 1, frequency: 300, order: 3, strokes: 3),
                               Kanji(Ni, grade: 2, frequency: 100, order: 1),
                               Kanji(San, grade: 8, frequency: 200, order: 2),
                               Kanji(Shi, grade: null, frequency: null, order: 4),
                               Kanji(Go, grade: 9, frequency: 50, order: 5));

            foreach (var (wordId, text) in new[]
                     {
                         (IchiWord, "壱つ"), (NiWord, "弐つ"), (SanWord, "参る"), (GoWord, "伍する"), (SanDeckWord, "参加"),
                         (GoDeckWord, "隊伍"), (ShiDeckWord, "肆"), (OtherWord, "他")
                     })
            {
                db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["noun"] });
                db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = [text], PartsOfSpeech = ["noun"] });
                db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 0, Text = text, RubyText = text, FormType = JmDictFormType.KanjiForm });
            }

            db.WordKanjis.AddRange(new WordKanji { WordId = SanDeckWord, ReadingIndex = 0, KanjiCharacter = San, Position = 0 },
                                   new WordKanji { WordId = GoDeckWord, ReadingIndex = 0, KanjiCharacter = Go, Position = 1 },
                                   new WordKanji { WordId = ShiDeckWord, ReadingIndex = 0, KanjiCharacter = Shi, Position = 0 });
            db.KanjiAnchorWords.AddRange(Anchor(Ichi, IchiWord), Anchor(Ni, NiWord), Anchor(San, SanWord), Anchor(Go, GoWord));
            db.KanjiComponents.AddRange(new KanjiComponent { KanjiCharacter = Go, NodeIndex = 0, Component = "亻", Original = Ni },
                                        new KanjiComponent { KanjiCharacter = Go, NodeIndex = 1, Component = Shi },
                                        new KanjiComponent { KanjiCharacter = Go, NodeIndex = 2, ParentIndex = 1, Component = Ichi },
                                        new KanjiComponent { KanjiCharacter = Shi, NodeIndex = 0, Component = San },
                                        new KanjiComponent { KanjiCharacter = San, NodeIndex = 0, Component = Go });
            await db.SaveChangesAsync();
        }

        (scope.ServiceProvider.GetRequiredService<IMemoryCache>() as MemoryCache)?.Compact(1.0);
        var knowledge = scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>();
        knowledge.InvalidateAnchorWords();
        knowledge.Invalidate(TestUsers.UserA);
        knowledge.Invalidate(TestUsers.UserB);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static Kanji Kanji(string character, short? grade, int? frequency, int order, short strokes = 7) =>
        new()
        {
            Character = character, Meanings = ["numeral"], OnReadings = ["イチ"], KunReadings = ["ひと"], StrokeCount = strokes, Grade = grade,
            FrequencyRank = frequency, ComponentOrder = order, JlptLevel = TestKanji.JlptLevelOf(character)
        };

    private static KanjiAnchorWord Anchor(string kanji, int wordId)
        => new() { KanjiCharacter = kanji, WordId = wordId, ReadingIndex = 0, Source = KanjiAnchorWordSource.Reviewed };

    private async Task SetSettings(int newPerDay = 20, int kanjiNewPerDay = 10,
                                   StudyNewCardGathering gathering = StudyNewCardGathering.TopDeck,
                                   StudyReviewFrom reviewFrom = StudyReviewFrom.AllTracked)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserFsrsSettings.Add(new UserFsrsSettings
                                    {
                                        UserId = TestUsers.UserA,
                                        SettingsJson = JsonSerializer.Serialize(new StudySettingsDto
                                                                                {
                                                                                    NewCardsPerDay = newPerDay, MaxReviewsPerDay = 200,
                                                                                    KanjiNewCardsPerDay = kanjiNewPerDay, KanjiMaxReviewsPerDay = 200,
                                                                                    BatchSize = 100, Timezone = _middayZone,
                                                                                    Interleaving = StudyInterleaving.NewFirst,
                                                                                    NewCardGathering = gathering, ReviewFrom = reviewFrom
                                                                                })
                                    });
        await userDb.SaveChangesAsync();
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, path).WithUser(TestUsers.UserA);
        if (body != null)
            request = request.WithJsonContent(body);
        return _client.SendAsync(request);
    }

    private async Task<JsonElement> Json(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> Get(string path) => await Json(await Send(HttpMethod.Get, path));

    private static object DeckBody(KanjiDeckSource source, KanjiDeckOrder? order = null, short? from = null, short? to = null,
                                   int[]? sourceDeckIds = null, string name = "Kanji deck", bool? includeRare = null, int? minOccurrences = null)
        => new
           {
               deckType = (int)StudyDeckType.KanjiDynamic, name, kanjiSource = (int)source,
               kanjiOrder = (int?)order, kanjiRangeFrom = from, kanjiRangeTo = to, kanjiSourceDeckIds = sourceDeckIds,
               kanjiIncludeRare = includeRare, minOccurrences
           };

    private async Task<int> AddDeck(object body)
        => (await Json(await Send(HttpMethod.Post, "/api/srs/study-decks", body))).GetProperty("userStudyDeckId").GetInt32();

    private Task<int> AddMediaDeck(params int[] wordIds) => AddMediaDeck(null, wordIds.Select(w => (w, 3)).ToArray());

    private async Task<int> AddMediaDeck(int? parentDeckId, params (int WordId, int Occurrences)[] words)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var deck = new Deck { OriginalTitle = "Kanji Source", MediaType = MediaType.Anime, DifficultyOverride = -1, ParentDeckId = parentDeckId };
        db.Decks.Add(deck);
        foreach (var (wordId, occurrences) in words)
            db.DeckWords.Add(new DeckWord { Deck = deck, WordId = wordId, ReadingIndex = 0, Occurrences = occurrences });
        await db.SaveChangesAsync();
        return deck.DeckId;
    }

    private async Task<(List<JsonElement> Words, List<JsonElement> Kanji)> Batch(string mode)
    {
        var cards = (await Get($"/api/srs/study-batch?mode={mode}&limit=100")).GetProperty("cards").EnumerateArray().ToList();
        return (cards.Where(c => !c.TryGetProperty("cardType", out _)).ToList(),
                cards.Where(c => c.TryGetProperty("cardType", out var t) && t.GetInt32() == (int)CardType.Kanji).ToList());
    }

    private async Task<int> AddListDeck(bool includeComponents, params string[] characters)
        => (await Json(await Send(HttpMethod.Post, "/api/srs/study-decks", new
                                                                          {
                                                                              deckType = (int)StudyDeckType.KanjiDynamic, name = "Parts",
                                                                              kanjiSource = (int)KanjiDeckSource.List,
                                                                              kanjiCharacters = characters,
                                                                              kanjiIncludeComponents = includeComponents
                                                                          }))).GetProperty("userStudyDeckId").GetInt32();

    private static List<string> NewKanji(List<JsonElement> kanji)
        => kanji.Where(c => c.GetProperty("isNewCard").GetBoolean()).Select(c => c.GetProperty("character").GetString()!).ToList();

    private async Task<T> InUserDb<T>(Func<UserDbContext, Task<T>> query)
    {
        using var scope = factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<UserDbContext>());
    }

    private Task<int> KanjiCardCount() => InUserDb(db => db.KanjiCards.CountAsync(c => c.UserId == TestUsers.UserA));

    [Fact]
    public async Task AllDeck_LeavesOutARankedKanjiThatNoWordOrListUses_ButKeepsReviewingItsCard()
    {
        const string unused = "您";
        const string inWord = "啞";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.Kanjis.AddRange(Kanji(unused, grade: null, frequency: 900, order: 6), Kanji(inWord, grade: null, frequency: 800, order: 7));
            db.WordKanjis.Add(new WordKanji { WordId = OtherWord, ReadingIndex = 0, KanjiCharacter = inWord, Position = 0 });
            await db.SaveChangesAsync();
            (scope.ServiceProvider.GetRequiredService<IMemoryCache>() as MemoryCache)?.Compact(1.0);
        }

        try
        {
            await SetSettings(kanjiNewPerDay: 50, reviewFrom: StudyReviewFrom.StudyDecksOnly);
            var id = await AddDeck(DeckBody(KanjiDeckSource.All));

            NewKanji((await Batch("Kanji")).Kanji).Should().Contain(inWord).And.NotContain(unused);

            await InUserDb(async db =>
            {
                db.FsrsCards.Add(FsrsCard.ForKanji(TestUsers.UserA, unused, FsrsState.Review, due: DateTime.UtcNow.AddDays(-1), lastReview: DateTime.UtcNow.AddDays(-3)));
                return await db.SaveChangesAsync();
            });
            (await Batch("Kanji")).Kanji.Select(c => c.GetProperty("character").GetString()).Should().Contain(unused);

            await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{id}", new { kanjiIncludeRare = true }));
            await InUserDb(db => db.FsrsCards.ExecuteDeleteAsync());
            NewKanji((await Batch("Kanji")).Kanji).Should().Contain([inWord, unused]);
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            await db.WordKanjis.Where(w => w.KanjiCharacter == inWord).ExecuteDeleteAsync();
            await db.Kanjis.Where(k => k.Character == unused || k.Character == inWord).ExecuteDeleteAsync();
        }
    }

    private async Task AssertNoNewKanjiRows(string after)
    {
        (await InUserDb(db => db.KanjiCards.CountAsync(c => c.State == FsrsState.New))).Should().Be(0, $"no kanji card sits in New after {after}");
        (await InUserDb(db => db.FsrsCards.CountAsync(c => c.CardType == CardType.Kanji && c.State == FsrsState.New))).Should().Be(0);
    }

    private async Task SeedKanjiCard(string character, FsrsState state)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var card = FsrsCard.ForKanji(TestUsers.UserA, character, state, due: DateTime.UtcNow.AddDays(3), lastReview: DateTime.UtcNow.AddDays(-1));
        card.Stability = 4;
        card.Difficulty = 5;
        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();
        userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Good, DateTime.UtcNow.AddDays(-1)) { State = FsrsState.Learning });
        await userDb.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().Invalidate(TestUsers.UserA);
    }

    private async Task SeedWordCard(int wordId, DateTime due)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var card = new FsrsCard(TestUsers.UserA, wordId, 0, state: FsrsState.Review, stability: 5, difficulty: 5, due: due,
                                lastReview: TodayStart.AddHours(-2));
        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();
        userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Good, TodayStart.AddHours(-2)) { State = FsrsState.Review });
        await userDb.SaveChangesAsync();
    }

    private async Task MarkKnownThroughTheGrid(string character)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserKanjiGrids.Add(new UserKanjiGrid
                                  {
                                      UserId = TestUsers.UserA,
                                      KanjiScores = new Dictionary<string, KanjiScoreEntry> { [character] = new() { Score = 0.9, WordCount = 5 } },
                                      LastComputedAt = DateTimeOffset.UtcNow
                                  });
        await userDb.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().Invalidate(TestUsers.UserA);
    }

    [Fact]
    public async Task KanjiDeck_IsCreatedListedUpdatedAndDeletedThroughTheStudyDeckEndpoints()
    {
        var wordList = await AddDeck(new { deckType = (int)StudyDeckType.StaticWordList, name = "Words" });
        var id = await AddDeck(DeckBody(KanjiDeckSource.All));

        var listed = (await Get("/api/srs/study-decks")).EnumerateArray().ToList();
        var deck = listed.Single(d => d.GetProperty("userStudyDeckId").GetInt32() == id);
        deck.GetProperty("deckType").GetInt32().Should().Be((int)StudyDeckType.KanjiDynamic);
        deck.GetProperty("kanjiSource").GetInt32().Should().Be((int)KanjiDeckSource.All);
        deck.GetProperty("kanjiOrder").GetInt32().Should().Be((int)KanjiDeckOrder.ComponentOrder, "component order is the default");
        deck.GetProperty("totalWords").GetInt32().Should().Be(4, "a component with no grade, JLPT level or frequency rank is left out of All");
        deck.GetProperty("unseenCount").GetInt32().Should().Be(4);
        deck.TryGetProperty("kanjiRangeFrom", out _).Should().BeFalse();
        deck.GetProperty("kanjiIncludeRare").GetBoolean().Should().BeFalse();
        deck.TryGetProperty("deckId", out var deckId).Should().BeTrue();
        deckId.ValueKind.Should().Be(JsonValueKind.Null);

        var words = listed.Single(d => d.GetProperty("userStudyDeckId").GetInt32() == wordList);
        words.EnumerateObject().Select(p => p.Name).Should().NotContain(n => n.StartsWith("kanji"), "a word deck keeps the shape it always had");

        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{id}",
                              new
                              {
                                  name = "JLPT N3 to N1", kanjiOrder = (int)KanjiDeckOrder.Grade,
                                  kanjiSource = (int)KanjiDeckSource.Jlpt, kanjiRangeFrom = 3, kanjiRangeTo = 1
                              }));
        deck = (await Get("/api/srs/study-decks")).EnumerateArray().Single(d => d.GetProperty("userStudyDeckId").GetInt32() == id);
        deck.GetProperty("name").GetString().Should().Be("JLPT N3 to N1");
        deck.GetProperty("kanjiSource").GetInt32().Should().Be((int)KanjiDeckSource.Jlpt);
        deck.GetProperty("kanjiOrder").GetInt32().Should().Be((int)KanjiDeckOrder.Grade);
        (deck.GetProperty("kanjiRangeFrom").GetInt32(), deck.GetProperty("kanjiRangeTo").GetInt32()).Should().Be((3, 1));
        deck.GetProperty("totalWords").GetInt32().Should().Be(4);

        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{id}",
                              new { kanjiSource = (int)KanjiDeckSource.Jouyou }));
        deck = (await Get("/api/srs/study-decks")).EnumerateArray().Single(d => d.GetProperty("userStudyDeckId").GetInt32() == id);
        deck.TryGetProperty("kanjiRangeFrom", out _).Should().BeFalse("a range only belongs to the JLPT and grade sources");
        deck.GetProperty("totalWords").GetInt32().Should().Be(3);

        (await Send(HttpMethod.Put, $"/api/srs/study-decks/{id}",
                    new { kanjiSource = (int)KanjiDeckSource.Media }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(HttpMethod.Put, $"/api/srs/study-decks/{id}",
                    new { kanjiOrder = (int)KanjiDeckOrder.ListOrder }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await Json(await Send(HttpMethod.Post, "/api/srs/reader-study-decks"))).EnumerateArray()
            .Select(d => d.GetProperty("userStudyDeckId").GetInt32()).Should().Equal(wordList);

        await Json(await Send(HttpMethod.Delete, $"/api/srs/study-decks/{id}"));
        (await Get("/api/srs/study-decks")).EnumerateArray().Select(d => d.GetProperty("userStudyDeckId").GetInt32()).Should().Equal(wordList);
    }

    [Fact]
    public async Task KanjiDeck_RejectsIncompleteOrInvalidSettings()
    {
        var mediaDeck = await AddMediaDeck(SanDeckWord);

        async Task Rejected(object body, HttpStatusCode status = HttpStatusCode.BadRequest)
            => (await Send(HttpMethod.Post, "/api/srs/study-decks", body)).StatusCode.Should().Be(status);

        await Rejected(DeckBody(KanjiDeckSource.All, name: " "));
        await Rejected(new { deckType = (int)StudyDeckType.KanjiDynamic, name = "x" });
        await Rejected(new { deckType = (int)StudyDeckType.KanjiDynamic, name = "x", kanjiSource = 99 });
        await Rejected(new { deckType = (int)StudyDeckType.KanjiDynamic, name = "x", kanjiSource = 0, kanjiOrder = 9 });
        await Rejected(DeckBody(KanjiDeckSource.Jlpt));
        await Rejected(DeckBody(KanjiDeckSource.Jlpt, from: 6));
        await Rejected(DeckBody(KanjiDeckSource.Jlpt, from: 5, to: 0));
        await Rejected(DeckBody(KanjiDeckSource.Grade, from: 7));
        await Rejected(DeckBody(KanjiDeckSource.Media));
        await Rejected(DeckBody(KanjiDeckSource.Media, sourceDeckIds: [mediaDeck], minOccurrences: 0));
        await Rejected(DeckBody(KanjiDeckSource.Media, sourceDeckIds: [987_654]), HttpStatusCode.NotFound);
        await Rejected(DeckBody(KanjiDeckSource.Media, sourceDeckIds: [mediaDeck, await AddMediaDeck(GoDeckWord)]));
        await Rejected(DeckBody(KanjiDeckSource.All, KanjiDeckOrder.ListOrder));
        await Rejected(DeckBody(KanjiDeckSource.List, KanjiDeckOrder.Occurrences));

        (await InUserDb(db => db.UserStudyDecks.CountAsync())).Should().Be(0);

        var preview = await Json(await Send(HttpMethod.Post, "/api/srs/study-decks/preview-count",
                                            DeckBody(KanjiDeckSource.Media, sourceDeckIds: [mediaDeck])));
        preview.GetProperty("total").GetInt32().Should().Be(1);
        preview.GetProperty("unlearned").GetInt32().Should().Be(1);
    }

    [Theory]
    [InlineData(KanjiDeckSource.All, KanjiDeckOrder.ComponentOrder, null, null, new[] { Ni, San, Ichi, Go })]
    [InlineData(KanjiDeckSource.All, KanjiDeckOrder.Grade, null, null, new[] { Ichi, Ni, San, Go })]
    [InlineData(KanjiDeckSource.All, KanjiDeckOrder.FrequencyRank, null, null, new[] { Go, Ni, San, Ichi })]
    [InlineData(KanjiDeckSource.Jlpt, KanjiDeckOrder.ComponentOrder, (short)1, null, new[] { Ni, Ichi, Go })]
    [InlineData(KanjiDeckSource.Jlpt, KanjiDeckOrder.ComponentOrder, (short)3, (short)1, new[] { Ni, San, Ichi, Go })]
    [InlineData(KanjiDeckSource.Jlpt, KanjiDeckOrder.ComponentOrder, (short)1, (short)3, new[] { Ni, Ichi, Go })]
    [InlineData(KanjiDeckSource.Jlpt, KanjiDeckOrder.ComponentOrder, (short)5, (short)4, new string[0])]
    [InlineData(KanjiDeckSource.Grade, KanjiDeckOrder.ComponentOrder, (short)1, (short)2, new[] { Ni, Ichi })]
    [InlineData(KanjiDeckSource.Grade, KanjiDeckOrder.ComponentOrder, (short)2, (short)6, new[] { Ni })]
    [InlineData(KanjiDeckSource.Grade, KanjiDeckOrder.ComponentOrder, (short)6, (short)1, new string[0])]
    [InlineData(KanjiDeckSource.All, KanjiDeckOrder.Jlpt, null, null, new[] { San, Ni, Ichi, Go })]
    [InlineData(KanjiDeckSource.All, KanjiDeckOrder.StrokeCount, null, null, new[] { Ichi, Ni, San, Go })]
    [InlineData(KanjiDeckSource.Jouyou, KanjiDeckOrder.ComponentOrder, null, null, new[] { Ni, San, Ichi })]
    public async Task IsolatedDeck_ServesItsKanjiInTheChosenOrder(KanjiDeckSource source, KanjiDeckOrder order, short? from, short? to, string[] expected)
    {
        await SetSettings();
        await AddDeck(DeckBody(source, order, from, to));

        var (words, kanji) = await Batch("Kanji");

        words.Should().BeEmpty();
        NewKanji(kanji).Should().Equal(expected);
        kanji.All(c => c.GetProperty("cardId").GetInt64() == 0 && c.GetProperty("state").GetInt32() == (int)FsrsState.New).Should().BeTrue();
        foreach (var card in kanji)
            card.GetProperty("kanji").GetProperty("jlptLevel").GetInt32()
                .Should().Be(TestKanji.JlptLevelOf(card.GetProperty("character").GetString()!)!.Value);
        (await KanjiCardCount()).Should().Be(0, "a candidate becomes a card only when it is first reviewed");
    }

    [Fact]
    public async Task MediaSource_TakesTheKanjiOfTheMediaDecksWords_RareOnesIncluded()
    {
        await SetSettings();
        var mediaDeck = await AddMediaDeck(SanDeckWord, GoDeckWord, ShiDeckWord, OtherWord);
        await AddDeck(DeckBody(KanjiDeckSource.Media, sourceDeckIds: [mediaDeck]));

        NewKanji((await Batch("Kanji")).Kanji).Should().Equal([San, Shi, Go], "a kanji the media uses is taught even with no grade, level or rank");
    }

    [Fact]
    public async Task AllSource_IncludesRareKanjiWhenTheDeckAsksForThem()
    {
        await SetSettings();
        await AddDeck(DeckBody(KanjiDeckSource.All, includeRare: true));

        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(Ni, San, Ichi, Shi, Go);
    }

    [Fact]
    public async Task MediaSource_OrdersByOccurrences_AppliesTheMinimum_AndASubdeckCountsItsOwnWords()
    {
        await SetSettings();
        var parent = await AddMediaDeck(null, (SanDeckWord, 5), (ShiDeckWord, 3), (GoDeckWord, 1));
        var subdeck = await AddMediaDeck(parent, (SanDeckWord, 5));

        var all = await AddDeck(DeckBody(KanjiDeckSource.Media, KanjiDeckOrder.Occurrences,
                                         sourceDeckIds: [parent], name: "Parent"));
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(San, Shi, Go);

        var listed = (await Get("/api/srs/study-decks")).EnumerateArray().Single(d => d.GetProperty("userStudyDeckId").GetInt32() == all);
        listed.GetProperty("kanjiSourceDeckIds").EnumerateArray().Select(e => e.GetInt32()).Should().Equal(parent);

        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{all}", new { minOccurrences = 3 }));
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(San, Shi);

        (await Send(HttpMethod.Put, $"/api/srs/study-decks/{all}", new { kanjiSourceDeckIds = new[] { parent, subdeck } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{all}", new { kanjiSourceDeckIds = new[] { subdeck } }));
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal([San], "a subdeck on its own counts its own words");
    }

    [Fact]
    public async Task MediaSource_ListsItsDeck_AndKeepsItWhileTheDeckUsesAnotherSource()
    {
        var first = await AddMediaDeck(SanDeckWord);
        var id = await AddDeck(DeckBody(KanjiDeckSource.Media, KanjiDeckOrder.Occurrences,
                                        sourceDeckIds: [first, first]));

        async Task<JsonElement> Listed()
            => (await Get("/api/srs/study-decks")).EnumerateArray().Single(d => d.GetProperty("userStudyDeckId").GetInt32() == id);

        var deck = await Listed();
        deck.GetProperty("kanjiSourceDeckIds").EnumerateArray().Select(e => e.GetInt32()).Should().Equal(first);
        var sources = deck.GetProperty("kanjiSourceDecks").EnumerateArray().ToList();
        sources.Select(s => s.GetProperty("deckId").GetInt32()).Should().Equal(first);
        sources.Should().OnlyContain(s => s.GetProperty("originalTitle").GetString() == "Kanji Source"
                                          && s.GetProperty("mediaType").GetInt32() == (int)MediaType.Anime);

        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{id}", new { kanjiSource = (int)KanjiDeckSource.All, kanjiIncludeRare = true }));
        deck = await Listed();
        deck.GetProperty("kanjiOrder").GetInt32().Should().Be((int)KanjiDeckOrder.ComponentOrder, "a new source without an order takes its default");
        deck.GetProperty("kanjiIncludeRare").GetBoolean().Should().BeTrue();
        deck.TryGetProperty("kanjiSourceDecks", out _).Should().BeFalse();

        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{id}",
                              new { kanjiSource = (int)KanjiDeckSource.Media, kanjiOrder = (int)KanjiDeckOrder.Occurrences }));
        deck = await Listed();
        deck.GetProperty("kanjiSourceDecks").EnumerateArray().Select(s => s.GetProperty("deckId").GetInt32()).Should().Equal(first);
    }

    [Fact]
    public async Task KanjiDeck_SkipsKanjiWithACard_AndStillOffersKanjiKnownThroughVocabulary()
    {
        await SetSettings();
        await SeedKanjiCard(Ni, FsrsState.Learning);
        await MarkKnownThroughTheGrid(San);
        await AddDeck(DeckBody(KanjiDeckSource.All));

        NewKanji((await Batch("Kanji")).Kanji).Should().Equal([San, Ichi, Go], "a grid score never keeps a kanji out of a deck");
        (await Get("/api/srs/due-summary?mode=Kanji")).GetProperty("newCardsAvailable").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task IsolatedDeck_StaysUnderTheKanjiLimit_AndLeavesTheWordBudgetAlone()
    {
        await SetSettings(newPerDay: 1, kanjiNewPerDay: 2);
        await AddDeck(DeckBody(KanjiDeckSource.All));

        var (words, kanji) = await Batch("Interleaved");
        words.Should().BeEmpty();
        NewKanji(kanji).Should().Equal(Ni, San);

        (await Json(await Send(HttpMethod.Post, "/api/srs/kanji/review", new { character = Ni, rating = (int)FsrsRating.Good }))).GetProperty("success")
            .GetBoolean().Should().BeTrue();

        NewKanji((await Batch("Kanji")).Kanji).Should().Equal([San], "one of the two new kanji for today is used");
        (await Get("/api/srs/due-summary?mode=Words")).GetProperty("newCardsToday").GetInt32().Should().Be(0);
        (await Get("/api/srs/due-summary?mode=Kanji")).GetProperty("newCardsToday").GetInt32().Should().Be(1);
        (await Get("/api/srs/due-summary?mode=Words")).GetProperty("newCardsAvailable").GetInt32().Should().Be(0, "a kanji deck offers no words");
    }

    [Theory]
    [InlineData(StudyNewCardGathering.TopDeck, new[] { Ni, Ichi, San, Go })]
    [InlineData(StudyNewCardGathering.RoundRobin, new[] { Ni, San, Ichi, Go })]
    [InlineData(StudyNewCardGathering.CrossDeckFrequency, new[] { Ni, San, Ichi, Go })]
    public async Task SeveralIsolatedDecks_FollowTheNewCardGathering(StudyNewCardGathering gathering, string[] expected)
    {
        await SetSettings(gathering: gathering);
        var mediaDeck = await AddMediaDeck(SanDeckWord, GoDeckWord);
        await AddDeck(DeckBody(KanjiDeckSource.Grade, from: 1, to: 2, name: "First"));
        await AddDeck(DeckBody(KanjiDeckSource.Media, sourceDeckIds: [mediaDeck], name: "Second"));

        var kanji = (await Batch("Kanji")).Kanji;

        NewKanji(kanji).Should().Equal(expected);
        kanji.Single(c => c.GetProperty("character").GetString() == Go).GetProperty("sourceDeckName").GetString().Should().Be("Second");
    }

    [Fact]
    public async Task InterleavedSession_ServesWordAndKanjiNewCardsFromDecks_EachUnderItsOwnLimit()
    {
        await SetSettings(newPerDay: 2, kanjiNewPerDay: 1);
        await AddDeck(new { deckType = (int)StudyDeckType.MediaDeck, deckId = await AddMediaDeck(NiWord, IchiWord, SanWord) });
        await AddDeck(DeckBody(KanjiDeckSource.Jouyou, name: "Jouyou"));

        var (words, kanji) = await Batch("Interleaved");

        words.Should().HaveCount(2, "the word limit is two");
        words.Select(w => w.GetProperty("wordId").GetInt32()).Should().Contain(NiWord);
        NewKanji(kanji).Should().Equal(Ni);
        (await Batch("Words")).Kanji.Should().BeEmpty("a words session never carries kanji");

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/review", new { character = Ni, rating = (int)FsrsRating.Again }));
        await Json(await Send(HttpMethod.Post, "/api/srs/review", new { wordId = NiWord, readingIndex = 0, rating = (int)FsrsRating.Good }));

        var (_, after) = await Batch("Interleaved");
        NewKanji(after).Should().BeEmpty("the one new kanji for today was used");
        after.Should().ContainSingle(c => c.GetProperty("character").GetString() == Ni && !c.GetProperty("isNewCard").GetBoolean());
        await AssertNoNewKanjiRows("an interleaved session");
    }

    [Fact]
    public async Task NoCodePath_LeavesAKanjiCardInTheNewState()
    {
        await SetSettings();

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/review", new { character = Ni, rating = (int)FsrsRating.Good }));
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/review", new { character = Ichi, rating = (int)FsrsRating.Good }));
        await AssertNoNewKanjiRows("review");

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/undo-review", new { character = Ni }));
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/undo-review", new { character = Ichi }));
        await AssertNoNewKanjiRows("undo");
        (await KanjiCardCount()).Should().Be(0, "undoing the only review deletes the card it created");

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/set-state", new { character = San, state = "suspend-add" }));
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/set-state", new { character = San, state = "suspend-remove" }));
        await AssertNoNewKanjiRows("release");
        (await KanjiCardCount()).Should().Be(0);

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/set-state-bulk", new { characters = new[] { Ichi, Ni, Go }, state = "blacklist-add" }));
        await SeedKanjiCard(San, FsrsState.Review);
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/mass-action/execute",
                              new { action = "restore-state", stateFilter = new[] { (int)FsrsState.Blacklisted } }));
        await AssertNoNewKanjiRows("mass restore-state");
        (await InUserDb(db => db.KanjiCards.Where(c => c.UserId == TestUsers.UserA).Select(c => c.State).ToListAsync()))
            .Should().BeEquivalentTo([FsrsState.Learning, FsrsState.Learning, FsrsState.Learning, FsrsState.Review]);

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/mass-action/execute",
                              new { action = "change-state", targetState = (int)FsrsState.Suspended, stateFilter = new[] { (int)FsrsState.Learning } }));
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/set-state-bulk", new { characters = new[] { Ichi, Ni, Go, San }, state = "suspend-remove" }));
        await AssertNoNewKanjiRows("bulk release");
        (await InUserDb(db => db.KanjiCards.Where(c => c.UserId == TestUsers.UserA).Select(c => c.KanjiCharacter).ToListAsync()))
            .Should().Equal([San], "the three cards with no reviews are deleted and the reviewed one stays");

        (await Send(HttpMethod.Post, "/api/srs/kanji/mass-action/execute",
                    new { action = "change-state", targetState = (int)FsrsState.New, stateFilter = new[] { (int)FsrsState.Review } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var backup = new FsrsExportDto
                     {
                         ExportDate = DateTime.UtcNow, UserId = "backup", TotalCards = 0, TotalReviews = 0,
                         KanjiCards =
                         [
                             new FsrsKanjiCardExportDto { Character = Go, State = FsrsState.New, Due = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ReviewLogs = [] },
                             new FsrsKanjiCardExportDto { Character = Ichi, State = FsrsState.Learning, Step = 0, Due = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ReviewLogs = [] }
                         ],
                         KanjiArchive =
                         [
                             new FsrsKanjiCardArchiveExportDto { Character = Ni, State = FsrsState.New, ArchivedAt = 1_700_000_000, CardCreatedAt = 1_700_000_000 }
                         ]
                     };
        var imported = await Json(await Send(HttpMethod.Post, "/api/user/vocabulary/import", backup));
        imported.GetProperty("kanjiCardsImported").GetInt32().Should().Be(1);
        imported.GetProperty("kanjiCardsSkipped").GetInt32().Should().Be(1);
        await AssertNoNewKanjiRows("backup import");

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/archive/restore", new { characters = new[] { Ni } }));
        await AssertNoNewKanjiRows("archive restore");
        (await InUserDb(db => db.KanjiCards.SingleAsync(c => c.UserId == TestUsers.UserA && c.KanjiCharacter == Ni))).State.Should().Be(FsrsState.Learning);
    }

    [Fact]
    public async Task KanjiListDeck_AddsAndRemovesKanji_IgnoresRepeats_AndChecksTheDictionary()
    {
        var list = await AddDeck(DeckBody(KanjiDeckSource.List, name: "My list"));
        var deck = (await Get("/api/srs/study-decks")).EnumerateArray().Single(d => d.GetProperty("userStudyDeckId").GetInt32() == list);
        deck.GetProperty("kanjiOrder").GetInt32().Should().Be((int)KanjiDeckOrder.ListOrder, "a list deck keeps its own order by default");
        deck.GetProperty("totalWords").GetInt32().Should().Be(0);

        async Task<(int Added, int Skipped, int Unknown)> AddKanji(params string[] characters)
        {
            var result = await Json(await Send(HttpMethod.Post, $"/api/srs/study-decks/{list}/kanji/batch", new { characters }));
            return (result.GetProperty("added").GetInt32(), result.GetProperty("skipped").GetInt32(), result.GetProperty("unknown").GetInt32());
        }

        (await AddKanji(San)).Should().Be((1, 0, 0));
        (await AddKanji(San)).Should().Be((0, 1, 0));
        (await AddKanji("猫", "ab")).Should().Be((0, 0, 2));

        var batch = await Json(await Send(HttpMethod.Post, $"/api/srs/study-decks/{list}/kanji/batch",
                                          new { characters = new[] { Go, San, "xy", "猫" }, text = "壱と弐、また壱" }));
        (batch.GetProperty("added").GetInt32(), batch.GetProperty("skipped").GetInt32(), batch.GetProperty("unknown").GetInt32())
            .Should().Be((3, 1, 2));

        var listed = await Get($"/api/srs/study-decks/{list}/kanji");
        listed.GetProperty("total").GetInt32().Should().Be(4);
        listed.GetProperty("kanji").EnumerateArray().Select(k => k.GetProperty("character").GetString()).Should().Equal(San, Go, Ichi, Ni);
        var san = listed.GetProperty("kanji")[0];
        san.GetProperty("jlptLevel").GetInt32().Should().Be(3);
        san.GetProperty("grade").GetInt32().Should().Be(8);
        san.GetProperty("state").ValueKind.Should().Be(JsonValueKind.Null);

        (await Json(await Send(HttpMethod.Post, $"/api/srs/study-decks/{list}/kanji/batch-delete", new { characters = new[] { San } })))
            .GetProperty("removed").GetInt32().Should().Be(1);
        (await Json(await Send(HttpMethod.Post, $"/api/srs/study-decks/{list}/kanji/batch-delete", new { characters = new[] { San } })))
            .GetProperty("removed").GetInt32().Should().Be(0);
        (await Json(await Send(HttpMethod.Post, $"/api/srs/study-decks/{list}/kanji/batch-delete", new { characters = new[] { Go, Ni, Shi } })))
            .GetProperty("removed").GetInt32().Should().Be(2);
        (await Get($"/api/srs/study-decks/{list}/kanji")).GetProperty("kanji").EnumerateArray().Select(k => k.GetProperty("character").GetString())
            .Should().Equal(Ichi);
    }

    [Fact]
    public async Task KanjiListEndpoints_RefuseOtherDeckTypesAndOtherUsers()
    {
        var all = await AddDeck(DeckBody(KanjiDeckSource.All));
        var words = await AddDeck(new { deckType = (int)StudyDeckType.StaticWordList, name = "Words" });
        var list = await AddDeck(DeckBody(KanjiDeckSource.List));

        foreach (var id in new[] { all, words })
        {
            (await Send(HttpMethod.Post, $"/api/srs/study-decks/{id}/kanji/batch", new { characters = new[] { San } }))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await Send(HttpMethod.Post, $"/api/srs/study-decks/{id}/kanji/batch-delete", new { characters = new[] { San } }))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        (await Send(HttpMethod.Get, $"/api/srs/study-decks/{words}/kanji")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var otherUser = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/srs/study-decks/{list}/kanji/batch")
                                                .WithUser(TestUsers.UserB).WithJsonContent(new { characters = new[] { San } }));
        otherUser.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Send(HttpMethod.Post, $"/api/srs/study-decks/{list}/kanji/batch", new { characters = Array.Empty<string>() }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task KanjiPage_SeesWhichListDecksHoldTheKanji()
    {
        var holding = await AddDeck(DeckBody(KanjiDeckSource.List, name: "Holding"));
        var empty = await AddDeck(DeckBody(KanjiDeckSource.List, name: "Empty"));
        await AddDeck(DeckBody(KanjiDeckSource.All, name: "Not a list"));
        await Json(await Send(HttpMethod.Post, $"/api/srs/study-decks/{holding}/kanji/batch", new { characters = new[] { San } }));

        var decks = (await Get($"/api/srs/kanji/{Uri.EscapeDataString(San)}/decks")).EnumerateArray().ToList();

        decks.Select(d => (d.GetProperty("userStudyDeckId").GetInt32(), d.GetProperty("contains").GetBoolean()))
             .Should().Equal((holding, true), (empty, false));
        (await Send(HttpMethod.Get, "/api/srs/kanji/ab/decks")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task KanjiListDeck_ServesItsKanjiInListOrder_AndACandidateBecomesACardOnlyOnItsFirstReview()
    {
        await SetSettings();
        var list = await AddDeck(DeckBody(KanjiDeckSource.List, name: "List"));
        await Json(await Send(HttpMethod.Post, $"/api/srs/study-decks/{list}/kanji/batch", new { characters = new[] { Go, San, Ichi } }));

        var (_, kanji) = await Batch("Kanji");
        NewKanji(kanji).Should().Equal(Go, San, Ichi);
        kanji.Should().OnlyContain(c => c.GetProperty("sourceDeckName").GetString() == "List");
        (await KanjiCardCount()).Should().Be(0);

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/review", new { character = Go, rating = (int)FsrsRating.Good }));
        var card = await InUserDb(db => db.KanjiCards.SingleAsync(c => c.UserId == TestUsers.UserA));
        (card.KanjiCharacter, card.Source).Should().Be((Go, CardSource.Review));
        card.State.Should().NotBe(FsrsState.New);
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(San, Ichi);

        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{list}",
                              new { kanjiOrder = (int)KanjiDeckOrder.ComponentOrder }));
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(San, Ichi);
        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{list}", new { kanjiOrder = (int)KanjiDeckOrder.Grade }));
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(Ichi, San);

        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{list}", new { kanjiSource = (int)KanjiDeckSource.All }));
        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{list}", new { kanjiSource = (int)KanjiDeckSource.List }));
        (await Get($"/api/srs/study-decks/{list}/kanji")).GetProperty("total").GetInt32().Should().Be(3, "switching the source away and back keeps the list");
    }

    [Fact]
    public async Task RoundRobin_ContinuesFromTheDeckAfterTheLastKanjiReviewed()
    {
        await SetSettings(kanjiNewPerDay: 2, gathering: StudyNewCardGathering.RoundRobin);
        var mediaDeck = await AddMediaDeck(SanDeckWord, GoDeckWord);
        await AddDeck(DeckBody(KanjiDeckSource.Grade, from: 1, to: 2, name: "First"));
        var second = await AddDeck(DeckBody(KanjiDeckSource.Media, sourceDeckIds: [mediaDeck], name: "Second"));

        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(Ni, San);

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/review", new { character = Ni, rating = (int)FsrsRating.Good }));

        var settings = await InUserDb(db => db.UserFsrsSettings.AsNoTracking().SingleAsync(s => s.UserId == TestUsers.UserA));
        settings.KanjiNewCardCursorStudyDeckId.Should().Be(second);
        settings.NewCardCursorStudyDeckId.Should().BeNull("the word cursor is left alone");
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal([San], "the deck after the reviewed kanji's deck goes first");
    }

    [Fact]
    public async Task ForgottenKanji_IsADeckCandidateAgain_AndStartsFresh()
    {
        await SetSettings();
        await SeedKanjiCard(San, FsrsState.Review);
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/set-state", new { character = San, state = "forget-add" }));
        await AddDeck(DeckBody(KanjiDeckSource.Jouyou));

        NewKanji((await Batch("Kanji")).Kanji).Should().Contain(San);
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/review", new { character = San, rating = (int)FsrsRating.Good }));

        (await InUserDb(db => db.KanjiCards.Include(c => c.ReviewLogs).SingleAsync(c => c.KanjiCharacter == San))).ReviewLogs.Should().ContainSingle();
        (await InUserDb(db => db.KanjiCardArchives.CountAsync(a => a.KanjiCharacter == San))).Should().Be(1);
    }

    [Theory]
    [InlineData(KanjiDeckSource.Rtk, KanjiDeckOrder.Curriculum, (short)1, (short)4, new[] { Ni, Ichi, San, Go })]
    [InlineData(KanjiDeckSource.Rtk, KanjiDeckOrder.ComponentOrder, (short)1, (short)4, new[] { Ni, San, Ichi, Go })]
    [InlineData(KanjiDeckSource.Rtk, KanjiDeckOrder.Curriculum, (short)1, null, new[] { Ni, Ichi, San })]
    [InlineData(KanjiDeckSource.Kanken, KanjiDeckOrder.Curriculum, (short)7, (short)13, new[] { Ni, Ichi, Go, Shi })]
    [InlineData(KanjiDeckSource.Kanken, KanjiDeckOrder.Curriculum, (short)13, (short)7, new[] { Shi })]
    [InlineData(KanjiDeckSource.WaniKani, KanjiDeckOrder.Curriculum, (short)14, (short)14, new[] { San })]
    [InlineData(KanjiDeckSource.WaniKani, KanjiDeckOrder.Curriculum, (short)1, (short)13, new string[0])]
    [InlineData(KanjiDeckSource.Klc, KanjiDeckOrder.Curriculum, (short)2, (short)9, new[] { Ni, San, Ichi })]
    [InlineData(KanjiDeckSource.Tmw, KanjiDeckOrder.Curriculum, (short)2, (short)7, new[] { San, Ichi, Ni, Go, Shi })]
    [InlineData(KanjiDeckSource.Jlpt, KanjiDeckOrder.Curriculum, (short)3, (short)1, new[] { San, Go, Ichi, Ni })]
    public async Task ScaleSource_TakesThePageGroupsInRange_InTheScalesOwnOrder(KanjiDeckSource source, KanjiDeckOrder order, short from, short? to,
                                                                             string[] expected)
    {
        await SetSettings();
        await AddDeck(DeckBody(source, order, from, to));

        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(expected);
    }

    [Fact]
    public async Task ScaleSource_RejectsBoundsOutsideThePageGroups()
    {
        var cases = new (KanjiDeckSource Source, short From, short? To)[]
        {
            (KanjiDeckSource.Kanken, 0, null),
            (KanjiDeckSource.Kanken, 14, null),
            (KanjiDeckSource.WaniKani, 1, 61),
            (KanjiDeckSource.Rtk, 5, null),
            (KanjiDeckSource.Klc, 10, null),
            (KanjiDeckSource.Tmw, 11, null),
        };

        foreach (var (source, from, to) in cases)
        {
            (await Send(HttpMethod.Post, "/api/srs/study-decks", DeckBody(source, from: from, to: to)))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest, $"{source} ({from}..{to}) is out of bounds");
            (await Send(HttpMethod.Post, "/api/srs/study-decks", DeckBody(source)))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest, $"{source} needs a range");
        }
    }

    [Fact]
    public async Task CurriculumOrder_OnlyAppliesToAScaleSource()
    {
        foreach (var source in new[] { KanjiDeckSource.All, KanjiDeckSource.Grade, KanjiDeckSource.List })
            (await Send(HttpMethod.Post, "/api/srs/study-decks", DeckBody(source, KanjiDeckOrder.Curriculum, from: 1)))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task KanjiListDeck_CanBeCreatedWithItsFirstKanji_UnderTheBatchRules()
    {
        await SetSettings();
        var created = await Json(await Send(HttpMethod.Post, "/api/srs/study-decks", new
                                                                                    {
                                                                                        deckType = (int)StudyDeckType.KanjiDynamic, name = "Started",
                                                                                        kanjiSource = (int)KanjiDeckSource.List,
                                                                                        kanjiCharacters = new[] { Go, Go, "猫", "xy" },
                                                                                        kanjiText = "参と壱、また参"
                                                                                    }));
        (created.GetProperty("added").GetInt32(), created.GetProperty("skipped").GetInt32(), created.GetProperty("unknown").GetInt32())
            .Should().Be((3, 1, 2));
        var id = created.GetProperty("userStudyDeckId").GetInt32();
        (await Get($"/api/srs/study-decks/{id}/kanji")).GetProperty("kanji").EnumerateArray().Select(k => k.GetProperty("character").GetString())
            .Should().Equal(Go, San, Ichi);
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(Go, San, Ichi);

        var plain = await Json(await Send(HttpMethod.Post, "/api/srs/study-decks", DeckBody(KanjiDeckSource.List, name: "Empty")));
        plain.EnumerateObject().Select(p => p.Name).Should().Equal("userStudyDeckId");
    }

    [Fact]
    public async Task InitialKanjiList_IsRefusedWithoutCreatingTheDeck()
    {
        (await Send(HttpMethod.Post, "/api/srs/study-decks", new
                                                             {
                                                                 deckType = (int)StudyDeckType.KanjiDynamic, name = "Not a list",
                                                                 kanjiSource = (int)KanjiDeckSource.All,
                                                                 kanjiCharacters = new[] { Go }
                                                             }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(HttpMethod.Post, "/api/srs/study-decks", new
                                                             {
                                                                 deckType = (int)StudyDeckType.KanjiDynamic, name = "Too long",
                                                                 kanjiSource = (int)KanjiDeckSource.List,
                                                                 kanjiText = new string('参', 200_001)
                                                             }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(HttpMethod.Post, "/api/srs/study-decks", new
                                                             {
                                                                 deckType = (int)StudyDeckType.KanjiDynamic, name = "Too many",
                                                                 kanjiSource = (int)KanjiDeckSource.List,
                                                                 kanjiCharacters = Enumerable.Repeat(Go, 10_001).ToArray()
                                                             }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await InUserDb(db => db.UserStudyDecks.CountAsync())).Should().Be(0);
        (await InUserDb(db => db.UserStudyDeckKanji.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task DeckKanjiList_ListsAnyKanjiDeckInDeckOrder_InPages()
    {
        var all = await AddDeck(DeckBody(KanjiDeckSource.All, KanjiDeckOrder.FrequencyRank));
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/set-state-bulk", new { characters = new[] { Ni }, state = "suspend-add" }));

        var full = await Get($"/api/srs/study-decks/{all}/kanji");
        full.GetProperty("total").GetInt32().Should().Be(4, "the all source leaves rare kanji out unless asked");
        full.GetProperty("kanji").EnumerateArray().Select(k => k.GetProperty("character").GetString()).Should().Equal(Go, Ni, San, Ichi);
        full.GetProperty("kanji")[1].GetProperty("state").GetInt32().Should().Be((int)FsrsState.Suspended, "a tracked kanji stays in the list");

        var page = await Get($"/api/srs/study-decks/{all}/kanji?offset=1&limit=2");
        page.GetProperty("total").GetInt32().Should().Be(4);
        page.GetProperty("offset").GetInt32().Should().Be(1);
        page.GetProperty("kanji").EnumerateArray().Select(k => k.GetProperty("character").GetString()).Should().Equal(Ni, San);
    }

    [Fact]
    public async Task DeckKanjiList_SearchesSortsAndFilters()
    {
        var all = await AddDeck(DeckBody(KanjiDeckSource.All, KanjiDeckOrder.FrequencyRank));
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/set-state-bulk", new { characters = new[] { Ni }, state = "suspend-add" }));

        async Task<List<string?>> Characters(string query)
            => (await Get($"/api/srs/study-decks/{all}/kanji?{query}")).GetProperty("kanji").EnumerateArray()
                                                                      .Select(k => k.GetProperty("character").GetString()).ToList();

        (await Characters("sortBy=grade")).Should().Equal(Ichi, Ni, San, Go);
        var kanken = KanjiScaleGroups.GroupIndexes(KanjiScaleGroups.Kanken);
        (await Characters("sortBy=kanken")).Should().Equal(new[] { Go, Ni, San, Ichi }.OrderBy(c => kanken.GetValueOrDefault(c, int.MaxValue)));
        (await Characters("sortBy=frequency&sortOrder=1")).Should().Equal(Ichi, San, Ni, Go);
        (await Characters("sortOrder=1")).Should().Equal(Ichi, San, Ni, Go);
        (await Characters($"search={Uri.EscapeDataString(San + Go)}")).Should().Equal(Go, San);
        (await Characters("status=new")).Should().Equal(Go, San, Ichi);
        (await Characters("jouyou=only")).Should().Equal(Ni, San, Ichi);
        (await Characters("jouyou=exclude")).Should().Equal(Go);

        var suspended = await Get($"/api/srs/study-decks/{all}/kanji?status=suspended,mature");
        suspended.GetProperty("total").GetInt32().Should().Be(1);
        suspended.GetProperty("deckTotal").GetInt32().Should().Be(4);
        var ni = suspended.GetProperty("kanji")[0];
        ni.GetProperty("character").GetString().Should().Be(Ni);
        ni.GetProperty("status").GetString().Should().Be("suspended");
        ni.GetProperty("frequencyRank").GetInt32().Should().Be(100);
        ni.GetProperty("occurrences").ValueKind.Should().Be(JsonValueKind.Null, "only media decks count occurrences");

        var media = await AddDeck(DeckBody(KanjiDeckSource.Media, sourceDeckIds: [await AddMediaDeck(SanDeckWord, GoDeckWord)]));
        var counted = await Get($"/api/srs/study-decks/{media}/kanji?sortBy=occurrences&sortOrder=1");
        counted.GetProperty("kanji").EnumerateArray().Should().OnlyContain(k => k.GetProperty("occurrences").GetInt64() > 0);
    }

    [Fact]
    public async Task MediaDeckKanji_ListsVocabularyKanjiMostUsedFirst_WithTheViewersStatusWhenSignedIn()
    {
        var deckId = await AddMediaDeck(null, (SanDeckWord, 2), (GoDeckWord, 5), (OtherWord, 9));

        var anonymous = await Json(await _client.GetAsync($"/api/media-deck/{deckId}/kanji"));
        anonymous.GetProperty("deck").GetProperty("deckId").GetInt32().Should().Be(deckId);
        var page = anonymous.GetProperty("page");
        page.GetProperty("deckTotal").GetInt32().Should().Be(2, "a word without kanji rows adds none");
        page.GetProperty("kanji").EnumerateArray()
            .Select(k => (k.GetProperty("character").GetString(), k.GetProperty("occurrences").GetInt64()))
            .Should().Equal((Go, 5), (San, 2));
        page.GetProperty("kanji").EnumerateArray().Should().OnlyContain(k => k.GetProperty("status").GetString() == "new"
                                                                             && k.GetProperty("state").ValueKind == JsonValueKind.Null);

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/set-state", new { character = San, state = "suspend-add" }));
        var suspended = (await Get($"/api/media-deck/{deckId}/kanji?status=suspended")).GetProperty("page");
        suspended.GetProperty("total").GetInt32().Should().Be(1);
        suspended.GetProperty("kanji")[0].GetProperty("character").GetString().Should().Be(San);
        (await Json(await _client.GetAsync($"/api/media-deck/{deckId}/kanji?status=suspended"))).GetProperty("page").GetProperty("total").GetInt32()
            .Should().Be(0, "a visitor has no cards");

        (await _client.GetAsync("/api/media-deck/999999/kanji")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DefaultMode_CoversWordsUntilKanjiStudyIsOn_ThenBothTypes_AndAnExplicitModeWins()
    {
        await SetSettings(kanjiNewPerDay: 2);

        var plain = await Get("/api/srs/due-summary");
        plain.TryGetProperty("hasKanji", out _).Should().BeFalse();
        plain.TryGetProperty("sessionMode", out _).Should().BeFalse();
        plain.TryGetProperty("kanji", out _).Should().BeFalse();
        (await Get("/api/srs/study-batch?limit=100")).TryGetProperty("mode", out _).Should().BeFalse();

        await AddDeck(DeckBody(KanjiDeckSource.All));

        var both = await Get("/api/srs/due-summary");
        both.GetProperty("hasKanji").GetBoolean().Should().BeTrue();
        both.GetProperty("sessionMode").GetString().Should().Be("Interleaved");
        both.GetProperty("kanji").GetProperty("newCardsAvailable").GetInt32().Should().Be(2);
        both.GetProperty("newCardsAvailable").GetInt32()
            .Should().Be(both.GetProperty("words").GetProperty("newCardsAvailable").GetInt32() + 2);
        both.GetProperty("reviewBudgetLeft").GetInt32()
            .Should().Be(both.GetProperty("words").GetProperty("reviewBudgetLeft").GetInt32()
                         + both.GetProperty("kanji").GetProperty("reviewBudgetLeft").GetInt32());
        both.GetProperty("words").TryGetProperty("words", out _).Should().BeFalse();
        (await Get("/api/srs/study-batch?limit=100")).GetProperty("mode").GetString().Should().Be("Interleaved");

        var explicitKanji = await Get("/api/srs/due-summary?mode=Kanji");
        explicitKanji.GetProperty("sessionMode").GetString().Should().Be("Kanji");
        explicitKanji.GetProperty("newCardsAvailable").GetInt32().Should().Be(2);
        (await Get("/api/srs/due-summary?mode=Kanji")).GetProperty("newCardsAvailable").GetInt32().Should().Be(2);
        var explicitWords = await Get("/api/srs/due-summary?mode=Words");
        explicitWords.TryGetProperty("sessionMode", out _).Should().BeFalse();
        explicitWords.GetProperty("hasKanji").GetBoolean().Should().BeTrue();

        var batch = await Get("/api/srs/study-batch?limit=100&mode=Kanji");
        batch.GetProperty("mode").GetString().Should().Be("Kanji");
        batch.GetProperty("cards").EnumerateArray().Should().HaveCount(2).And
             .OnlyContain(c => c.GetProperty("cardType").GetInt32() == (int)CardType.Kanji && c.GetProperty("cardId").GetInt64() == 0);
        (await Get("/api/srs/study-batch?limit=100&mode=Words")).TryGetProperty("mode", out _).Should().BeFalse();

        (await Send(HttpMethod.Get, "/api/srs/due-summary?mode=9")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(HttpMethod.Get, "/api/srs/study-batch?mode=9")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task KanjiStudy_IsOffByDefault_TurnsOnWithAKanjiDeck_AndHidesKanjiWhenTurnedOff()
    {
        await SetSettings(kanjiNewPerDay: 2);
        (await Get("/api/srs/study-settings")).GetProperty("kanjiStudyEnabled").GetBoolean().Should().BeFalse();

        var deckId = await AddDeck(DeckBody(KanjiDeckSource.All));

        (await Get("/api/srs/study-settings")).GetProperty("kanjiStudyEnabled").GetBoolean().Should().BeTrue("adding a kanji deck turns kanji study on");
        (await Get("/api/srs/due-summary")).GetProperty("hasKanji").GetBoolean().Should().BeTrue();
        (await Get("/api/srs/study-decks")).EnumerateArray().Select(d => d.GetProperty("userStudyDeckId").GetInt32()).Should().Contain(deckId);

        var body = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await Get("/api/srs/study-settings")).GetRawText())!;
        body.Remove("kanjiStudyEnabled");
        await Json(await Send(HttpMethod.Put, "/api/srs/study-settings", body));
        (await Get("/api/srs/study-settings")).GetProperty("kanjiStudyEnabled").GetBoolean().Should().BeTrue("a client that omits the switch keeps it");

        body["kanjiStudyEnabled"] = JsonSerializer.SerializeToElement(false);
        await Json(await Send(HttpMethod.Put, "/api/srs/study-settings", body));

        var off = await Get("/api/srs/due-summary");
        off.TryGetProperty("hasKanji", out _).Should().BeFalse();
        off.TryGetProperty("sessionMode", out _).Should().BeFalse("a request without a mode covers words while kanji study is off");
        (await Get("/api/srs/study-batch?limit=100")).TryGetProperty("mode", out _).Should().BeFalse();
        (await Get("/api/srs/study-decks")).EnumerateArray().Should().BeEmpty("a kanji deck is hidden, not removed");
        (await Get("/api/srs/due-summary?mode=Kanji")).GetProperty("newCardsAvailable").GetInt32().Should().Be(0);

        body["kanjiStudyEnabled"] = JsonSerializer.SerializeToElement(true);
        await Json(await Send(HttpMethod.Put, "/api/srs/study-settings", body));

        (await Get("/api/srs/study-decks")).EnumerateArray().Select(d => d.GetProperty("userStudyDeckId").GetInt32()).Should().Contain(deckId);
        var on = await Get("/api/srs/due-summary");
        on.GetProperty("sessionMode").GetString().Should().Be("Interleaved");
        on.GetProperty("kanji").GetProperty("newCardsAvailable").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task KanjiCardLayout_DefaultsToEverySection_RoundTrips_AndSurvivesAClientThatOmitsIt()
    {
        var layout = (await Get("/api/srs/study-settings")).GetProperty("kanjiCardLayout");
        foreach (var key in new[] { "showReadings", "showComponents", "showKnownWords", "showStrokeOrder", "showBadges" })
            layout.GetProperty(key).GetBoolean().Should().BeTrue(key);

        var body = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await Get("/api/srs/study-settings")).GetRawText())!;
        body["kanjiCardLayout"] = JsonSerializer.SerializeToElement(new { showReadings = false, showStrokeOrder = false });
        var saved = (await Json(await Send(HttpMethod.Put, "/api/srs/study-settings", body))).GetProperty("kanjiCardLayout");
        saved.GetProperty("showReadings").GetBoolean().Should().BeFalse();
        saved.GetProperty("showStrokeOrder").GetBoolean().Should().BeFalse();
        saved.GetProperty("showComponents").GetBoolean().Should().BeTrue("an omitted section keeps its default");

        body.Remove("kanjiCardLayout");
        await Json(await Send(HttpMethod.Put, "/api/srs/study-settings", body));
        (await Get("/api/srs/study-settings")).GetProperty("kanjiCardLayout").GetProperty("showReadings").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task KanjiReviewStyles_DefaultToStandard_RoundTrip_SurviveAClientThatOmitsThem_AndAreNeverAllOff()
    {
        var styles = (await Get("/api/srs/study-settings")).GetProperty("kanjiReviewStyles");
        styles.GetProperty("standard").GetBoolean().Should().BeTrue();
        foreach (var key in new[] { "meaning", "reading", "draw" })
            styles.GetProperty(key).GetBoolean().Should().BeFalse(key);
        styles.GetProperty("drawMode").GetString().Should().Be("Strict");
        styles.GetProperty("drawPrompt").GetString().Should().Be("Word");
        styles.GetProperty("drawShowInk").GetBoolean().Should().BeFalse();
        styles.GetProperty("learnNew").GetBoolean().Should().BeTrue();

        var body = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await Get("/api/srs/study-settings")).GetRawText())!;
        body["kanjiReviewStyles"] = JsonSerializer.SerializeToElement(new { standard = false, draw = true, drawMode = "Permissive", drawPrompt = "Sentence", drawShowInk = true, learnNew = false });
        await Json(await Send(HttpMethod.Put, "/api/srs/study-settings", body));

        body.Remove("kanjiReviewStyles");
        await Json(await Send(HttpMethod.Put, "/api/srs/study-settings", body));
        var kept = (await Get("/api/srs/study-settings")).GetProperty("kanjiReviewStyles");
        kept.GetProperty("standard").GetBoolean().Should().BeFalse();
        kept.GetProperty("draw").GetBoolean().Should().BeTrue();
        kept.GetProperty("drawMode").GetString().Should().Be("Permissive");
        kept.GetProperty("drawPrompt").GetString().Should().Be("Sentence");
        kept.GetProperty("drawShowInk").GetBoolean().Should().BeTrue();
        kept.GetProperty("learnNew").GetBoolean().Should().BeFalse();

        body["kanjiReviewStyles"] = JsonSerializer.SerializeToElement(new { standard = false, draw = true, drawMode = "Paper" });
        await Json(await Send(HttpMethod.Put, "/api/srs/study-settings", body));
        (await Get("/api/srs/study-settings")).GetProperty("kanjiReviewStyles").GetProperty("drawMode").GetString().Should().Be("Paper");

        body["kanjiReviewStyles"] = JsonSerializer.SerializeToElement(new { standard = false, meaning = false, reading = false, draw = false });
        var reset = (await Json(await Send(HttpMethod.Put, "/api/srs/study-settings", body))).GetProperty("kanjiReviewStyles");
        reset.GetProperty("standard").GetBoolean().Should().BeTrue("an empty rotation would leave nothing to study");
    }

    [Fact]
    public async Task KanjiCardList_SearchesByCharacter_Meaning_AndReading()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var go = await db.Kanjis.SingleAsync(k => k.Character == Go);
            go.Meanings = ["fivefold"];
            go.OnReadings = ["ゴ"];
            go.KunReadings = ["いつ.つ"];
            await db.SaveChangesAsync();
        }

        try
        {
            await Json(await Send(HttpMethod.Post, "/api/srs/kanji/set-state-bulk", new { characters = new[] { Ichi, Ni, San, Go }, state = "suspend-add" }));

            async Task<List<string>> Search(string text)
                => (await Get($"/api/srs/kanji/cards?sortBy=character&search={Uri.EscapeDataString(text)}")).GetProperty("data").EnumerateArray()
                                                                                                        .Select(c => c.GetProperty("character").GetString()!)
                                                                                                        .ToList();

            (await Search($"{San}と{Go}")).Should().BeEquivalentTo([San, Go]);
            (await Search("NUMER")).Should().BeEquivalentTo([Ichi, Ni, San]);
            (await Search("five")).Should().Equal(Go);
            (await Search("イチ")).Should().BeEquivalentTo([Ichi, Ni, San], "katakana matches the on reading");
            (await Search("いつつ")).Should().Equal([Go], "okurigana dots are ignored");
            (await Search("nothing")).Should().BeEmpty();
            (await Get("/api/srs/kanji/cards?search=five")).GetProperty("totalItems").GetInt32().Should().Be(1);

            await Json(await Send(HttpMethod.Put, $"/api/user/kanji-notes/{Uri.EscapeDataString(Ni)}", new { keyword = "Twin Peaks" }));
            (await Search("twin")).Should().Equal([Ni], "the user's keyword is searched too");
            (await Search("five")).Should().Equal(Go);
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var go = await db.Kanjis.SingleAsync(k => k.Character == Go);
            go.Meanings = ["numeral"];
            go.OnReadings = ["イチ"];
            go.KunReadings = ["ひと"];
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<UserDbContext>().UserKanjiNotes.ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task IncludeComponents_TeachesPartsFirst_WalksThroughUngradedParts_AndNamesTheKanjiTheyLeadTo()
    {
        await SetSettings();
        var id = await AddListDeck(includeComponents: true, Go);

        var (_, kanji) = await Batch("Kanji");
        NewKanji(kanji).Should().Equal([Ni, San, Go], "肆 has no grade or JLPT level, so only its own part 参 is taught, and 壱 is not a direct part");
        kanji.Select(c => c.TryGetProperty("componentOf", out var of) ? of.GetString() : null).Should().Equal(Go, Go, null);

        var deck = (await Get("/api/srs/study-decks")).EnumerateArray().Single(d => d.GetProperty("userStudyDeckId").GetInt32() == id);
        deck.GetProperty("kanjiIncludeComponents").GetBoolean().Should().BeTrue();
        deck.GetProperty("totalWords").GetInt32().Should().Be(1, "the deck total stays the chosen kanji");
        deck.GetProperty("kanjiComponentCount").GetInt32().Should().Be(2);
        deck.GetProperty("unseenCount").GetInt32().Should().Be(3);
        (await Get($"/api/srs/study-decks/{id}/kanji")).GetProperty("total").GetInt32().Should().Be(3, "the list shows the components too");
    }

    [Fact]
    public async Task IncludeComponents_TeachesAPartOutsideJouyou_WhenItHasAGradeOrAJlptLevel()
    {
        await SetSettings();
        await AddListDeck(includeComponents: true, San);

        NewKanji((await Batch("Kanji")).Kanji).Should().Equal([Ni, Go, San], "伍 is grade 9, and brings its own part 弐");
    }

    [Fact]
    public async Task IncludeComponents_IsOffByDefault_AndCanBeTurnedOnLater()
    {
        await SetSettings();
        var id = await AddListDeck(includeComponents: false, Go);
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(Go);
        var deck = (await Get("/api/srs/study-decks")).EnumerateArray().Single(d => d.GetProperty("userStudyDeckId").GetInt32() == id);
        deck.GetProperty("kanjiIncludeComponents").GetBoolean().Should().BeFalse();
        deck.TryGetProperty("kanjiComponentCount", out _).Should().BeFalse();

        await Json(await Send(HttpMethod.Put, $"/api/srs/study-decks/{id}", new { kanjiIncludeComponents = true }));
        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(Ni, San, Go);
    }

    [Fact]
    public async Task IncludeComponents_SkipsPartsWithAKanjiCard()
    {
        await SetSettings();
        await SeedKanjiCard(San, FsrsState.Blacklisted);
        await SeedKanjiCard(Ni, FsrsState.Review);
        var id = await AddListDeck(includeComponents: true, Go);

        NewKanji((await Batch("Kanji")).Kanji).Should().Equal(Go);
        var deck = (await Get("/api/srs/study-decks")).EnumerateArray().Single(d => d.GetProperty("userStudyDeckId").GetInt32() == id);
        deck.GetProperty("kanjiComponentCount").GetInt32().Should().Be(0);
        deck.GetProperty("unseenCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task IncludeComponents_IgnoresKanjiKnownThroughVocabulary()
    {
        await SetSettings();
        await MarkKnownThroughTheGrid(Ni);
        await AddListDeck(includeComponents: true, Go);

        NewKanji((await Batch("Kanji")).Kanji).Should().Equal([Ni, San, Go], "a grid score is not SRS knowledge");
    }

    [Fact]
    public async Task KanjiList_ShowsTheComponentsBeforeTheKanjiTheyBelongTo()
    {
        await SetSettings();
        var id = await AddListDeck(includeComponents: true, Go);

        async Task<List<(string? Character, string? ComponentOf)>> Listed()
            => (await Get($"/api/srs/study-decks/{id}/kanji")).GetProperty("kanji").EnumerateArray()
               .Select(k => (k.GetProperty("character").GetString(),
                             k.TryGetProperty("componentOf", out var of) && of.ValueKind == JsonValueKind.String ? of.GetString() : null))
               .ToList();

        (await Listed()).Should().Equal((Ni, Go), (San, Go), (Go, null));

        await SeedKanjiCard(San, FsrsState.Review);
        (await Listed()).Should().Equal([(Ni, Go), (San, Go), (Go, null)], "a studied component stays listed");

        await SeedKanjiCard(Go, FsrsState.Review);
        (await Listed()).Should().Equal([(San, Go), (Go, null)], "a kanji with a card no longer brings the parts that have none");
    }

    [Fact]
    public async Task IncludeComponents_MovesAPartAlreadyInTheDeckForward_WhateverTheOrder()
    {
        await SetSettings();
        await AddListDeck(includeComponents: true, Go, Ichi, San);

        var (_, kanji) = await Batch("Kanji");
        NewKanji(kanji).Should().Equal(Ni, San, Go, Ichi);
        kanji.Select(c => c.TryGetProperty("componentOf", out var of) ? of.GetString() : null).Should().Equal(Go, null, null, null);
    }

    [Fact]
    public async Task PreviewCount_ReportsTheComponentsSeparately()
    {
        var body = new
                   {
                       deckType = (int)StudyDeckType.KanjiDynamic, name = "Preview", kanjiSource = (int)KanjiDeckSource.Grade,
                       kanjiRangeFrom = (short)1, kanjiRangeTo = (short)1, kanjiIncludeComponents = true
                   };
        var preview = await Json(await Send(HttpMethod.Post, "/api/srs/study-decks/preview-count", body));

        (preview.GetProperty("total").GetInt32(), preview.GetProperty("unlearned").GetInt32(), preview.GetProperty("components").GetInt32())
            .Should().Be((1, 1, 0), "壱 has no parts");

        var jlpt = await Json(await Send(HttpMethod.Post, "/api/srs/study-decks/preview-count", new
                                                                                                {
                                                                                                    deckType = (int)StudyDeckType.KanjiDynamic,
                                                                                                    name = "Preview",
                                                                                                    kanjiSource = (int)KanjiDeckSource.Jlpt,
                                                                                                    kanjiRangeFrom = (short)1,
                                                                                                    kanjiIncludeComponents = true
                                                                                                }));
        (jlpt.GetProperty("total").GetInt32(), jlpt.GetProperty("unlearned").GetInt32(), jlpt.GetProperty("components").GetInt32())
            .Should().Be((3, 4, 1), "N1 holds 弐 壱 伍, and 伍 brings 参 from N3");
    }
}

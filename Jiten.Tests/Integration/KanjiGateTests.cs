using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

/// <summary>Dictionary tables outlive ResetDatabaseAsync, so the kanji and words are seeded once per fixture. The word deck holds, in order: 甲乙, 丙, a kana word, 乙丙.</summary>
public class KanjiGateTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    private readonly string _middayZone = TestZones.WithLocalHour(DateTime.UtcNow, 12);

    private const string Kou = "甲";
    private const string Otsu = "乙";
    private const string Hei = "丙";
    private const string Tei = "丁";

    private const int KouOtsuWord = 7_600_001;
    private const int HeiWord = 7_600_002;
    private const int KanaWord = 7_600_003;
    private const int OtsuHeiWord = 7_600_004;

    private static readonly int[] DeckWords = [KouOtsuWord, HeiWord, KanaWord, OtsuHeiWord];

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
        await userDb.UserKanjiGrids.ExecuteDeleteAsync();
        await userDb.UserStudyDeckWords.ExecuteDeleteAsync();
        await userDb.UserStudyDecks.ExecuteDeleteAsync();

        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        if (!await db.Kanjis.AnyAsync(k => k.Character == Kou))
        {
            var order = 0;
            foreach (var character in new[] { Kou, Otsu, Hei, Tei })
                db.Kanjis.Add(new Kanji
                              {
                                  Character = character, Meanings = ["rank"], OnReadings = ["コウ"], KunReadings = ["きのえ"], StrokeCount = 5,
                                  Grade = 8, FrequencyRank = 1000 + order, ComponentOrder = ++order, JlptLevel = TestKanji.JlptLevelOf(character)
                              });

            foreach (var (wordId, text, kanji) in new[]
                     {
                         (KouOtsuWord, "甲乙", new[] { Kou, Otsu }), (HeiWord, "丙", new[] { Hei }), (KanaWord, "かな", Array.Empty<string>()),
                         (OtsuHeiWord, "乙丙", new[] { Otsu, Hei })
                     })
            {
                db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["noun"] });
                db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = [text], PartsOfSpeech = ["noun"] });
                db.WordForms.Add(new JmDictWordForm
                                 {
                                     WordId = wordId, ReadingIndex = 0, Text = text, RubyText = text,
                                     FormType = kanji.Length > 0 ? JmDictFormType.KanjiForm : JmDictFormType.KanaForm
                                 });
                for (short i = 0; i < kanji.Length; i++)
                    db.WordKanjis.Add(new WordKanji { WordId = wordId, ReadingIndex = 0, KanjiCharacter = kanji[i], Position = i });
            }

            await db.SaveChangesAsync();
        }

        (scope.ServiceProvider.GetRequiredService<IMemoryCache>() as MemoryCache)?.Compact(1.0);
        scope.ServiceProvider.GetRequiredService<IWordKanjiCache>().Invalidate();
        scope.ServiceProvider.GetRequiredService<IWordFormSiblingCache>().Reload();
        scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().Invalidate(TestUsers.UserA);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task SetSettings(KanjiGate gate, bool kanjiStudy = true, int kanjiNewPerDay = 10,
                                   StudyNewCardGathering gathering = StudyNewCardGathering.TopDeck)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserFsrsSettings.Add(new UserFsrsSettings
                                    {
                                        UserId = TestUsers.UserA,
                                        SettingsJson = JsonSerializer.Serialize(new StudySettingsDto
                                                                                {
                                                                                    NewCardsPerDay = 20, MaxReviewsPerDay = 200,
                                                                                    KanjiNewCardsPerDay = kanjiNewPerDay, KanjiMaxReviewsPerDay = 200,
                                                                                    BatchSize = 100, Timezone = _middayZone,
                                                                                    Interleaving = StudyInterleaving.NewFirst,
                                                                                    NewCardGathering = gathering,
                                                                                    KanjiStudyEnabled = kanjiStudy, KanjiGate = gate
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

    private async Task<int> AddWordDeck(string name, params int[] wordIds)
    {
        var id = (await Json(await Send(HttpMethod.Post, "/api/srs/study-decks",
                                        new { deckType = (int)StudyDeckType.StaticWordList, name, order = (int)DeckOrder.ImportOrder })))
            .GetProperty("userStudyDeckId").GetInt32();

        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        for (var i = 0; i < wordIds.Length; i++)
            userDb.UserStudyDeckWords.Add(new UserStudyDeckWord { UserStudyDeckId = id, WordId = wordIds[i], ReadingIndex = 0, SortOrder = i });
        await userDb.SaveChangesAsync();
        return id;
    }

    private async Task<int> AddKanjiListDeck(params string[] characters)
        => (await Json(await Send(HttpMethod.Post, "/api/srs/study-decks", new
                                                                          {
                                                                              deckType = (int)StudyDeckType.KanjiDynamic, name = "Kanji list",
                                                                              kanjiSource = (int)KanjiDeckSource.List, kanjiCharacters = characters
                                                                          }))).GetProperty("userStudyDeckId").GetInt32();

    private async Task<(List<int> Words, List<JsonElement> Kanji)> NewCards(string mode)
    {
        var cards = (await Get($"/api/srs/study-batch?mode={mode}&limit=100")).GetProperty("cards").EnumerateArray()
                                                                              .Where(c => c.GetProperty("isNewCard").GetBoolean()).ToList();
        return (cards.Where(c => !c.TryGetProperty("cardType", out _)).Select(c => c.GetProperty("wordId").GetInt32()).ToList(),
                cards.Where(c => c.TryGetProperty("cardType", out var t) && t.GetInt32() == (int)CardType.Kanji).ToList());
    }

    private static List<string> Characters(List<JsonElement> kanji) => kanji.Select(c => c.GetProperty("character").GetString()!).ToList();

    private static int IntOrZero(JsonElement element, string property) => element.TryGetProperty(property, out var value) ? value.GetInt32() : 0;

    private async Task SeedKanjiCard(string character, FsrsState state, int intervalDays = 3)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var lastReview = DateTime.UtcNow.AddDays(-1);
        var card = FsrsCard.ForKanji(TestUsers.UserA, character, state, due: lastReview.AddDays(intervalDays), lastReview: lastReview);
        card.Stability = intervalDays;
        card.Difficulty = 5;
        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().Invalidate(TestUsers.UserA);
    }

    [Fact]
    public async Task GateOff_ServesEveryWordAndReportsNothingLocked()
    {
        await SetSettings(KanjiGate.Off);
        await AddWordDeck("Words", DeckWords);

        var (words, kanji) = await NewCards("Interleaved");
        words.Should().Equal(DeckWords);
        kanji.Should().BeEmpty();

        var summary = await Get("/api/srs/due-summary?mode=Interleaved");
        summary.GetProperty("words").GetProperty("newCardsAvailable").GetInt32().Should().Be(4);
        summary.GetProperty("words").TryGetProperty("lockedWords", out _).Should().BeFalse();
        summary.GetProperty("words").TryGetProperty("newCardDeckIds", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Gate_LocksWordsAndAddsTheirKanjiInTheOrderTheWordsNeedThem()
    {
        await SetSettings(KanjiGate.Young);
        await AddWordDeck("Words", DeckWords);

        (await NewCards("Words")).Words.Should().Equal(KanaWord);

        var (words, kanji) = await NewCards("Interleaved");
        words.Should().Equal(KanaWord);
        Characters(kanji).Should().Equal(Kou, Otsu, Hei);
        kanji.Select(c => c.GetProperty("neededFor").GetString()).Should().Equal("甲乙", "甲乙", "丙");
        kanji.Should().OnlyContain(c => c.GetProperty("sourceDeckName").ValueKind == JsonValueKind.Null);

        var summary = await Get("/api/srs/due-summary?mode=Interleaved");
        var wordSummary = summary.GetProperty("words");
        wordSummary.GetProperty("newCardsAvailable").GetInt32().Should().Be(1);
        wordSummary.GetProperty("lockedWords").GetInt32().Should().Be(3);
        wordSummary.GetProperty("lockedBehindKanji").GetInt32().Should().Be(3);
        summary.GetProperty("kanji").GetProperty("newCardsAvailable").GetInt32().Should().Be(3);
        summary.GetProperty("kanji").GetProperty("gateKanji").GetInt32().Should().Be(3);
        summary.GetProperty("lockedWords").GetInt32().Should().Be(3);
        summary.GetProperty("gateKanji").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Gate_IgnoredWhileKanjiStudyIsOff()
    {
        await SetSettings(KanjiGate.Young, kanjiStudy: false);
        await AddWordDeck("Words", DeckWords);

        (await NewCards("Words")).Words.Should().Equal(DeckWords);
        IntOrZero(await Get("/api/srs/due-summary"), "lockedWords").Should().Be(0);
    }

    [Fact]
    public async Task YoungGate_ReleasesAWordOnceEveryKanjiLeftItsLearningSteps()
    {
        await SetSettings(KanjiGate.Young);
        await AddWordDeck("Words", DeckWords);
        await SeedKanjiCard(Hei, FsrsState.Review);
        await SeedKanjiCard(Kou, FsrsState.Learning);

        var (words, kanji) = await NewCards("Interleaved");
        words.Should().Equal(HeiWord, KanaWord);
        Characters(kanji).Should().Equal([Otsu], "a kanji still in its learning steps locks its word but already has a card");

        var summary = await Get("/api/srs/due-summary?mode=Interleaved");
        summary.GetProperty("words").GetProperty("lockedWords").GetInt32().Should().Be(2);
        summary.GetProperty("words").GetProperty("lockedBehindKanji").GetInt32().Should().Be(2);
        summary.GetProperty("kanji").GetProperty("gateKanji").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task MatureGate_WaitsForAThreeWeekInterval()
    {
        await SetSettings(KanjiGate.Mature);
        await AddWordDeck("Words", DeckWords);
        await SeedKanjiCard(Hei, FsrsState.Review, intervalDays: 3);
        await SeedKanjiCard(Kou, FsrsState.Review, intervalDays: 30);
        await SeedKanjiCard(Otsu, FsrsState.Review, intervalDays: 30);

        var (words, kanji) = await NewCards("Interleaved");
        words.Should().Equal(KouOtsuWord, KanaWord);
        kanji.Should().BeEmpty();
    }

    [Theory]
    [InlineData(FsrsState.Mastered)]
    [InlineData(FsrsState.Blacklisted)]
    [InlineData(FsrsState.Suspended)]
    public async Task Gate_PassesAKanjiTakenOutOfStudy(FsrsState state)
    {
        await SetSettings(KanjiGate.Mature);
        await AddWordDeck("Words", DeckWords);
        await SeedKanjiCard(Hei, state);

        (await NewCards("Words")).Words.Should().Equal(HeiWord, KanaWord);
    }

    [Fact]
    public async Task GateKanji_ComeBeforeKanjiDeckKanjiUnderTheKanjiLimit()
    {
        await SetSettings(KanjiGate.Young, kanjiNewPerDay: 2);
        await AddWordDeck("Words", DeckWords);
        await AddKanjiListDeck(Tei, Otsu);

        Characters((await NewCards("Kanji")).Kanji).Should().Equal(Kou, Otsu);

        var summary = await Get("/api/srs/due-summary?mode=Kanji");
        summary.GetProperty("newCardsAvailable").GetInt32().Should().Be(2);
        summary.GetProperty("newCardDeckIds").GetArrayLength().Should().Be(0, "the gate takes the whole kanji limit, so no kanji deck feeds today");
    }

    [Fact]
    public async Task GateKanji_LeaveTheRestOfTheLimitToKanjiDecksWithoutRepeats()
    {
        await SetSettings(KanjiGate.Young, kanjiNewPerDay: 10);
        await AddWordDeck("Words", DeckWords);
        await AddKanjiListDeck(Tei, Otsu);

        var kanji = (await NewCards("Kanji")).Kanji;
        Characters(kanji).Should().Equal(Kou, Otsu, Hei, Tei);
        kanji[3].GetProperty("sourceDeckName").GetString().Should().Be("Kanji list");
        kanji[3].GetProperty("neededFor").ValueKind.Should().Be(JsonValueKind.Null);
        (await Get("/api/srs/due-summary?mode=Kanji")).GetProperty("newCardsAvailable").GetInt32().Should().Be(4);
    }

    [Theory]
    [InlineData(StudyNewCardGathering.TopDeck)]
    [InlineData(StudyNewCardGathering.RoundRobin)]
    public async Task DueSummary_NamesTheDecksThatFeedNewWordsWhenTheFirstDeckIsFullyLocked(StudyNewCardGathering gathering)
    {
        await SetSettings(KanjiGate.Young, gathering: gathering);
        await AddWordDeck("Locked", KouOtsuWord, OtsuHeiWord);
        var open = await AddWordDeck("Open", HeiWord, KanaWord);

        (await NewCards("Words")).Words.Should().Equal(KanaWord);

        var summary = await Get("/api/srs/due-summary?mode=Words");
        summary.GetProperty("newCardsAvailable").GetInt32().Should().Be(1);
        summary.GetProperty("newCardDeckIds").EnumerateArray().Select(e => e.GetInt32()).Should().Equal(open);
    }

    [Fact]
    public async Task ReviewingAGateKanji_CreatesItsCardAndStopsOfferingIt()
    {
        await SetSettings(KanjiGate.Young);
        await AddWordDeck("Words", DeckWords);

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/review", new { character = Kou, rating = (int)FsrsRating.Good }));

        Characters((await NewCards("Kanji")).Kanji).Should().Equal(Otsu, Hei);
        using var scope = factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<UserDbContext>().KanjiCards.CountAsync(c => c.UserId == TestUsers.UserA && c.KanjiCharacter == Kou))
            .Should().Be(1);
    }

    [Fact]
    public async Task StudyMoreCount_LeavesLockedWordsOut()
    {
        await SetSettings(KanjiGate.Young);
        await AddWordDeck("Words", DeckWords);

        (await Get("/api/srs/study-more-count?mode=extraNew&extraNewCards=50")).GetProperty("count").GetInt32().Should().Be(1);
        (await Get("/api/srs/study-more-count?mode=extraNew&extraNewCards=50&cardType=1")).GetProperty("count").GetInt32().Should().Be(3);
    }

    [Theory]
    [InlineData("extraNewCards=2", 2, 2)]
    [InlineData("extraNewCards=1&extraNewKanji=2", 1, 2)]
    [InlineData("extraNewCards=2&extraNewKanji=0", 2, 0)]
    [InlineData("extraNewCards=0&extraNewKanji=1", 0, 1)]
    public async Task StudyMore_LimitsNewWordsAndNewKanjiSeparately(string extras, int words, int kanji)
    {
        await SetSettings(KanjiGate.Off);
        await AddWordDeck("Words", DeckWords);
        await AddKanjiListDeck(Kou, Otsu, Hei);

        var batch = await Get($"/api/srs/study-batch?mode=Interleaved&limit=100&{extras}");

        var served = batch.GetProperty("cards").EnumerateArray().Select(c => c.TryGetProperty("cardType", out _)).ToList();
        served.Count(isKanji => !isKanji).Should().Be(words);
        served.Count(isKanji => isKanji).Should().Be(kanji);
    }

    [Fact]
    public async Task KanjiGateList_ShowsEachKanjiWithTheWordsWaitingForIt()
    {
        await SetSettings(KanjiGate.Young);
        await AddWordDeck("Words", DeckWords);
        await SeedKanjiCard(Kou, FsrsState.Learning);

        var list = await Get("/api/srs/kanji-gate");
        list.GetProperty("gate").GetString().Should().Be("Young");
        list.GetProperty("lockedWords").GetInt32().Should().Be(3);
        list.GetProperty("totalKanji").GetInt32().Should().Be(3);

        var kanji = list.GetProperty("kanji").EnumerateArray().ToList();
        kanji.Select(k => k.GetProperty("character").GetString()).Should().Equal(Kou, Otsu, Hei);
        kanji.Select(k => k.GetProperty("state").GetString()).Should().Equal("learning", "new", "new");
        kanji[1].GetProperty("wordCount").GetInt32().Should().Be(2);
        kanji[1].GetProperty("words").EnumerateArray().Select(w => w.GetString()).Should().Equal("甲乙", "乙丙");
    }

    [Fact]
    public async Task KanjiGateList_IsEmptyWhileTheGateIsOff()
    {
        await SetSettings(KanjiGate.Off);
        await AddWordDeck("Words", DeckWords);

        var list = await Get("/api/srs/kanji-gate");
        list.GetProperty("gate").GetString().Should().Be("Off");
        list.GetProperty("kanji").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task StudySettings_KeepTheGateWhenAnOlderClientLeavesItOut()
    {
        await SetSettings(KanjiGate.Mature);

        var stored = await Get("/api/srs/study-settings");
        stored.GetProperty("kanjiGate").GetString().Should().Be("Mature");

        var withoutGate = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stored.GetRawText())!;
        withoutGate.Remove("kanjiGate");
        (await Send(HttpMethod.Put, "/api/srs/study-settings", withoutGate)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Get("/api/srs/study-settings")).GetProperty("kanjiGate").GetString().Should().Be("Mature");
    }
}

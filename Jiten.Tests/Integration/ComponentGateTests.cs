using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Dtos;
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

/// <summary>
/// Dictionary tables outlive ResetDatabaseAsync, so the words are seeded once per fixture. 図書館 is built from 図書 and 館.
/// 辛図書 is built from 辛, which is rare and far behind it and so never a prerequisite, and 図書. The word deck holds, in order: 図書館, 辛図書, a kana word.
/// </summary>
public class ComponentGateTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    private readonly string _middayZone = TestZones.WithLocalHour(DateTime.UtcNow, 12);

    private const int Zusho = 7_700_001;
    private const int Kan = 7_700_002;
    private const int Toshokan = 7_700_003;
    private const int Shin = 7_700_004;
    private const int ShinZusho = 7_700_005;
    private const int KanaWord = 7_700_006;
    private const int ToshokanKan = 7_700_000;

    private static readonly int[] DeckWords = [Toshokan, ShinZusho, KanaWord];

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
        await userDb.UserWordSetStates.ExecuteDeleteAsync();
        await userDb.UserStudyDeckWords.ExecuteDeleteAsync();
        await userDb.UserStudyDecks.ExecuteDeleteAsync();

        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        if (!await db.JMDictWords.AnyAsync(w => w.WordId == Zusho))
        {
            var order = 0;
            foreach (var character in new[] { "図", "書", "館", "辛" })
                db.Kanjis.Add(new Kanji
                              {
                                  Character = character, Meanings = ["part"], OnReadings = ["ト"], KunReadings = ["はかる"], StrokeCount = 7,
                                  Grade = 8, FrequencyRank = 2000 + order, ComponentOrder = ++order, JlptLevel = TestKanji.JlptLevelOf(character)
                              });

            foreach (var (wordId, text, rank) in new[]
                     {
                         (Zusho, "図書", 100), (Kan, "館", 200), (Toshokan, "図書館", 500), (Shin, "辛", 90_000), (ShinZusho, "辛図書", 300),
                         (KanaWord, "かな", 50), (ToshokanKan, "図書館館", 600)
                     })
            {
                var kanji = text.Where(c => c >= 0x4E00).Select(c => c.ToString()).ToArray();
                db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["noun"] });
                db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = [text], PartsOfSpeech = ["noun"] });
                db.WordForms.Add(new JmDictWordForm
                                 {
                                     WordId = wordId, ReadingIndex = 0, Text = text, RubyText = text,
                                     FormType = kanji.Length > 0 ? JmDictFormType.KanjiForm : JmDictFormType.KanaForm
                                 });
                db.WordFormFrequencies.Add(new JmDictWordFormFrequency { WordId = wordId, ReadingIndex = 0, FrequencyRank = rank });
                for (short i = 0; i < kanji.Length; i++)
                    db.WordKanjis.Add(new WordKanji { WordId = wordId, ReadingIndex = 0, KanjiCharacter = kanji[i], Position = i });
            }

            db.WordCompositions.AddRange(
                Part(Toshokan, 0, Zusho, "図書"), Part(Toshokan, 1, Kan, "館"), Part(Toshokan, 2, KanaWord, "かな", grammatical: true),
                Part(ShinZusho, 0, Shin, "辛"), Part(ShinZusho, 1, Zusho, "図書"), Part(ShinZusho, 2, KanaWord, "かな"),
                Part(ToshokanKan, 0, Toshokan, "図書館"), Part(ToshokanKan, 1, Kan, "館"));

            await db.SaveChangesAsync();
        }

        (scope.ServiceProvider.GetRequiredService<IMemoryCache>() as MemoryCache)?.Compact(1.0);
        scope.ServiceProvider.GetRequiredService<IWordKanjiCache>().Invalidate();
        scope.ServiceProvider.GetRequiredService<IWordComponentCache>().Invalidate();
        scope.ServiceProvider.GetRequiredService<IWordFormSiblingCache>().Reload();
        scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().Invalidate(TestUsers.UserA);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static JmDictWordComposition Part(int wordId, short position, int componentWordId, string surface, bool grammatical = false)
        => new()
           {
               WordId = wordId, ReadingIndex = 0, Position = position, ComponentWordId = componentWordId, ComponentReadingIndex = 0,
               ComponentSurface = surface, IsGrammatical = grammatical
           };

    private async Task SetSettings(ComponentGate gate, KanjiGate kanjiGate = KanjiGate.Off,
                                   StudyReviewFrom reviewFrom = StudyReviewFrom.AllTracked,
                                   StudyNewCardGathering gathering = StudyNewCardGathering.TopDeck, int? maxRank = null)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserFsrsSettings.Add(new UserFsrsSettings
                                    {
                                        UserId = TestUsers.UserA,
                                        SettingsJson = JsonSerializer.Serialize(new StudySettingsDto
                                                                                {
                                                                                    NewCardsPerDay = 20, MaxReviewsPerDay = 200,
                                                                                    KanjiNewCardsPerDay = 10, KanjiMaxReviewsPerDay = 200,
                                                                                    BatchSize = 100, Timezone = _middayZone,
                                                                                    Interleaving = StudyInterleaving.NewFirst,
                                                                                    NewCardGathering = gathering, ReviewFrom = reviewFrom,
                                                                                    KanjiStudyEnabled = true, KanjiGate = kanjiGate,
                                                                                    ComponentGate = gate, ComponentGateMaxRank = maxRank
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

    private async Task AddKanjiListDeck(params string[] characters)
        => await Json(await Send(HttpMethod.Post, "/api/srs/study-decks", new
                                                                         {
                                                                             deckType = (int)StudyDeckType.KanjiDynamic, name = "Kanji list",
                                                                             kanjiSource = (int)KanjiDeckSource.List, kanjiCharacters = characters
                                                                         }));

    private static bool IsKanji(JsonElement card) => card.TryGetProperty("cardType", out var t) && t.GetInt32() == (int)CardType.Kanji;

    private async Task<List<JsonElement>> Cards(string mode)
        => (await Get($"/api/srs/study-batch?mode={mode}&limit=100")).GetProperty("cards").EnumerateArray().ToList();

    private async Task<List<JsonElement>> NewWordCards(string mode = "Words")
        => (await Cards(mode)).Where(c => c.GetProperty("isNewCard").GetBoolean() && !IsKanji(c)).ToList();

    private async Task<List<int>> NewWords(string mode = "Words")
        => (await NewWordCards(mode)).Select(c => c.GetProperty("wordId").GetInt32()).ToList();

    private async Task<List<int>> WordReviews()
        => (await Cards("Words")).Where(c => !c.GetProperty("isNewCard").GetBoolean()).Select(c => c.GetProperty("wordId").GetInt32()).ToList();

    private async Task<List<string>> KanjiReviews()
        => (await Cards("Kanji")).Where(c => !c.GetProperty("isNewCard").GetBoolean()).Select(c => c.GetProperty("character").GetString()!).ToList();

    private async Task<List<string>> NewKanji()
        => (await Cards("Kanji")).Where(c => c.GetProperty("isNewCard").GetBoolean()).Select(c => c.GetProperty("character").GetString()!).ToList();

    private static int IntOrZero(JsonElement element, string property) => element.TryGetProperty(property, out var value) ? value.GetInt32() : 0;

    /// <summary>Due an hour ago, so the card is a review now whatever its state.</summary>
    private async Task SeedWordCard(int wordId, FsrsState state, int intervalDays = 3)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var due = DateTime.UtcNow.AddHours(-1);
        userDb.FsrsCards.Add(new FsrsCard(TestUsers.UserA, wordId, 0, state: state, stability: intervalDays, difficulty: 5, due: due,
                                          lastReview: due.AddDays(-intervalDays)));
        await userDb.SaveChangesAsync();
    }

    private async Task SeedKanjiCard(string character, FsrsState state, int intervalDays = 3)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var due = DateTime.UtcNow.AddHours(-1);
        var card = FsrsCard.ForKanji(TestUsers.UserA, character, state, due: due, lastReview: due.AddDays(-intervalDays));
        card.Stability = intervalDays;
        card.Difficulty = 5;
        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().Invalidate(TestUsers.UserA);
    }

    [Fact]
    public async Task GateOff_ServesTheDeckInItsOwnOrder()
    {
        await SetSettings(ComponentGate.Off);
        await AddWordDeck("Words", DeckWords);

        (await NewWords()).Should().Equal(DeckWords);

        var summary = await Get("/api/srs/due-summary?mode=Words");
        summary.GetProperty("newCardsAvailable").GetInt32().Should().Be(3);
        summary.TryGetProperty("componentLockedWords", out _).Should().BeFalse();
        summary.TryGetProperty("newCardDeckIds", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Gate_GivesAHeldWordsPlaceToItsComponents()
    {
        await SetSettings(ComponentGate.Young);
        await AddWordDeck("Words", DeckWords);

        var cards = await NewWordCards();
        cards.Select(c => c.GetProperty("wordId").GetInt32()).Should().Equal(Zusho, Kan, KanaWord);
        cards[0].GetProperty("neededFor").GetString().Should().Be("図書館");
        cards[1].GetProperty("neededFor").GetString().Should().Be("図書館");
        cards[0].TryGetProperty("sourceDeckName", out var deckName).Should().BeTrue();
        deckName.ValueKind.Should().Be(JsonValueKind.Null);
        cards[2].GetProperty("neededFor").ValueKind.Should().Be(JsonValueKind.Null);

        var summary = await Get("/api/srs/due-summary?mode=Words");
        summary.GetProperty("componentLockedWords").GetInt32().Should().Be(2);
        summary.GetProperty("lockedBehindWords").GetInt32().Should().Be(2);
        summary.GetProperty("newCardsAvailable").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Gate_IgnoresARareComponentFarBehindItsCompoundAndKanaComponents()
    {
        await SetSettings(ComponentGate.Young);
        await AddWordDeck("Words", DeckWords);
        await SeedWordCard(Zusho, FsrsState.Review);

        (await NewWords()).Should().Equal(Kan, ShinZusho, KanaWord);
    }

    [Theory]
    [InlineData(1_000, 5_000, 20_000, true)]
    [InlineData(1_000, 20_000, 20_000, true)]
    [InlineData(1_000, 20_001, 20_000, false)]
    [InlineData(15_000, 30_000, 20_000, true)]
    [InlineData(15_000, 30_001, 20_000, false)]
    [InlineData(50_000, 40_000, 20_000, true)]
    [InlineData(0, 90_000, 20_000, true)]
    [InlineData(1_000, 0, 20_000, false)]
    [InlineData(1_000, 5_000, 3_000, false)]
    [InlineData(1_000, 90_000, 0, true)]
    [InlineData(1_000, 0, 0, false)]
    public void AComponentCounts_WhenUnderTheRankLimitOrWithinTwiceItsCompoundsRank(int compoundRank, int componentRank, int maxRank, bool counts)
        => WordComponentMap.Counts(compoundRank, componentRank, maxRank).Should().Be(counts);

    [Fact]
    public async Task RankLimit_FollowsTheUsersSetting()
    {
        await SetSettings(ComponentGate.Young, maxRank: 0);
        await AddWordDeck("Words", DeckWords);

        (await NewWords()).Should().Equal(Zusho, Kan, Shin, KanaWord);
    }

    [Fact]
    public async Task StudySettings_ClampTheRankLimitAndKeepItWhenAClientLeavesItOut()
    {
        await SetSettings(ComponentGate.Young);

        var saved = await Send(HttpMethod.Put, "/api/srs/study-settings", new { newCardsPerDay = 20, maxReviewsPerDay = 200, componentGateMaxRank = -5 });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await Get("/api/srs/study-settings")).GetProperty("componentGateMaxRank").GetInt32().Should().Be(0);

        (await Send(HttpMethod.Put, "/api/srs/study-settings", new { newCardsPerDay = 20, maxReviewsPerDay = 200 })).StatusCode.Should().Be(HttpStatusCode.OK);
        var settings = await Get("/api/srs/study-settings");
        settings.GetProperty("componentGateMaxRank").GetInt32().Should().Be(0);
        settings.GetProperty("componentGate").GetString().Should().Be("Young");
    }

    [Fact]
    public async Task Gate_HoldsWithoutAddingAnythingWhileTheComponentIsStillBeingLearned()
    {
        await SetSettings(ComponentGate.Young);
        await AddWordDeck("Words", DeckWords);
        await SeedWordCard(Zusho, FsrsState.Learning);
        await SeedWordCard(Kan, FsrsState.Learning);

        (await NewWords()).Should().Equal(KanaWord);
    }

    [Fact]
    public async Task MatureGate_WaitsForAThreeWeekInterval()
    {
        await SetSettings(ComponentGate.Mature);
        await AddWordDeck("Words", ShinZusho);
        await SeedWordCard(Zusho, FsrsState.Review, intervalDays: 3);

        (await NewWords()).Should().BeEmpty();

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            await userDb.FsrsCards.Where(c => c.WordId == Zusho).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastReview, DateTime.UtcNow.AddDays(-30)));
        }

        (await NewWords()).Should().Equal(ShinZusho);
    }

    [Theory]
    [InlineData(FsrsState.Mastered)]
    [InlineData(FsrsState.Blacklisted)]
    [InlineData(FsrsState.Suspended)]
    public async Task Gate_PassesAComponentTakenOutOfStudy(FsrsState state)
    {
        await SetSettings(ComponentGate.Mature);
        await AddWordDeck("Words", ShinZusho);
        await SeedWordCard(Zusho, state);

        (await NewWords()).Should().Equal(ShinZusho);
    }

    [Fact]
    public async Task Gate_PassesAComponentKnownThroughAWordSet()
    {
        await SetSettings(ComponentGate.Mature);
        await AddWordDeck("Words", ShinZusho);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var set = new WordSet { Name = "Component set", Slug = $"component-set-{Guid.NewGuid():N}" };
            db.WordSets.Add(set);
            await db.SaveChangesAsync();
            db.WordSetMembers.Add(new WordSetMember { SetId = set.SetId, WordId = Zusho, ReadingIndex = 0 });
            await db.SaveChangesAsync();

            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserWordSetStates.Add(new UserWordSetState { UserId = TestUsers.UserA, SetId = set.SetId, State = WordSetStateType.Mastered });
            await userDb.SaveChangesAsync();
        }

        (await NewWords()).Should().Equal(ShinZusho);
    }

    [Fact]
    public async Task Gate_OffersAComponentOnceAcrossRotatingDecks()
    {
        await SetSettings(ComponentGate.Young, gathering: StudyNewCardGathering.RoundRobin);
        await AddWordDeck("First", Toshokan);
        await AddWordDeck("Second", ShinZusho, KanaWord);

        (await NewWords()).Should().BeEquivalentTo([Zusho, Kan, KanaWord]);
    }

    [Fact]
    public async Task BothGates_TeachTheKanjiOfAComponentBeforeTheComponent()
    {
        await SetSettings(ComponentGate.Young, KanjiGate.Young);
        await AddWordDeck("Words", DeckWords);

        (await NewWords()).Should().Equal(KanaWord);
        (await NewKanji()).Should().Equal("図", "書", "館", "辛");

        await SeedKanjiCard("図", FsrsState.Review);
        await SeedKanjiCard("書", FsrsState.Review);

        (await NewWords()).Should().Equal(Zusho, KanaWord);
    }

    [Fact]
    public async Task StudyMoreCount_CountsComponentsInPlaceOfHeldWords()
    {
        await SetSettings(ComponentGate.Young);
        await AddWordDeck("Words", Toshokan, ShinZusho);

        (await Get("/api/srs/study-more-count?mode=extraNew&extraNewCards=10")).GetProperty("count").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task ComponentGateList_ShowsEachComponentWithTheWordsWaitingForIt()
    {
        await SetSettings(ComponentGate.Young);
        await AddWordDeck("Words", DeckWords);
        await SeedWordCard(Kan, FsrsState.Learning);

        var list = await Get("/api/srs/component-gate");
        list.GetProperty("gate").GetString().Should().Be("Young");
        list.GetProperty("lockedWords").GetInt32().Should().Be(2);
        list.GetProperty("totalComponents").GetInt32().Should().Be(2);

        var components = list.GetProperty("components").EnumerateArray().ToList();
        components.Select(c => c.GetProperty("text").GetString()).Should().Equal("図書", "館");
        components[0].GetProperty("state").GetString().Should().Be("new");
        components[0].GetProperty("wordCount").GetInt32().Should().Be(2);
        components[0].GetProperty("words").EnumerateArray().Select(w => w.GetString()).Should().Equal("図書館", "辛図書");
        components[1].GetProperty("state").GetString().Should().Be("learning");
    }

    [Theory]
    [InlineData(ToshokanKan, Toshokan)]
    [InlineData(Toshokan, ToshokanKan)]
    public async Task DueSummary_CountsAHeldWordThatIsAlsoAComponentLikeTheList(int first, int second)
    {
        await SetSettings(ComponentGate.Young);
        await AddWordDeck("Words", first, second);

        var list = await Get("/api/srs/component-gate");
        list.GetProperty("lockedWords").GetInt32().Should().Be(2);
        list.GetProperty("totalComponents").GetInt32().Should().Be(3);

        var summary = await Get("/api/srs/due-summary?mode=Words");
        summary.GetProperty("componentLockedWords").GetInt32().Should().Be(2);
        summary.GetProperty("lockedBehindWords").GetInt32().Should().Be(3);
    }

    [Theory]
    [InlineData(ToshokanKan, Toshokan)]
    [InlineData(Toshokan, ToshokanKan)]
    public async Task BothGates_KanjiListCountsTheComponentsOfAHeldWordThatIsAlsoAComponent(int first, int second)
    {
        await SetSettings(ComponentGate.Young, KanjiGate.Young);
        await AddWordDeck("Words", first, second);

        var list = await Get("/api/srs/kanji-gate");
        list.GetProperty("lockedWords").GetInt32().Should().Be(4);

        var summary = await Get("/api/srs/due-summary?mode=Words");
        summary.GetProperty("lockedWords").GetInt32().Should().Be(4);
    }

    [Fact]
    public async Task ComponentGateList_IsEmptyWhileTheGateIsOff()
    {
        await SetSettings(ComponentGate.Off);
        await AddWordDeck("Words", DeckWords);

        var list = await Get("/api/srs/component-gate");
        list.GetProperty("components").GetArrayLength().Should().Be(0);
        IntOrZero(list, "lockedWords").Should().Be(0);
    }

    [Fact]
    public async Task StudyDecksOnly_ReviewsAComponentOnlyUntilItReachesTheTier()
    {
        await SetSettings(ComponentGate.Young, reviewFrom: StudyReviewFrom.StudyDecksOnly);
        await AddWordDeck("Words", DeckWords);
        await SeedWordCard(Zusho, FsrsState.Learning);
        await SeedWordCard(Kan, FsrsState.Review);
        await SeedWordCard(Shin, FsrsState.Learning);

        (await WordReviews()).Should().Equal(Zusho);
        (await Get("/api/srs/due-summary?mode=Words")).GetProperty("reviewsDue").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task StudyDecksOnly_DropsAComponentOnceItsCompoundHasACard()
    {
        await SetSettings(ComponentGate.Young, reviewFrom: StudyReviewFrom.StudyDecksOnly);
        await AddWordDeck("Words", ShinZusho);
        await SeedWordCard(Zusho, FsrsState.Learning);
        await SeedWordCard(ShinZusho, FsrsState.Learning);

        (await WordReviews()).Should().Equal(ShinZusho);
    }

    [Fact]
    public async Task StudyDecksOnly_LeavesComponentsOutWhileTheGateIsOff()
    {
        await SetSettings(ComponentGate.Off, reviewFrom: StudyReviewFrom.StudyDecksOnly);
        await AddWordDeck("Words", DeckWords);
        await SeedWordCard(Zusho, FsrsState.Learning);

        (await WordReviews()).Should().BeEmpty();
    }

    [Fact]
    public async Task StudyDecksOnly_LimitsKanjiReviewsToTheKanjiDecks()
    {
        await SetSettings(ComponentGate.Off, reviewFrom: StudyReviewFrom.StudyDecksOnly);
        await AddKanjiListDeck("図");
        await SeedKanjiCard("図", FsrsState.Review);
        await SeedKanjiCard("辛", FsrsState.Review);

        (await KanjiReviews()).Should().Equal("図");
        (await Get("/api/srs/due-summary?mode=Kanji")).GetProperty("reviewsDue").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task AllTracked_ReviewsEveryKanjiCard()
    {
        await SetSettings(ComponentGate.Off);
        await AddKanjiListDeck("図");
        await SeedKanjiCard("図", FsrsState.Review);
        await SeedKanjiCard("辛", FsrsState.Review);

        (await KanjiReviews()).Should().BeEquivalentTo(["図", "辛"]);
    }

    [Fact]
    public async Task StudyDecksOnly_ReviewsAGateKanjiOnlyUntilItReachesTheTier()
    {
        await SetSettings(ComponentGate.Off, KanjiGate.Young, StudyReviewFrom.StudyDecksOnly);
        await AddWordDeck("Words", Zusho);
        await SeedKanjiCard("図", FsrsState.Learning);
        await SeedKanjiCard("書", FsrsState.Review);
        await SeedKanjiCard("館", FsrsState.Learning);

        (await KanjiReviews()).Should().Equal("図");
    }
}

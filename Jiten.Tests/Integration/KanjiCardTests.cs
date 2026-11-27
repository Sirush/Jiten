using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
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
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

/// <summary>Dictionary tables outlive ResetDatabaseAsync, so the kanji and word rows are seeded once per fixture.</summary>
public class KanjiCardTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    private readonly string _middayZone = TestZones.WithLocalHour(DateTime.UtcNow, 12);
    private DateTime TodayStart => FsrsSettingsHelper.LocalDayStartUtc(DateTime.UtcNow, _middayZone);

    private static readonly string[] Characters = ["鬯", "麤", "龠", "爨", "驫", "鱻", "龘", "靐", "齾", "鸞"];
    private const string ContentKanji = "林";
    private const string ComponentKanji = "木";
    private const int ContentWordId = 7_310_001;

    /// <summary>The only N1 kanji of the fixture, in this component order.</summary>
    private static readonly string[] DeckKanji = ["甲", "乙", "丙", "丁"];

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
        await userDb.UserStudyDecks.ExecuteDeleteAsync();
        await userDb.UserWordSetStates.ExecuteDeleteAsync();

        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        if (!await db.Kanjis.AnyAsync(k => k.Character == Characters[0]))
        {
            db.Kanjis.AddRange(Characters.Select(c => Kanji(c, "rare")));
            db.Kanjis.AddRange(Kanji(ContentKanji, "grove", grade: 1), Kanji(ComponentKanji, "tree"));
            db.Kanjis.AddRange(DeckKanji.Select((c, i) =>
            {
                var kanji = Kanji(c, "deck", grade: 8);
                kanji.ComponentOrder = i + 1;
                return kanji;
            }));
            db.KanjiComponents.AddRange(new KanjiComponent { KanjiCharacter = ContentKanji, NodeIndex = 0, Component = ComponentKanji, IsRadical = true },
                                        new KanjiComponent { KanjiCharacter = ContentKanji, NodeIndex = 1, Component = ComponentKanji });
            db.JMDictWords.Add(new JmDictWord { WordId = ContentWordId, PartsOfSpeech = ["noun"] });
            db.Definitions.Add(new JmDictDefinition { WordId = ContentWordId, SenseIndex = 0, EnglishMeanings = ["woods"], PartsOfSpeech = ["noun"] });
            db.WordForms.Add(new JmDictWordForm { WordId = ContentWordId, ReadingIndex = 0, Text = "林", RubyText = "林[はやし]", FormType = JmDictFormType.KanjiForm });
            db.WordFormFrequencies.Add(new JmDictWordFormFrequency { WordId = ContentWordId, ReadingIndex = 0, FrequencyRank = 900 });
            db.KanjiReadingWords.Add(new KanjiReadingWord { KanjiCharacter = ContentKanji, Reading = "はやし", WordId = ContentWordId, ReadingIndex = 0 });
            await db.SaveChangesAsync();
        }

        var knowledge = scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>();
        knowledge.InvalidateAnchorWords();
        knowledge.InvalidateAll(TestUsers.UserA);
    }

    public Task DisposeAsync()
    {
        Debounce.Enabled = false;
        return Task.CompletedTask;
    }

    private NoOpSrsDebounceService Debounce
        => (NoOpSrsDebounceService)factory.Services.GetRequiredService<ISrsDebounceService>();

    private static Kanji Kanji(string character, string meaning, short? grade = null) =>
        new()
        {
            Character = character, Meanings = [meaning], OnReadings = ["リン"], KunReadings = ["はやし"], StrokeCount = 8, Grade = grade,
            JlptLevel = TestKanji.JlptLevelOf(character)
        };

    private async Task SetSettings(int newPerDay = 20, int maxReviews = 200, int kanjiNewPerDay = 5, int kanjiMaxReviews = 100,
                                   StudyReviewSortOrder reviewSortOrder = StudyReviewSortOrder.RetrievabilityAscending)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserFsrsSettings.Add(new UserFsrsSettings
                                    {
                                        UserId = TestUsers.UserA,
                                        SettingsJson = JsonSerializer.Serialize(new StudySettingsDto
                                                                                {
                                                                                    NewCardsPerDay = newPerDay, MaxReviewsPerDay = maxReviews,
                                                                                    KanjiNewCardsPerDay = kanjiNewPerDay,
                                                                                    KanjiMaxReviewsPerDay = kanjiMaxReviews,
                                                                                    BatchSize = 100, Timezone = _middayZone,
                                                                                    ReviewSortOrder = reviewSortOrder
                                                                                })
                                    });
        await userDb.SaveChangesAsync();
    }

    /// <summary>A card reviewed yesterday and due now, so today's grade counts as a review rather than a new card.</summary>
    private async Task<long> SeedDue(FsrsCard card)
    {
        card.Stability = 5;
        card.Difficulty = 5;
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();
        userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Good, TodayStart.AddHours(-2)) { State = FsrsState.Review });
        await userDb.SaveChangesAsync();
        return card.CardId;
    }

    private Task<long> SeedDueKanji(string character)
        => SeedDue(FsrsCard.ForKanji(TestUsers.UserA, character, FsrsState.Review, due: DateTime.UtcNow.AddHours(-1),
                                     lastReview: TodayStart.AddHours(-2)));

    private Task<long> SeedDueWord(int wordId)
        => SeedDue(new FsrsCard(TestUsers.UserA, wordId, 0, state: FsrsState.Review, due: DateTime.UtcNow.AddHours(-1),
                                lastReview: TodayStart.AddHours(-2)));

    private async Task AddKanjiDeck()
    {
        var response = await Post("/api/srs/study-decks", new
                                                          {
                                                              deckType = (int)StudyDeckType.KanjiDynamic, name = "JLPT N1 kanji",
                                                              kanjiSource = (int)KanjiDeckSource.Jlpt,
                                                              kanjiRangeFrom = 1
                                                          });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private Task<HttpResponseMessage> Post(string path, object body)
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, path).WithUser(TestUsers.UserA).WithJsonContent(body));

    private Task<Dictionary<string, KanjiCardContentDto>> Content(params string[] characters) => Content(KanjiCardSections.All, characters);

    private async Task<Dictionary<string, KanjiCardContentDto>> Content(KanjiCardSections sections, params string[] characters)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, TestUsers.UserA)], "Test"))
        };
        return await scope.ServiceProvider.GetRequiredService<IKanjiCardContentService>().GetContent(characters, sections);
    }

    private async Task<JsonElement> Get(string path)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, path).WithUser(TestUsers.UserA));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task<HttpResponseMessage> ReviewKanji(string character, FsrsRating rating = FsrsRating.Good, string? clientRequestId = null)
        => Post("/api/srs/kanji/review", new { character, rating = (int)rating, clientRequestId });

    private async Task<FsrsCard?> KanjiCard(string character)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.KanjiCards.AsNoTracking().Include(c => c.ReviewLogs)
                           .FirstOrDefaultAsync(c => c.UserId == TestUsers.UserA && c.KanjiCharacter == character);
    }

    private async Task<UserReviewDaily?> Today()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.UserReviewDailies.AsNoTracking().SingleOrDefaultAsync(d => d.UserId == TestUsers.UserA);
    }

    private static (List<JsonElement> Words, List<JsonElement> Kanji) SplitBatch(JsonElement batch)
    {
        var cards = batch.GetProperty("cards").EnumerateArray().ToList();
        return (cards.Where(c => !c.TryGetProperty("cardType", out _)).ToList(),
                cards.Where(c => c.TryGetProperty("cardType", out var t) && t.GetInt32() == (int)CardType.Kanji).ToList());
    }

    [Fact]
    public async Task FirstReview_CreatesTheCard_RejectsADuplicate_AndUndoDeletesIt()
    {
        await SetSettings();
        (await KanjiCard(Characters[1])).Should().BeNull();
        Debounce.Enabled = true;

        var review = await ReviewKanji(Characters[1]);
        review.StatusCode.Should().Be(HttpStatusCode.OK, await review.Content.ReadAsStringAsync());
        var duplicate = await ReviewKanji(Characters[1]);
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await duplicate.Content.ReadAsStringAsync()).Should().Contain("this kanji");

        var card = await KanjiCard(Characters[1]);
        card!.State.Should().NotBe(FsrsState.New);
        card.Source.Should().Be(CardSource.Review);
        card.ReviewLogs.Should().ContainSingle().Which.State.Should().Be(FsrsState.Learning, "a first review is answered as a first learning step");

        var day = await Today();
        day!.ReviewCount.Should().Be(1);
        day.KanjiReviewCount.Should().Be(1);
        day.NewCardCount.Should().Be(1);

        var undo = await Post("/api/srs/kanji/undo-review", new { character = Characters[1] });
        undo.StatusCode.Should().Be(HttpStatusCode.OK);
        (await undo.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("cardDeleted").GetBoolean().Should().BeTrue();

        (await KanjiCard(Characters[1])).Should().BeNull("undoing the only review deletes the card it created");
        (await Today())!.ReviewCount.Should().Be(0);
        (await Today())!.KanjiReviewCount.Should().Be(0);

        (await Post("/api/srs/kanji/undo-review", new { character = Characters[1] })).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        Debounce.Enabled = false;
        (await Post("/api/srs/kanji/undo-review", new { character = Characters[1] })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await ReviewKanji("猫")).StatusCode.Should().Be(HttpStatusCode.NotFound, "only a dictionary kanji gets a card");
        (await ReviewKanji("ab")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Review_WithAClientRequestId_ReplaysTheStoredResult()
    {
        var id = Guid.NewGuid().ToString("N");

        (await ReviewKanji(Characters[2], FsrsRating.Good, id)).StatusCode.Should().Be(HttpStatusCode.OK);
        var resend = await ReviewKanji(Characters[2], FsrsRating.Good, id);

        resend.StatusCode.Should().Be(HttpStatusCode.OK);
        (await KanjiCard(Characters[2]))!.ReviewLogs.Should().ContainSingle();
    }

    [Fact]
    public async Task SetState_QuickActions_RoundTrip()
    {
        await SetSettings();
        (await ReviewKanji(Characters[3])).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Post("/api/srs/kanji/set-state", new { character = Characters[3], state = "suspend-add" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await KanjiCard(Characters[3]))!.State.Should().Be(FsrsState.Suspended);
        (await ReviewKanji(Characters[3])).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await Post("/api/srs/kanji/set-state", new { character = Characters[3], state = "suspend-remove" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await KanjiCard(Characters[3]))!.State.Should().BeOneOf(FsrsState.Learning, FsrsState.Review);

        var buried = await Post("/api/srs/kanji/set-state", new { character = Characters[3], state = "bury-add" });
        buried.StatusCode.Should().Be(HttpStatusCode.OK);
        (await KanjiCard(Characters[3]))!.Due.Should().BeAfter(TodayStart.AddDays(1));

        (await Post("/api/srs/kanji/set-state", new { character = Characters[3], state = "reset-schedule" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var reset = await KanjiCard(Characters[3]);
        reset!.State.Should().Be(FsrsState.Learning);
        reset.Stability.Should().BeNull();

        (await Post("/api/srs/kanji/set-state", new { character = Characters[4], state = "neverForget-add" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await KanjiCard(Characters[4]))!.State.Should().Be(FsrsState.Mastered);
        using (var scope = factory.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().GetKnownKanji(TestUsers.UserA))
                .Should().Contain(Characters[4]).And.NotContain(Characters[3]);

        (await Post("/api/srs/kanji/set-state", new { character = Characters[4], state = "neverForget-remove" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await KanjiCard(Characters[4])).Should().BeNull("releasing a kanji card without reviews deletes it, as for words");

        (await Post("/api/srs/kanji/set-state", new { character = "猫", state = "blacklist-add" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var history = await Get($"/api/srs/kanji/review-history/{Uri.EscapeDataString(Characters[3])}");
        history.GetProperty("reviews").GetArrayLength().Should().Be(1);
        history.GetProperty("card").GetProperty("state").GetInt32().Should().Be((int)FsrsState.Learning);

        (await Post("/api/srs/kanji/set-state", new { character = Characters[3], state = "forget-add" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await KanjiCard(Characters[3])).Should().BeNull();
        using (var scope = factory.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<UserDbContext>().KanjiCardArchives
                        .SingleAsync(a => a.UserId == TestUsers.UserA && a.KanjiCharacter == Characters[3]))
                .ReviewCount.Should().Be(1);
    }

    [Fact]
    public async Task State_MatchesTheReviewHistoryCard_WithoutTheReviews()
    {
        var path = Uri.EscapeDataString(Characters[8]);
        (await Get($"/api/srs/kanji/state/{path}")).GetProperty("card").ValueKind.Should().Be(JsonValueKind.Null);

        await SetSettings();
        (await ReviewKanji(Characters[8])).StatusCode.Should().Be(HttpStatusCode.OK);

        var state = await Get($"/api/srs/kanji/state/{path}");
        var history = await Get($"/api/srs/kanji/review-history/{path}");
        state.TryGetProperty("reviews", out _).Should().BeFalse();
        state.GetProperty("card").GetRawText().Should().Be(history.GetProperty("card").GetRawText());

        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/srs/kanji/state/ab").WithUser(TestUsers.UserA)))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task KanjiCard_HasTheContentAndTheUsersKnowledge()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.FsrsCards.Add(FsrsCard.ForKanji(TestUsers.UserA, ComponentKanji, FsrsState.Review, due: DateTime.UtcNow.AddDays(5),
                                                   lastReview: DateTime.UtcNow.AddDays(-1)));
            userDb.FsrsCards.Add(new FsrsCard(TestUsers.UserA, ContentWordId, 0, state: FsrsState.Review, stability: 5, difficulty: 5,
                                              due: DateTime.UtcNow.AddDays(5), lastReview: DateTime.UtcNow.AddDays(-1)));
            await userDb.SaveChangesAsync();
        }

        var content = await Content(ContentKanji, "猫");

        var kanji = content[ContentKanji];
        kanji.Meanings[0].Should().Be("grove");
        kanji.KunReadings[0].Should().Be("はやし");
        kanji.StrokeCount.Should().Be(8);
        kanji.Grade.Should().Be(1);
        kanji.JlptLevel.Should().Be(2);
        var component = kanji.Components.Should().ContainSingle().Subject;
        component.Character.Should().Be(ComponentKanji);
        component.Known.Should().BeTrue();
        var reading = kanji.KnownWords.Should().ContainSingle().Subject;
        reading.Reading.Should().Be("はやし");
        var word = reading.Words.Should().ContainSingle().Subject;
        word.WordId.Should().Be(ContentWordId);
        word.MainDefinition.Should().Be("woods");
        (await Get($"/api/srs/kanji/state/{Uri.EscapeDataString(ContentKanji)}")).GetProperty("card").ValueKind.Should().Be(JsonValueKind.Null);

        content.Should().NotContainKey("猫", "a character missing from the kanji dictionary has no content");
    }

    [Fact]
    public async Task KanjiCard_WithoutAKnownWord_HasTheAnchorWord_AndAWordSetCountsAsKnown()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.KanjiAnchorWords.Add(new KanjiAnchorWord { KanjiCharacter = ContentKanji, WordId = ContentWordId, ReadingIndex = 0 });
            await db.SaveChangesAsync();
        }

        var kanji = (await Content(ContentKanji))[ContentKanji];
        kanji.KnownWords.Should().BeEmpty();
        kanji.CommonWords.Select(w => w.WordId).Should().Equal(ContentWordId);
        kanji.CommonWords[0].MainDefinition.Should().Be("woods");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var set = new WordSet { Slug = "kanji-card-set", Name = "Set", WordCount = 1 };
            db.WordSets.Add(set);
            await db.SaveChangesAsync();
            db.WordSetMembers.Add(new WordSetMember { SetId = set.SetId, WordId = ContentWordId, ReadingIndex = 0, Position = 0 });
            await db.SaveChangesAsync();
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserWordSetStates.Add(new UserWordSetState { UserId = TestUsers.UserA, SetId = set.SetId, State = WordSetStateType.Mastered });
            await userDb.SaveChangesAsync();
        }

        kanji = (await Content(ContentKanji))[ContentKanji];
        kanji.KnownWords[0].Words[0].WordId.Should().Be(ContentWordId);
        kanji.CommonWords.Should().BeEmpty("a learned word is listed as known only");
    }

    [Fact]
    public async Task KanjiCard_KnownWords_IncludeAFormCoveredByALearnedForm()
    {
        const string kanjiCharacter = "深";
        const int baseWordId = 7_310_011;
        const int derivedWordId = 7_310_012;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            if (!await db.Kanjis.AnyAsync(k => k.Character == kanjiCharacter))
            {
                db.Kanjis.Add(Kanji(kanjiCharacter, "deep"));
                foreach (var (wordId, text, ruby, rank) in new[] { (baseWordId, "深い", "深[ふか]い", 300), (derivedWordId, "深さ", "深[ふか]さ", 2000) })
                {
                    db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["noun"] });
                    db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = [text], PartsOfSpeech = ["noun"] });
                    db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 0, Text = text, RubyText = ruby, FormType = JmDictFormType.KanjiForm });
                    db.WordFormFrequencies.Add(new JmDictWordFormFrequency { WordId = wordId, ReadingIndex = 0, FrequencyRank = rank });
                    db.KanjiReadingWords.Add(new KanjiReadingWord { KanjiCharacter = kanjiCharacter, Reading = "ふか", WordId = wordId, ReadingIndex = 0 });
                }

                db.WordDerivations.Add(new JmDictWordDerivation
                                       {
                                           BaseWordId = baseWordId, BaseReadingIndex = 0, DerivedWordId = derivedWordId, DerivedReadingIndex = 0,
                                           Category = DerivationCategory.SaNominal, Direction = DerivationDirection.Bidirectional,
                                           Source = DerivationSource.RuleGenerated
                                       });
                await db.SaveChangesAsync();
            }

            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserFsrsSettings.Add(new UserFsrsSettings
                                        {
                                            UserId = TestUsers.UserA,
                                            SettingsJson = JsonSerializer.Serialize(new StudySettingsDto { DerivationalRedundancyCategories = ["sa_i_adj"] })
                                        });
            userDb.FsrsCards.Add(new FsrsCard(TestUsers.UserA, baseWordId, 0, state: FsrsState.Review, stability: 5, difficulty: 5,
                                              due: DateTime.UtcNow.AddDays(5), lastReview: DateTime.UtcNow.AddDays(-1)));
            await userDb.SaveChangesAsync();

            scope.ServiceProvider.GetRequiredService<IDerivationLinkCache>().Reload();
            DerivationSettingsHelper.Invalidate(scope.ServiceProvider.GetRequiredService<IMemoryCache>(), TestUsers.UserA);
        }

        var kanji = (await Content(kanjiCharacter))[kanjiCharacter];

        var reading = kanji.KnownWords.Should().ContainSingle().Subject;
        reading.TotalWords.Should().Be(2);
        reading.Words.Select(w => w.WordId)
               .Should().Equal(new[] { baseWordId, derivedWordId }, "a form covered by a learned form counts as learned, in frequency order");
    }

    [Fact]
    public async Task KanjiCard_KnownWords_ComeFromCardsWordSetsAndDerivations_AmongUnknownWords()
    {
        const string kanjiCharacter = "森";
        const int byCard = 7_310_021, bySet = 7_310_022, byDerivation = 7_310_023, newCard = 7_310_024, unknown = 7_310_025;
        const int otherReading = 7_310_026, unranked = 7_310_027, fourthCard = 7_310_028, fifthCard = 7_310_029, unrankedCard = 7_310_030;
        const string setSlug = "kanji-card-mixed-set";

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            if (!await db.Kanjis.AnyAsync(k => k.Character == kanjiCharacter))
            {
                db.Kanjis.Add(Kanji(kanjiCharacter, "forest"));
                foreach (var (wordId, reading, rank) in new[]
                         {
                             (byCard, "しん", 500), (bySet, "しん", 900), (byDerivation, "しん", 1200), (newCard, "しん", 100), (unknown, "しん", 50),
                             (otherReading, "もり", 30), (unranked, "しん", 0), (fourthCard, "しん", 1500), (fifthCard, "しん", 1600),
                             (unrankedCard, "しん", 0)
                         })
                {
                    var text = $"森{wordId % 100}";
                    db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["noun"] });
                    db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = [text], PartsOfSpeech = ["noun"] });
                    db.WordForms.Add(new JmDictWordForm
                                     {
                                         WordId = wordId, ReadingIndex = 0, Text = text, RubyText = $"森[{reading}]{wordId % 100}", FormType = JmDictFormType.KanjiForm
                                     });
                    if (rank > 0)
                        db.WordFormFrequencies.Add(new JmDictWordFormFrequency { WordId = wordId, ReadingIndex = 0, FrequencyRank = rank });
                    db.KanjiReadingWords.Add(new KanjiReadingWord { KanjiCharacter = kanjiCharacter, Reading = reading, WordId = wordId, ReadingIndex = 0 });
                }

                db.WordDerivations.Add(new JmDictWordDerivation
                                       {
                                           BaseWordId = byCard, BaseReadingIndex = 0, DerivedWordId = byDerivation, DerivedReadingIndex = 0,
                                           Category = DerivationCategory.SaNominal, Direction = DerivationDirection.Bidirectional,
                                           Source = DerivationSource.RuleGenerated
                                       });
                var set = new WordSet { Slug = setSlug, Name = "Mixed", WordCount = 1 };
                db.WordSets.Add(set);
                await db.SaveChangesAsync();
                db.WordSetMembers.Add(new WordSetMember { SetId = set.SetId, WordId = bySet, ReadingIndex = 0, Position = 0 });
                await db.SaveChangesAsync();
            }

            var setId = await db.WordSets.Where(s => s.Slug == setSlug).Select(s => s.SetId).SingleAsync();
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserWordSetStates.Add(new UserWordSetState { UserId = TestUsers.UserA, SetId = setId, State = WordSetStateType.Mastered });
            userDb.UserFsrsSettings.Add(new UserFsrsSettings
                                        {
                                            UserId = TestUsers.UserA,
                                            SettingsJson = JsonSerializer.Serialize(new StudySettingsDto { DerivationalRedundancyCategories = ["sa_i_adj"] })
                                        });
            foreach (var wordId in new[] { byCard, otherReading, fourthCard, fifthCard, unrankedCard })
                userDb.FsrsCards.Add(new FsrsCard(TestUsers.UserA, wordId, 0, state: FsrsState.Review, stability: 5, difficulty: 5,
                                                  due: DateTime.UtcNow.AddDays(5), lastReview: DateTime.UtcNow.AddDays(-1)));
            userDb.FsrsCards.Add(new FsrsCard(TestUsers.UserA, newCard, 0, state: FsrsState.New, due: DateTime.UtcNow));
            await userDb.SaveChangesAsync();

            scope.ServiceProvider.GetRequiredService<IDerivationLinkCache>().Reload();
            DerivationSettingsHelper.Invalidate(scope.ServiceProvider.GetRequiredService<IMemoryCache>(), TestUsers.UserA);
        }

        var kanji = (await Content(kanjiCharacter))[kanjiCharacter];

        kanji.KnownWords.Select(r => (r.Reading, r.TotalWords)).Should().Equal(("しん", 6), ("もり", 1));
        kanji.KnownWords[0].Words.Select(w => w.WordId)
             .Should().Equal(new[] { byCard, bySet, byDerivation, fourthCard, fifthCard },
                             "a card, a word set and a derivation cover all count, in frequency order with unranked last, five per reading");
        kanji.KnownWords[1].Words.Select(w => w.WordId).Should().Equal(otherReading);
        kanji.CommonWords.Select(w => w.WordId).Should().Equal(new[] { unknown, newCard }, "the ranked words not learned yet, most frequent first");
    }

    [Fact]
    public async Task KanjiCardContent_LeavesOutSectionsTheCallerSkips()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.FsrsCards.Add(new FsrsCard(TestUsers.UserA, ContentWordId, 0, state: FsrsState.Review, stability: 5, difficulty: 5,
                                              due: DateTime.UtcNow.AddDays(5), lastReview: DateTime.UtcNow.AddDays(-1)));
            await userDb.SaveChangesAsync();
        }

        var bare = (await Content(KanjiCardSections.None, ContentKanji))[ContentKanji];

        bare.Meanings.Should().Equal("grove");
        bare.Components.Should().BeEmpty();
        bare.NestedRadical.Should().BeNull();
        bare.KnownWords.Should().BeEmpty();
        bare.CommonWords.Should().BeEmpty();

        KanjiCardContentService.SectionsFor(new KanjiCardLayoutDto { ShowComponents = false })
                               .Should().Be(KanjiCardSections.KnownWords);
        KanjiCardContentService.SectionsFor(null).Should().Be(KanjiCardSections.All);

        var full = (await Content(ContentKanji))[ContentKanji];
        full.Components.Should().HaveCount(1);
        full.KnownWords.Should().HaveCount(1);
    }

    [Fact]
    public async Task KanjiMode_ServesOnlyKanji_UnderTheKanjiLimits()
    {
        await SetSettings(newPerDay: 20, maxReviews: 200, kanjiNewPerDay: 2, kanjiMaxReviews: 3);
        await AddKanjiDeck();
        foreach (var character in Characters[4..9])
            await SeedDueKanji(character);
        await SeedDueWord(7_320_001);
        await SeedDueWord(7_320_002);

        var batch = await Get("/api/srs/study-batch?mode=Kanji&limit=100");
        var (words, kanji) = SplitBatch(batch);

        words.Should().BeEmpty();
        kanji.Count(c => !c.GetProperty("isNewCard").GetBoolean()).Should().Be(3);
        var fresh = kanji.Where(c => c.GetProperty("isNewCard").GetBoolean()).ToList();
        fresh.Select(c => c.GetProperty("character").GetString()).Should().Equal(DeckKanji[0], DeckKanji[1]);
        fresh.Should().OnlyContain(c => c.GetProperty("cardId").GetInt64() == 0 && c.GetProperty("sourceDeckName").GetString() == "JLPT N1 kanji");
        kanji.Select(c => c.GetProperty("kanji").GetProperty("meanings").GetArrayLength()).Should().OnlyContain(n => n == 1);
        kanji.Select(c => c.GetProperty("intervalPreview").ValueKind).Should().OnlyContain(k => k == JsonValueKind.Object);
        batch.GetProperty("newCardsRemaining").GetInt32().Should().Be(2);
        batch.GetProperty("reviewsRemaining").GetInt32().Should().Be(2);
        (await KanjiCard(DeckKanji[0])).Should().BeNull("serving a new kanji creates no card");

        var wordBatch = await Get("/api/srs/study-batch?mode=Words&limit=100");
        var (wordItems, kanjiItems) = SplitBatch(wordBatch);
        kanjiItems.Should().BeEmpty();
        wordItems.Select(c => c.GetProperty("wordId").GetInt32()).Should().BeEquivalentTo([7_320_001, 7_320_002]);
        wordBatch.GetProperty("cards").EnumerateArray().Select(c => c.TryGetProperty("character", out var _)).Should().OnlyContain(has => !has);
    }

    [Fact]
    public async Task InterleavedMode_FillsEachTypeUnderItsOwnLimits()
    {
        await SetSettings(newPerDay: 20, maxReviews: 1, kanjiNewPerDay: 1, kanjiMaxReviews: 2);
        await AddKanjiDeck();
        foreach (var character in Characters[4..7])
            await SeedDueKanji(character);
        await SeedDueWord(7_330_001);
        await SeedDueWord(7_330_002);

        var batch = await Get("/api/srs/study-batch?mode=Interleaved&limit=100");
        var (words, kanji) = SplitBatch(batch);

        words.Should().ContainSingle();
        kanji.Count(c => !c.GetProperty("isNewCard").GetBoolean()).Should().Be(2);
        kanji.Count(c => c.GetProperty("isNewCard").GetBoolean()).Should().Be(1);
        batch.GetProperty("reviewsRemaining").GetInt32().Should().Be(2, "one word and one kanji review are left over");
    }

    [Fact]
    public async Task ReviewBudgets_ArePerType_InTheDueSummaryAndTheBatch()
    {
        await SetSettings(newPerDay: 20, maxReviews: 3, kanjiNewPerDay: 5, kanjiMaxReviews: 3);
        foreach (var character in Characters[4..8])
            await SeedDueKanji(character);
        foreach (var wordId in new[] { 7_340_001, 7_340_002, 7_340_003, 7_340_004 })
            await SeedDueWord(wordId);

        (await ReviewKanji(Characters[4])).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReviewKanji(Characters[5])).StatusCode.Should().Be(HttpStatusCode.OK);

        var wordSummary = await Get("/api/srs/due-summary?mode=Words");
        wordSummary.GetProperty("reviewsToday").GetInt32().Should().Be(0);
        wordSummary.GetProperty("reviewBudgetLeft").GetInt32().Should().Be(3);
        wordSummary.GetProperty("reviewsDue").GetInt32().Should().Be(4);

        var kanjiSummary = await Get("/api/srs/due-summary?mode=Kanji");
        kanjiSummary.GetProperty("reviewsToday").GetInt32().Should().Be(2);
        kanjiSummary.GetProperty("reviewBudgetLeft").GetInt32().Should().Be(1);
        kanjiSummary.GetProperty("reviewsDue").GetInt32().Should().Be(2);

        var (words, kanji) = SplitBatch(await Get("/api/srs/study-batch?mode=Interleaved&limit=100"));
        words.Should().HaveCount(3);
        kanji.Should().ContainSingle();

        var review = await Post("/api/srs/review", new { wordId = 7_340_001, readingIndex = 0, rating = (int)FsrsRating.Good });
        review.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Get("/api/srs/due-summary?mode=Kanji")).GetProperty("reviewsToday").GetInt32().Should().Be(2);
        (await Get("/api/srs/due-summary?mode=Words")).GetProperty("reviewsToday").GetInt32().Should().Be(1);

        await AddKanjiDeck();
        var newSummary = await Get("/api/srs/due-summary?mode=Kanji");
        newSummary.GetProperty("newCardsAvailable").GetInt32().Should().Be(4);
        (await Get("/api/srs/due-summary?mode=Words")).GetProperty("newCardsAvailable").GetInt32().Should().Be(0);
        (await Get("/api/srs/study-more-count?mode=extraNew&cardType=Kanji")).GetProperty("count").GetInt32().Should().Be(4);
        (await Get("/api/srs/study-more-count?mode=extraNew&cardType=Kanji&extraNewCards=3")).GetProperty("count").GetInt32().Should().Be(3);

        (await ReviewKanji(DeckKanji[0])).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Get("/api/srs/due-summary?mode=Kanji")).GetProperty("newCardsAvailable").GetInt32()
            .Should().Be(3, "the reviewed kanji is now a card and its first review used one of today's new kanji");
    }

    [Fact]
    public async Task KanjiReviews_CountTowardTheStreakAndTheHeatmap()
    {
        await SetSettings();
        (await ReviewKanji(Characters[0])).StatusCode.Should().Be(HttpStatusCode.OK);

        var streak = await Get("/api/srs/deck-streak");
        streak.GetProperty("currentStreak").GetInt32().Should().Be(1);
        streak.GetProperty("recentDays").EnumerateArray().Last().GetProperty("count").GetInt32().Should().Be(1);
        (await Get("/api/srs/session-streak")).GetProperty("currentStreak").GetInt32().Should().Be(1);

        await factory.ConfigureProfileAsync(TestUsers.UserA, isPublic: true);
        string username;
        using (var scope = factory.Services.CreateScope())
            username = (await scope.ServiceProvider.GetRequiredService<UserDbContext>().Users.FirstAsync(u => u.Id == TestUsers.UserA)).UserName!;
        var heatmap = await Get($"/api/user/profile/{username}/study-heatmap?rolling=true");
        heatmap.GetProperty("totalReviews").GetInt32().Should().Be(1);
        heatmap.GetProperty("currentStreak").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task ForecastCardStatsAndRecentReviews_AreSplitByType()
    {
        await SetSettings();
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var kanjiCard = FsrsCard.ForKanji(TestUsers.UserA, Characters[6], FsrsState.Review, due: DateTime.UtcNow.AddDays(2),
                                              lastReview: DateTime.UtcNow.AddDays(-1));
            kanjiCard.Stability = 3;
            kanjiCard.Difficulty = 5;
            kanjiCard.Lapses = 9;
            userDb.FsrsCards.Add(kanjiCard);
            userDb.FsrsCards.Add(new FsrsCard(TestUsers.UserA, 7_350_001, 0, state: FsrsState.Review, stability: 3, difficulty: 5,
                                              due: DateTime.UtcNow.AddDays(3), lastReview: DateTime.UtcNow.AddDays(-1)));
            await userDb.SaveChangesAsync();
        }
        await SeedDueKanji(Characters[7]);
        (await ReviewKanji(Characters[7])).StatusCode.Should().Be(HttpStatusCode.OK);

        var kanjiForecast = (await Get("/api/srs/review-forecast-30d?cardType=Kanji")).GetProperty("days").EnumerateArray()
                                                                                       .Sum(d => d.GetProperty("count").GetInt32());
        var wordForecast = (await Get("/api/srs/review-forecast-30d")).GetProperty("days").EnumerateArray()
                                                                      .Sum(d => d.GetProperty("count").GetInt32());
        kanjiForecast.Should().Be(2);
        wordForecast.Should().Be(1);

        var kanjiStats = await Get("/api/srs/card-stats?cardType=Kanji");
        kanjiStats.GetProperty("stateCounts").GetProperty("total").GetInt32().Should().Be(2);
        kanjiStats.GetProperty("leeches").GetProperty("top")[0].GetProperty("character").GetString().Should().Be(Characters[6]);
        (await Get("/api/srs/card-stats")).GetProperty("stateCounts").GetProperty("total").GetInt32().Should().Be(1);

        var curve = await Get("/api/srs/workload-curve?cardType=Kanji");
        curve.GetProperty("total").GetInt32().Should().Be(2);

        var recent = await Get("/api/srs/review-history?cardType=Kanji");
        recent.GetProperty("data")[0].GetProperty("character").GetString().Should().Be(Characters[7]);
        (await Get("/api/srs/review-history")).GetProperty("data").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task ForecastMode_IsTheMergeOfThePerTypeForecasts()
    {
        await SetSettings();
        var now = DateTime.UtcNow;
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.FsrsCards.AddRange(
                FsrsCard.ForKanji(TestUsers.UserA, Characters[0], FsrsState.Review, due: now.AddDays(10), lastReview: now.AddDays(-1)),
                FsrsCard.ForKanji(TestUsers.UserA, Characters[1], FsrsState.Review, due: now.AddDays(3), lastReview: now.AddDays(-1)),
                new FsrsCard(TestUsers.UserA, 7_360_001, 0, state: FsrsState.Review, stability: 3, difficulty: 5, due: now.AddHours(5),
                             lastReview: now.AddDays(-1)),
                new FsrsCard(TestUsers.UserA, 7_360_002, 0, state: FsrsState.Review, stability: 3, difficulty: 5, due: now.AddDays(20),
                             lastReview: now.AddDays(-1)));
            await userDb.SaveChangesAsync();
        }

        var words = await Get("/api/srs/review-forecast");
        var kanji = await Get("/api/srs/review-forecast?cardType=Kanji");
        var interleaved = await Get("/api/srs/review-forecast?mode=Interleaved");
        foreach (var bucket in new[] { "dueWithinHour", "dueToday", "dueTomorrow" })
            interleaved.GetProperty(bucket).GetInt32().Should().Be(words.GetProperty(bucket).GetInt32() + kanji.GetProperty(bucket).GetInt32(), bucket);
        var nextReviews = new[] { words, kanji }.Select(f => f.GetProperty("nextReviewAt"))
                                                .Where(d => d.ValueKind != JsonValueKind.Null)
                                                .Select(d => d.GetDateTime())
                                                .ToList();
        nextReviews.Should().NotBeEmpty();
        interleaved.GetProperty("nextReviewAt").GetDateTime().Should().Be(nextReviews.Min());
        interleaved.GetProperty("dayBoundaryScheduling").GetBoolean().Should().Be(words.GetProperty("dayBoundaryScheduling").GetBoolean());
        (await Get("/api/srs/review-forecast?mode=Words")).GetRawText().Should().Be(words.GetRawText());
        (await Get("/api/srs/review-forecast?mode=Kanji")).GetRawText().Should().Be(kanji.GetRawText());

        var wordDays = (await Get("/api/srs/review-forecast-30d")).GetProperty("days").EnumerateArray().ToList();
        var kanjiDays = (await Get("/api/srs/review-forecast-30d?cardType=Kanji")).GetProperty("days").EnumerateArray().ToList();
        var mergedDays = (await Get("/api/srs/review-forecast-30d?mode=Interleaved")).GetProperty("days").EnumerateArray().ToList();
        mergedDays.Should().HaveCount(wordDays.Count);
        for (var i = 0; i < wordDays.Count; i++)
        {
            var kanjiCount = kanjiDays[i].GetProperty("count").GetInt32();
            mergedDays[i].GetProperty("date").GetString().Should().Be(wordDays[i].GetProperty("date").GetString());
            mergedDays[i].GetProperty("count").GetInt32().Should().Be(wordDays[i].GetProperty("count").GetInt32() + kanjiCount);
            mergedDays[i].GetProperty("kanjiCount").GetInt32().Should().Be(kanjiCount);
        }
        mergedDays.Sum(d => d.GetProperty("kanjiCount").GetInt32()).Should().Be(2);
        mergedDays.Sum(d => d.GetProperty("count").GetInt32()).Should().Be(4);

        var wordModeDays = (await Get("/api/srs/review-forecast-30d?mode=Words")).GetProperty("days").EnumerateArray().ToList();
        wordModeDays.Select(d => d.GetProperty("count").GetInt32()).Should().Equal(wordDays.Select(d => d.GetProperty("count").GetInt32()));
        wordModeDays.Should().OnlyContain(d => d.GetProperty("kanjiCount").GetInt32() == 0);

        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/srs/review-forecast?mode=9").WithUser(TestUsers.UserA)))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CardStatsDueCount_CountsActiveCardsDueBeforeTheEndOfTheLocalDay()
    {
        await SetSettings();
        var tomorrowStart = TodayStart.AddDays(1);
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.FsrsCards.AddRange(
                FsrsCard.ForKanji(TestUsers.UserA, Characters[0], FsrsState.Review, due: DateTime.UtcNow.AddDays(-2)),
                FsrsCard.ForKanji(TestUsers.UserA, Characters[1], FsrsState.Learning, due: tomorrowStart.AddMinutes(-1)),
                FsrsCard.ForKanji(TestUsers.UserA, Characters[2], FsrsState.Relearning, due: tomorrowStart),
                FsrsCard.ForKanji(TestUsers.UserA, Characters[3], FsrsState.Suspended, due: DateTime.UtcNow.AddDays(-1)),
                FsrsCard.ForKanji(TestUsers.UserA, Characters[4], FsrsState.Mastered, due: DateTime.UtcNow.AddDays(-1)),
                new FsrsCard(TestUsers.UserA, 7_350_002, 0, state: FsrsState.Review, due: DateTime.UtcNow.AddHours(-1)));
            await userDb.SaveChangesAsync();
        }

        (await Get("/api/srs/card-stats?cardType=Kanji")).GetProperty("dueCount").GetInt32().Should().Be(2);
        (await Get("/api/srs/card-stats")).GetProperty("dueCount").GetInt32().Should().Be(1);
    }

    private static readonly string[] PinnedRequests =
    [
        "study-batch?mode=Words&limit=100",
        "study-batch?mode=Kanji&limit=100",
        "study-batch?mode=Interleaved&limit=100",
        "study-batch?mode=Interleaved&limit=5",
        "study-batch?mode=Interleaved&limit=100&extraReviews=10&extraNewCards=1",
        "study-batch?mode=Words&limit=100&mistakeDays=3",
        "study-batch?mode=Kanji&limit=100&mistakeDays=3",
        "study-batch?mode=Interleaved&limit=100&mistakeDays=3",
        "study-batch?mode=Words&limit=100&aheadMinutes=4320",
        "study-batch?mode=Kanji&limit=100&aheadMinutes=4320",
        "study-batch?mode=Interleaved&limit=100&aheadMinutes=4320",
    ];

    private static readonly string[] PinnedCounts =
    [
        "due-summary?mode=Words",
        "due-summary?mode=Kanji",
        "due-summary?mode=Interleaved",
        "study-more-count?mode=extraNew&cardType=Word",
        "study-more-count?mode=extraNew&cardType=Kanji",
        "study-more-count?mode=extraNew&cardType=Kanji&extraNewCards=1",
        "study-more-count?mode=extraReview&cardType=Word&extraReviews=10",
        "study-more-count?mode=extraReview&cardType=Kanji&extraReviews=10",
        "study-more-count?mode=ahead&cardType=Word&aheadMinutes=4320",
        "study-more-count?mode=ahead&cardType=Kanji&aheadMinutes=4320",
        "study-more-count?mode=mistakes&cardType=Word&mistakeDays=3",
        "study-more-count?mode=mistakes&cardType=Kanji&mistakeDays=3",
    ];

    /// <summary>One card of each shape the due, budget, mistakes and ahead rules tell apart, as a word card and as a kanji card.</summary>
    private async Task SeedMixedCards()
    {
        var now = DateTime.UtcNow;
        var shapes = new (FsrsState State, double Stability, double Difficulty, TimeSpan SinceReview, TimeSpan Due)[]
        {
            (FsrsState.Review, 2, 7, TimeSpan.FromDays(6), TimeSpan.FromDays(-4)),
            (FsrsState.Review, 20, 3, TimeSpan.FromDays(21), TimeSpan.FromHours(-1)),
            (FsrsState.Learning, 1, 5, TimeSpan.FromHours(1), TimeSpan.FromMinutes(5)),
            (FsrsState.Review, 10, 6, TimeSpan.FromDays(8), TimeSpan.FromDays(2)),
            (FsrsState.Review, 15, 4, TimeSpan.FromDays(1), TimeSpan.FromDays(3)),
            (FsrsState.Relearning, 3, 8, TimeSpan.FromHours(3), TimeSpan.FromMinutes(-10)),
            (FsrsState.Suspended, 4, 5, TimeSpan.FromDays(9), TimeSpan.FromDays(-1)),
            (FsrsState.Review, 30, 2, TimeSpan.FromDays(40), TimeSpan.FromDays(-2)),
            (FsrsState.Review, 12, 5, TimeSpan.FromHours(2), TimeSpan.FromDays(10)),
        };

        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var cards = new List<FsrsCard>();
        for (var i = 0; i < shapes.Length; i++)
        {
            var (state, stability, difficulty, sinceReview, due) = shapes[i];
            foreach (var card in new[]
                     {
                         new FsrsCard(TestUsers.UserA, 7_360_001 + i, 0, state: state, due: now + due, lastReview: now - sinceReview),
                         FsrsCard.ForKanji(TestUsers.UserA, Characters[i], state, due: now + due, lastReview: now - sinceReview)
                     })
            {
                card.Stability = stability;
                card.Difficulty = difficulty;
                cards.Add(card);
            }
        }

        userDb.FsrsCards.AddRange(cards);
        await userDb.SaveChangesAsync();

        foreach (var card in cards)
        {
            var index = card.CardType == CardType.Kanji ? Array.IndexOf(Characters, card.KanjiCharacter) : card.WordId!.Value - 7_360_001;
            userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Good, card.LastReview!.Value) { State = FsrsState.Review });
            if (index is 3 or 4)
                userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Again, now.AddDays(-2)) { State = FsrsState.Review });
            if (index == 8)
                userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Good, TodayStart.AddHours(-3)) { State = FsrsState.Review });
        }

        await userDb.SaveChangesAsync();
    }

    private static string DescribeBatch(JsonElement batch)
    {
        var items = batch.GetProperty("cards").EnumerateArray().Select(c =>
        {
            var isNew = c.GetProperty("isNewCard").GetBoolean() ? "+" : "";
            if (!c.TryGetProperty("character", out var character))
                return c.GetProperty("wordId").GetInt32() == ContentWordId ? $"{isNew}c" : $"{isNew}w{c.GetProperty("wordId").GetInt32() - 7_360_001}";
            var text = character.GetString()!;
            var index = Array.IndexOf(Characters, text);
            return index >= 0 ? $"{isNew}k{index}" : $"{isNew}d{Array.IndexOf(DeckKanji, text)}";
        });
        return $"{batch.GetProperty("reviewsRemaining").GetInt32()}/{batch.GetProperty("newCardsRemaining").GetInt32()}/"
               + $"{batch.GetProperty("newCardsToday").GetInt32()}/{batch.GetProperty("reviewsToday").GetInt32()} {string.Join(",", items)}";
    }

    private static string DescribeCount(JsonElement result)
        => result.TryGetProperty("count", out var count)
            ? count.GetInt32().ToString()
            : $"{result.GetProperty("reviewsDue").GetInt32()}/{result.GetProperty("newCardsAvailable").GetInt32()}/"
              + $"{result.GetProperty("reviewsToday").GetInt32()}/{result.GetProperty("newCardsToday").GetInt32()}/"
              + $"{result.GetProperty("reviewBudgetLeft").GetInt32()}/{(result.GetProperty("nextReviewAt").ValueKind == JsonValueKind.Null ? "-" : "t")}";

    [Theory]
    [InlineData(StudyReviewSortOrder.RetrievabilityAscending)]
    [InlineData(StudyReviewSortOrder.DifficultyDescending)]
    [InlineData(StudyReviewSortOrder.RetrievabilityDescending)]
    public async Task WordAndKanjiPipelines_ServePinnedOrderAndCounts(StudyReviewSortOrder sortOrder)
    {
        await SetSettings(newPerDay: 20, maxReviews: 4, kanjiNewPerDay: 4, kanjiMaxReviews: 3, reviewSortOrder: sortOrder);
        await AddKanjiDeck();
        var wordDeck = await Post("/api/srs/study-decks", new { deckType = (int)StudyDeckType.StaticWordList, name = "Words" });
        var wordDeckId = (await wordDeck.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userStudyDeckId").GetInt32();
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserStudyDeckWords.Add(new UserStudyDeckWord { UserStudyDeckId = wordDeckId, WordId = ContentWordId, ReadingIndex = 0 });
            await userDb.SaveChangesAsync();
        }
        await SeedMixedCards();

        var actual = new List<string>();
        foreach (var request in PinnedRequests)
            actual.Add($"{request} => {DescribeBatch(await Get($"/api/srs/{request}"))}");
        foreach (var request in PinnedCounts)
            actual.Add($"{request} => {DescribeCount(await Get($"/api/srs/{request}"))}");

        actual.Should().Equal(PinnedOutcomes[sortOrder]);
    }

    private static readonly Dictionary<StudyReviewSortOrder, string[]> PinnedOutcomes = new()
    {
        [StudyReviewSortOrder.RetrievabilityAscending] =
        [
            "study-batch?mode=Words&limit=100 => 2/18/2/1 w5,w0,w7,+c",
            "study-batch?mode=Kanji&limit=100 => 3/2/2/1 k5,+d0,k0,+d1",
            "study-batch?mode=Interleaved&limit=100 => 5/20/4/2 w5,+c,k5,+d0,w0,+d1,k0,w7",
            "study-batch?mode=Interleaved&limit=5 => 7/20/4/2 w5,+c,k5,+d0,w0",
            "study-batch?mode=Interleaved&limit=100&extraReviews=10&extraNewCards=1 => 0/20/4/2 w5,k5,w0,k0,w7,+c,k7,w1,k1,w2,k2,+d0",
            "study-batch?mode=Words&limit=100&mistakeDays=3 => 0/18/2/1 w3,w4",
            "study-batch?mode=Kanji&limit=100&mistakeDays=3 => 0/2/2/1 k3,k4",
            "study-batch?mode=Interleaved&limit=100&mistakeDays=3 => 0/20/4/2 w3,k3,w4,k4",
            "study-batch?mode=Words&limit=100&aheadMinutes=4320 => 0/18/2/1 w2,w5,w0,w7,w1,w3,w4",
            "study-batch?mode=Kanji&limit=100&aheadMinutes=4320 => 0/2/2/1 k2,k5,k0,k7,k1,k3,k4",
            "study-batch?mode=Interleaved&limit=100&aheadMinutes=4320 => 0/20/4/2 w2,k2,w5,k5,w0,k0,w7,k7,w1,k1,w3,k3,w4,k4",
            "due-summary?mode=Words => 5/1/1/2/3/-",
            "due-summary?mode=Kanji => 5/2/1/2/2/-",
            "due-summary?mode=Interleaved => 10/3/2/4/5/-",
            "study-more-count?mode=extraNew&cardType=Word => 1",
            "study-more-count?mode=extraNew&cardType=Kanji => 2",
            "study-more-count?mode=extraNew&cardType=Kanji&extraNewCards=1 => 1",
            "study-more-count?mode=extraReview&cardType=Word&extraReviews=10 => 4",
            "study-more-count?mode=extraReview&cardType=Kanji&extraReviews=10 => 4",
            "study-more-count?mode=ahead&cardType=Word&aheadMinutes=4320 => 7",
            "study-more-count?mode=ahead&cardType=Kanji&aheadMinutes=4320 => 7",
            "study-more-count?mode=mistakes&cardType=Word&mistakeDays=3 => 2",
            "study-more-count?mode=mistakes&cardType=Kanji&mistakeDays=3 => 2",
        ],
        [StudyReviewSortOrder.DifficultyDescending] =
        [
            "study-batch?mode=Words&limit=100 => 2/18/2/1 w5,w0,w7,+c",
            "study-batch?mode=Kanji&limit=100 => 3/2/2/1 k5,+d0,k0,+d1",
            "study-batch?mode=Interleaved&limit=100 => 5/20/4/2 w5,+c,k5,+d0,w0,+d1,k0,w7",
            "study-batch?mode=Interleaved&limit=5 => 7/20/4/2 w5,+c,k5,+d0,w0",
            "study-batch?mode=Interleaved&limit=100&extraReviews=10&extraNewCards=1 => 0/20/4/2 w5,k5,w0,k0,w1,+c,k1,w7,k7,w2,k2,+d0",
            "study-batch?mode=Words&limit=100&mistakeDays=3 => 0/18/2/1 w3,w4",
            "study-batch?mode=Kanji&limit=100&mistakeDays=3 => 0/2/2/1 k3,k4",
            "study-batch?mode=Interleaved&limit=100&mistakeDays=3 => 0/20/4/2 w3,k3,w4,k4",
            "study-batch?mode=Words&limit=100&aheadMinutes=4320 => 0/18/2/1 w5,w2,w0,w3,w4,w1,w7",
            "study-batch?mode=Kanji&limit=100&aheadMinutes=4320 => 0/2/2/1 k5,k2,k0,k3,k4,k1,k7",
            "study-batch?mode=Interleaved&limit=100&aheadMinutes=4320 => 0/20/4/2 w5,k5,w2,k2,w0,k0,w3,k3,w4,k4,w1,k1,w7,k7",
            "due-summary?mode=Words => 5/1/1/2/3/-",
            "due-summary?mode=Kanji => 5/2/1/2/2/-",
            "due-summary?mode=Interleaved => 10/3/2/4/5/-",
            "study-more-count?mode=extraNew&cardType=Word => 1",
            "study-more-count?mode=extraNew&cardType=Kanji => 2",
            "study-more-count?mode=extraNew&cardType=Kanji&extraNewCards=1 => 1",
            "study-more-count?mode=extraReview&cardType=Word&extraReviews=10 => 4",
            "study-more-count?mode=extraReview&cardType=Kanji&extraReviews=10 => 4",
            "study-more-count?mode=ahead&cardType=Word&aheadMinutes=4320 => 7",
            "study-more-count?mode=ahead&cardType=Kanji&aheadMinutes=4320 => 7",
            "study-more-count?mode=mistakes&cardType=Word&mistakeDays=3 => 2",
            "study-more-count?mode=mistakes&cardType=Kanji&mistakeDays=3 => 2",
        ],
        [StudyReviewSortOrder.RetrievabilityDescending] =
        [
            "study-batch?mode=Words&limit=100 => 2/18/2/1 w5,w7,w0,+c",
            "study-batch?mode=Kanji&limit=100 => 3/2/2/1 k5,+d0,k0,+d1",
            "study-batch?mode=Interleaved&limit=100 => 5/20/4/2 w5,+c,k5,+d0,w7,+d1,w0,k0",
            "study-batch?mode=Interleaved&limit=5 => 7/20/4/2 w5,+c,k5,+d0,w7",
            "study-batch?mode=Interleaved&limit=100&extraReviews=10&extraNewCards=1 => 0/20/4/2 w5,k5,w1,k1,w7,+c,k7,w0,k0,w2,k2,+d0",
            "study-batch?mode=Words&limit=100&mistakeDays=3 => 0/18/2/1 w4,w3",
            "study-batch?mode=Kanji&limit=100&mistakeDays=3 => 0/2/2/1 k4,k3",
            "study-batch?mode=Interleaved&limit=100&mistakeDays=3 => 0/20/4/2 w4,k4,w3,k3",
            "study-batch?mode=Words&limit=100&aheadMinutes=4320 => 0/18/2/1 w5,w2,w4,w3,w1,w7,w0",
            "study-batch?mode=Kanji&limit=100&aheadMinutes=4320 => 0/2/2/1 k5,k2,k4,k3,k1,k7,k0",
            "study-batch?mode=Interleaved&limit=100&aheadMinutes=4320 => 0/20/4/2 w5,k5,w2,k2,w4,k4,w3,k3,w1,k1,w7,k7,w0,k0",
            "due-summary?mode=Words => 5/1/1/2/3/-",
            "due-summary?mode=Kanji => 5/2/1/2/2/-",
            "due-summary?mode=Interleaved => 10/3/2/4/5/-",
            "study-more-count?mode=extraNew&cardType=Word => 1",
            "study-more-count?mode=extraNew&cardType=Kanji => 2",
            "study-more-count?mode=extraNew&cardType=Kanji&extraNewCards=1 => 1",
            "study-more-count?mode=extraReview&cardType=Word&extraReviews=10 => 4",
            "study-more-count?mode=extraReview&cardType=Kanji&extraReviews=10 => 4",
            "study-more-count?mode=ahead&cardType=Word&aheadMinutes=4320 => 7",
            "study-more-count?mode=ahead&cardType=Kanji&aheadMinutes=4320 => 7",
            "study-more-count?mode=mistakes&cardType=Word&mistakeDays=3 => 2",
            "study-more-count?mode=mistakes&cardType=Kanji&mistakeDays=3 => 2",
        ],
    };
}

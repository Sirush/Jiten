using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Controllers;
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

/// <summary>Dictionary tables outlive ResetDatabaseAsync and the prompts endpoint is response-cached, so each test uses its own kanji and word ids.</summary>
public class KanjiWritingTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.UserKanjiGrids.ExecuteDeleteAsync();
        await userDb.FsrsCards.ExecuteDeleteAsync();
        scope.ServiceProvider.GetRequiredService<IKanjiConfusableService>().Invalidate();
        var knowledge = scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>();
        knowledge.InvalidateAnchorWords();
        knowledge.Invalidate(TestUsers.UserA);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Seed(Action<JitenDbContext> seed)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        seed(db);
        await db.SaveChangesAsync();
    }

    private static Kanji Kanji(string character, string[] meanings, short? grade = null, int? rank = null, int? order = null,
                               short strokeCount = 2) =>
        new()
        {
            Character = character, Meanings = [..meanings], OnReadings = ["オン"], KunReadings = ["くん"], StrokeCount = strokeCount,
            Grade = grade, FrequencyRank = rank, ComponentOrder = order
        };

    private static KanjiComponent Part(string kanji, short index, string component) =>
        new() { KanjiCharacter = kanji, NodeIndex = index, ParentIndex = null, Component = component };

    private static KanjiStrokes Strokes(string character) =>
        new() { Character = character, Paths = ["M1,1c2,2,3,3,4,4", "M5,5c2,2,3,3,4,4"], StrokeTypes = ["㇐", "㇑"], NumberPositions = [1, 2, 3, 4] };

    private static void AddWord(JitenDbContext db, int wordId, string text, string ruby, string gloss, int rank, params string[] kanji)
    {
        db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["noun"] });
        db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = [gloss, "other"], PartsOfSpeech = ["noun"] });
        db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 0, Text = text, RubyText = ruby, FormType = JmDictFormType.KanjiForm });
        db.WordFormFrequencies.Add(new JmDictWordFormFrequency { WordId = wordId, ReadingIndex = 0, FrequencyRank = rank });
        for (short i = 0; i < kanji.Length; i++)
            db.WordKanjis.Add(new WordKanji { WordId = wordId, ReadingIndex = 0, KanjiCharacter = kanji[i], Position = i });
    }

    private async Task<List<JsonElement>> Prompts(string characters)
    {
        var body = await _client.GetFromJsonAsync<JsonElement>($"/api/kanji/writing/prompts?characters={Uri.EscapeDataString(characters)}");
        return body.EnumerateArray().ToList();
    }

    [Fact]
    public async Task StrokeDiagrams_CarryPathsAndNumberPositions_AndLeaveOutCharactersWithoutData()
    {
        await Seed(db => db.KanjiStrokes.Add(Strokes("鑿")));

        var diagrams = await _client.GetFromJsonAsync<Dictionary<string, KanjiStrokesDto>>("/api/kanji/strokes/diagrams?characters=鑿あ");

        diagrams!.Keys.Should().Equal("鑿");
        diagrams["鑿"].Paths.Should().HaveCount(2);
        diagrams["鑿"].NumberPositions.Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public async Task Prompts_ReturnReferenceVariantsAndAnchorWord_InRequestedOrder()
    {
        await Seed(db =>
        {
            db.Kanjis.AddRange(Kanji("漢", ["Sino-", "China", "man", "fellow"]), Kanji("字", ["character"]));
            db.KanjiStrokes.AddRange(Strokes("漢"), Strokes("字"));
            db.KanjiStrokeVariants.AddRange(
                new KanjiStrokeVariant { Character = "漢", Variant = "Kaisho", Paths = ["M1,1", "M2,2"], StrokeTypes = ["㇐", "㇑"] },
                new KanjiStrokeVariant { Character = "漢", Variant = "HzFst", Paths = ["M2,2", "M1,1"], StrokeTypes = ["㇑", "㇐"] });
            AddWord(db, 7001, "漢字", "漢[かん]字[じ]", "kanji", 500, "漢", "字");
            AddWord(db, 7002, "漢", "漢[おとこ]", "man", 20, "漢");
            db.KanjiAnchorWords.Add(new KanjiAnchorWord { KanjiCharacter = "漢", WordId = 7001, ReadingIndex = 0 });
        });

        var prompts = await Prompts("字漢");

        prompts.Select(p => p.GetProperty("character").GetString()).Should().Equal("字", "漢");
        var kan = prompts[1];
        kan.GetProperty("meanings").EnumerateArray().Select(m => m.GetString()).Should().Equal("Sino-", "China", "man");
        kan.GetProperty("onReadings").GetArrayLength().Should().Be(1);
        kan.GetProperty("kunReadings").GetArrayLength().Should().Be(1);
        kan.GetProperty("reference").GetProperty("paths").GetArrayLength().Should().Be(2);
        kan.GetProperty("reference").GetProperty("strokeTypes").GetArrayLength().Should().Be(2);
        kan.GetProperty("reference").GetProperty("numberPositions").GetArrayLength().Should().Be(4);
        kan.GetProperty("variants").EnumerateArray().Select(v => v.GetProperty("name").GetString()).Should().Equal("HzFst", "Kaisho");
        kan.GetProperty("variants")[0].GetProperty("paths").GetArrayLength().Should().Be(2);

        var word = kan.GetProperty("exampleWord");
        word.GetProperty("wordId").GetInt32().Should().Be(7001);
        word.GetProperty("text").GetString().Should().Be("漢字");
        word.GetProperty("reading").GetString().Should().Be("かんじ");
        word.GetProperty("kanjiStart").GetInt32().Should().Be(0);
        word.GetProperty("gloss").GetString().Should().Be("kanji");
    }

    [Fact]
    public async Task Prompts_WithoutAnchorWord_UseTheMostFrequentWord()
    {
        await Seed(db =>
        {
            db.Kanjis.Add(Kanji("茶", ["tea"]));
            db.KanjiStrokes.Add(Strokes("茶"));
            AddWord(db, 7011, "茶色", "茶色[ちゃいろ]", "brown", 900, "茶");
            AddWord(db, 7012, "お茶", "お茶[ちゃ]", "tea", 40, "茶");
        });

        var word = (await Prompts("茶")).Single().GetProperty("exampleWord");

        word.GetProperty("wordId").GetInt32().Should().Be(7012);
        word.GetProperty("reading").GetString().Should().Be("おちゃ");
        word.GetProperty("kanjiStart").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Prompts_AnchorWordThatIsTheKanjiAlone_GivesWayToACommonCompound()
    {
        await Seed(db =>
        {
            db.Kanjis.AddRange(Kanji("邦", ["country", "(kokuji)", "country radical (no. 31)"]), Kanji("曙", ["dawn"]));
            db.KanjiStrokes.AddRange(Strokes("邦"), Strokes("曙"));
            AddWord(db, 7015, "邦", "邦[くに]", "country", 10, "邦");
            AddWord(db, 7016, "邦に入る", "邦[くに]に入[い]る", "to enter", 20, "邦");
            AddWord(db, 7017, "異邦", "異邦[とつくに]", "foreign land", 30, "邦");
            AddWord(db, 7018, "連邦", "連[れん]邦[ぽう]", "federation", 4000, "邦");
            AddWord(db, 7019, "曙", "曙[あけぼの]", "daybreak", 50, "曙");
            AddWord(db, 7020, "曙光", "曙[しょ]光[こう]", "first light", 15_001, "曙");
            db.JMDictWords.Local.Single(w => w.WordId == 7016).PartsOfSpeech = ["exp", "v5r"];
            db.KanjiAnchorWords.Add(new KanjiAnchorWord { KanjiCharacter = "邦", WordId = 7015, ReadingIndex = 0 });
        });

        var prompts = await Prompts("邦曙");

        prompts[0].GetProperty("exampleWord").GetProperty("wordId").GetInt32().Should().Be(7018, "expressions and readings shared by two kanji are skipped");
        prompts[0].GetProperty("meanings").EnumerateArray().Select(m => m.GetString()).Should().Equal("country");
        prompts[1].GetProperty("exampleWord").GetProperty("wordId").GetInt32().Should().Be(7019, "the only compound is too rare");
    }

    [Fact]
    public async Task Prompts_KanjiWithNoWord_HasNullExampleWord_AndUnknownCharactersAreLeftOut()
    {
        await Seed(db =>
        {
            db.Kanjis.Add(Kanji("鬱", ["gloom"]));
            db.KanjiStrokes.Add(Strokes("鬱"));
        });

        var prompts = await Prompts("鬱龘a");

        prompts.Should().HaveCount(1);
        prompts[0].GetProperty("exampleWord").ValueKind.Should().Be(JsonValueKind.Null);
        prompts[0].GetProperty("variants").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Prompts_KanjiWithoutStrokes_AreReturnedOnlyWhenAskedFor()
    {
        await Seed(db =>
        {
            db.Kanjis.AddRange(Kanji("瘦", ["get thin"], strokeCount: 15), Kanji("細", ["slender"], strokeCount: 11));
            db.KanjiStrokes.Add(Strokes("細"));
            AddWord(db, 7031, "瘦せる", "瘦[や]せる", "to lose weight", 700, "瘦");
        });

        (await Prompts("瘦細")).Select(p => p.GetProperty("character").GetString()).Should().Equal("細");

        var all = (await _client.GetFromJsonAsync<JsonElement>(
            $"/api/kanji/writing/prompts?includeWithoutStrokes=true&characters={Uri.EscapeDataString("瘦細a")}")).EnumerateArray().ToList();

        all.Select(p => p.GetProperty("character").GetString()).Should().Equal("瘦", "細");
        all[0].GetProperty("reference").ValueKind.Should().Be(JsonValueKind.Null);
        all[0].GetProperty("strokeCount").GetInt32().Should().Be(15);
        all[0].GetProperty("exampleWord").GetProperty("wordId").GetInt32().Should().Be(7031);
        all[0].GetProperty("confusables").GetArrayLength().Should().Be(0);
        all[1].GetProperty("strokeCount").GetInt32().Should().Be(2, "the count matches the model that is shown");
    }

    [Fact]
    public async Task Prompts_ListLookAlikes_CuratedFirstThenByComponentsAndStrokeCount()
    {
        await Seed(db =>
        {
            db.Kanjis.AddRange(Kanji("未", ["not yet"], rank: 400, strokeCount: 5), Kanji("末", ["end"], rank: 600, strokeCount: 5),
                               Kanji("味", ["flavour"], rank: 300, strokeCount: 8),
                               Kanji("大", ["big"], rank: 10, strokeCount: 3), Kanji("犬", ["dog"], rank: 500, strokeCount: 4),
                               Kanji("太", ["plump"], rank: 450, strokeCount: 4), Kanji("奈", ["Nara"], rank: 900, strokeCount: 8),
                               Kanji("夭", ["early death"], strokeCount: 4), Kanji("叶", ["grant"], rank: 2000, strokeCount: 5),
                               Kanji("古", ["old"], rank: 200, strokeCount: 5));
            db.KanjiStrokes.AddRange(Strokes("未"), Strokes("末"), Strokes("味"), Strokes("大"), Strokes("犬"), Strokes("太"), Strokes("奈"),
                                     Strokes("夭"), Strokes("叶"), Strokes("古"));
            db.KanjiComponents.AddRange(Part("味", 0, "口"), Part("味", 1, "未"),
                                        Part("犬", 0, "大"), Part("犬", 1, "丶"), Part("太", 0, "大"), Part("太", 1, "丶"),
                                        Part("奈", 0, "大"), Part("奈", 1, "示"), Part("夭", 0, "丿"), Part("夭", 1, "大"),
                                        Part("叶", 0, "口"), Part("叶", 1, "十"), Part("古", 0, "十"), Part("古", 1, "口"));
        });

        var prompts = (await Prompts("未大犬古")).ToDictionary(p => p.GetProperty("character").GetString()!);
        List<string?> LookAlikes(string character) =>
            prompts[character].GetProperty("confusables").EnumerateArray().Select(c => c.GetProperty("character").GetString()).ToList();

        LookAlikes("未").Should().Equal("末");
        LookAlikes("大").Should().Equal("太", "犬");
        LookAlikes("犬").Should().Equal("太", "大");
        LookAlikes("古").Should().Equal("叶");
        prompts["未"].GetProperty("confusables")[0].GetProperty("paths").GetArrayLength().Should().Be(2);
        prompts["未"].GetProperty("confusables")[0].GetProperty("strokeTypes").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Prompts_MoreThanTheCap_Returns400()
    {
        var tooMany = string.Concat(Enumerable.Range(0, KanjiWritingController.MaxPromptCharacters + 1).Select(i => (char)('一' + i)));

        var response = await _client.GetAsync($"/api/kanji/writing/prompts?characters={Uri.EscapeDataString(tooMany)}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GradeKanji_ReturnsThatGradeWithStrokeData_MostFrequentFirst()
    {
        await Seed(db =>
        {
            db.Kanjis.AddRange(Kanji("雨", ["rain"], grade: 1, rank: 300), Kanji("右", ["right"], grade: 1, rank: 100),
                               Kanji("円", ["yen"], grade: 1, rank: 50), Kanji("引", ["pull"], grade: 2, rank: 10));
            db.KanjiStrokes.AddRange(Strokes("雨"), Strokes("右"), Strokes("引"));
        });

        var grade = await _client.GetFromJsonAsync<List<string>>("/api/kanji/writing/grade/1");

        grade.Should().ContainInOrder("右", "雨").And.NotContain(["円", "引"]);
        (await _client.GetAsync("/api/kanji/writing/grade/7")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task KnownKanji_RequiresAuth_AndReturnsKnownKanjiInLearningOrder()
    {
        await Seed(db =>
        {
            db.Kanjis.AddRange(Kanji("森", ["forest"], order: 30), Kanji("林", ["grove"], order: 20), Kanji("桜", ["cherry"], order: 10),
                               Kanji("杉", ["cedar"], order: 5));
            db.KanjiStrokes.AddRange(Strokes("森"), Strokes("林"), Strokes("杉"));
        });
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserKanjiGrids.Add(new UserKanjiGrid
                                      {
                                          UserId = TestUsers.UserA,
                                          KanjiScores = new Dictionary<string, KanjiScoreEntry> { ["杉"] = new() { Score = 0.9, WordCount = 3 } },
                                          LastComputedAt = DateTimeOffset.UtcNow
                                      });
            FsrsCard Card(string character, FsrsState state)
                => FsrsCard.ForKanji(TestUsers.UserA, character, state, due: DateTime.UtcNow.AddDays(3), lastReview: DateTime.UtcNow.AddDays(-1));
            userDb.FsrsCards.AddRange(Card("森", FsrsState.Review), Card("林", FsrsState.Mastered), Card("桜", FsrsState.Review));
            await userDb.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().Invalidate(TestUsers.UserA);
        }

        (await _client.GetAsync("/api/kanji/writing/known")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/kanji/writing/known").WithUser(TestUsers.UserA));
        var known = await response.Content.ReadFromJsonAsync<List<string>>();

        known.Should().Equal(["桜", "林", "森"], "桜 counts without stroke data and 杉 is only known through the grid");
    }

    private static ExampleSentence Sentence(int deckId, string text, int wordId, string surface)
    {
        var tokens = new[]
                     {
                         new SentenceToken(wordId, 0, (byte)text.IndexOf(surface, StringComparison.Ordinal), (byte)surface.Length, IsTarget: true,
                                           IsFunctionWord: false)
                     };
        return new ExampleSentence
               {
                   DeckId = deckId, Text = text, Difficulty = 1, Tokens = ExampleSentenceTokens.Encode(tokens),
                   WordKeys = ExampleSentenceTokens.WordKeys(tokens, 0)
               };
    }

    private async Task<int> SeedDeck(string title, params int[] wordIds)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var deck = new Deck { OriginalTitle = title, MediaType = MediaType.Novel };
        db.Decks.Add(deck);
        await db.SaveChangesAsync();
        foreach (var wordId in wordIds)
            db.DeckWords.Add(new DeckWord { DeckId = deck.DeckId, WordId = wordId, ReadingIndex = 0, Occurrences = 1 });
        await db.SaveChangesAsync();
        return deck.DeckId;
    }

    private async Task SeedCards(FsrsState state, params int[] wordIds)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        foreach (var wordId in wordIds)
        {
            userDb.FsrsCards.Add(new FsrsCard(TestUsers.UserA, wordId, 0, state: state, stability: 4, difficulty: 5,
                                              due: DateTime.UtcNow.AddDays(1), lastReview: state == FsrsState.New ? null : DateTime.UtcNow.AddDays(-3)));
        }

        await userDb.SaveChangesAsync();
    }

    private async Task<List<JsonElement>> GetList(string url, string? userId = TestUsers.UserA)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (userId != null)
            request.WithUser(userId);
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
    }

    private async Task<(List<JsonElement> Items, int? NextOffset)> GetWordPage(string url)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, url).WithUser(TestUsers.UserA));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        var hasNext = page.TryGetProperty("nextOffset", out var next) && next.ValueKind == JsonValueKind.Number;
        return (page.GetProperty("items").EnumerateArray().ToList(), hasNext ? next.GetInt32() : null);
    }

    [Fact]
    public async Task Words_Known_RequireAuth_AndReturnLearnedWordsWithKanji()
    {
        await Seed(db =>
        {
            db.Kanjis.AddRange(Kanji("学", ["study"]), Kanji("校", ["school"]), Kanji("病", ["ill"]), Kanji("檸", ["lemon"]));
            db.KanjiStrokes.AddRange(Strokes("学"), Strokes("校"), Strokes("病"));
            AddWord(db, 7201, "学校", "学[がっ]校[こう]", "school", 300, "学", "校");
            AddWord(db, 7202, "お学び", "お学[まな]び", "learning", 800, "学");
            AddWord(db, 7203, "りんご", "りんご", "apple", 100);
            AddWord(db, 7204, "檸病", "檸[れい]病[びょう]", "made up", 9000, "檸", "病");
            AddWord(db, 7205, "校", "校[こう]", "proof", 5000, "校");
        });
        await SeedCards(FsrsState.Review, 7201, 7202, 7203, 7204);
        await SeedCards(FsrsState.New, 7205);

        (await _client.GetAsync("/api/kanji/writing/words")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var (words, nextOffset) = await GetWordPage("/api/kanji/writing/words?count=50&order=frequency");

        nextOffset.Should().BeNull();
        words.Select(w => w.GetProperty("wordId").GetInt32()).Should().Equal([7201, 7202, 7204], "檸 can be written without stroke data");
        var school = words[0];
        school.GetProperty("text").GetString().Should().Be("学校");
        school.GetProperty("reading").GetString().Should().Be("がっこう");
        school.GetProperty("gloss").GetString().Should().Be("school");
        school.GetProperty("kanji").EnumerateArray().Select(k => (k.GetProperty("character").GetString(), k.GetProperty("index").GetInt32()))
              .Should().Equal(("学", 0), ("校", 1));
        words[1].GetProperty("kanji").EnumerateArray().Select(k => k.GetProperty("index").GetInt32()).Should().Equal(1);

        var (first, afterFirst) = await GetWordPage("/api/kanji/writing/words?count=1&order=frequency");
        first.Select(w => w.GetProperty("wordId").GetInt32()).Should().Equal(7201);
        afterFirst.Should().NotBeNull();

        var (second, afterSecond) = await GetWordPage($"/api/kanji/writing/words?count=2&order=frequency&offset={afterFirst}");
        second.Select(w => w.GetProperty("wordId").GetInt32()).Should().Equal(7202, 7204);
        afterSecond.Should().BeNull();
    }

    [Fact]
    public async Task Words_RandomPagesWithOneSeed_NeverRepeatAWord()
    {
        await Seed(db =>
        {
            db.Kanjis.Add(Kanji("木", ["tree"]));
            db.KanjiStrokes.Add(Strokes("木"));
            for (var i = 0; i < 12; i++)
                AddWord(db, 7240 + i, $"木{(char)('あ' + i)}", $"木[き]{(char)('あ' + i)}", "tree", 100 + i, "木");
        });
        await SeedCards(FsrsState.Review, Enumerable.Range(7240, 12).ToArray());

        var seen = new List<int>();
        int? offset = 0;
        while (offset != null)
        {
            var (items, next) = await GetWordPage($"/api/kanji/writing/words?count=5&seed=42&offset={offset}");
            seen.AddRange(items.Select(w => w.GetProperty("wordId").GetInt32()));
            offset = next;
        }

        seen.Should().OnlyHaveUniqueItems().And.Contain(Enumerable.Range(7240, 12));
    }

    [Fact]
    public async Task Words_Deck_AreLimitedToLearnedWords_UnlessUnknownOnesAreIncluded()
    {
        await Seed(db =>
        {
            db.Kanjis.AddRange(Kanji("海", ["sea"]), Kanji("山", ["mountain"]));
            db.KanjiStrokes.AddRange(Strokes("海"), Strokes("山"));
            AddWord(db, 7211, "海", "海[うみ]", "sea", 400, "海");
            AddWord(db, 7212, "山", "山[やま]", "mountain", 200, "山");
            AddWord(db, 7213, "海山", "海[うみ]山[やま]", "sea and mountains", 9000, "海", "山");
        });
        var deckId = await SeedDeck("Deck", 7211, 7212);
        await SeedCards(FsrsState.Review, 7211, 7213);

        var (learned, _) = await GetWordPage($"/api/kanji/writing/words?source=deck&deckId={deckId}");
        var (all, _) = await GetWordPage($"/api/kanji/writing/words?source=deck&deckId={deckId}&includeUnknown=true&order=frequency");

        learned.Select(w => w.GetProperty("wordId").GetInt32()).Should().Equal(7211);
        all.Select(w => w.GetProperty("wordId").GetInt32()).Should().Equal(7212, 7211);

        var missingDeck = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/kanji/writing/words?source=deck").WithUser(TestUsers.UserA));
        missingDeck.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Words_CountAFormCoveredByALearnedForm_AsLearned()
    {
        static JmDictWordDerivation SaNominal(int baseWordId, int derivedWordId) =>
            new()
            {
                BaseWordId = baseWordId, BaseReadingIndex = 0, DerivedWordId = derivedWordId, DerivedReadingIndex = 0,
                Category = DerivationCategory.SaNominal, Direction = DerivationDirection.Bidirectional,
                Source = DerivationSource.RuleGenerated
            };

        await Seed(db =>
        {
            db.Kanjis.AddRange(Kanji("強", ["strong"]), Kanji("弱", ["weak"]));
            db.KanjiStrokes.AddRange(Strokes("強"), Strokes("弱"));
            AddWord(db, 7261, "強い", "強[つよ]い", "strong", 100, "強");
            AddWord(db, 7262, "強さ", "強[つよ]さ", "strength", 200, "強");
            AddWord(db, 7263, "弱い", "弱[よわ]い", "weak", 300, "弱");
            AddWord(db, 7264, "弱さ", "弱[よわ]さ", "weakness", 400, "弱");
            db.WordDerivations.AddRange(SaNominal(7261, 7262), SaNominal(7263, 7264));
        });
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IDerivationLinkCache>().Reload();
            DerivationSettingsHelper.Invalidate(scope.ServiceProvider.GetRequiredService<IMemoryCache>(), TestUsers.UserA);
        }

        var settings = new HttpRequestMessage(HttpMethod.Put, "/api/srs/study-settings")
                       .WithUser(TestUsers.UserA)
                       .WithJsonContent(new StudySettingsDto { DerivationalRedundancyCategories = ["sa_i_adj"] });
        (await _client.SendAsync(settings)).EnsureSuccessStatusCode();

        var deckId = await SeedDeck("Derived", 7262, 7264);
        await SeedCards(FsrsState.Review, 7261);
        await SeedCards(FsrsState.New, 7263);

        var (known, _) = await GetWordPage("/api/kanji/writing/words?count=50&order=frequency");
        var (fromDeck, _) = await GetWordPage($"/api/kanji/writing/words?source=deck&deckId={deckId}");

        known.Select(w => w.GetProperty("wordId").GetInt32()).Should().Equal(7261, 7262);
        fromDeck.Select(w => w.GetProperty("wordId").GetInt32()).Should().Equal(7262);
    }

    [Fact]
    public async Task Sentences_GiveTheInflectedReading_AndLeaveOutSentencesThatShowTheAnswerOrRunLong()
    {
        await Seed(db =>
        {
            db.Kanjis.Add(Kanji("食", ["eat"]));
            AddWord(db, 7221, "食べる", "食[た]べる", "to eat", 50, "食");
        });
        var deckId = await SeedDeck("Novel");
        long keptId = 0;
        await Seed(db =>
        {
            var kept = Sentence(deckId, "\u3000昨日はパンを食べた。", 7221, "食べた");
            db.ExampleSentences.AddRange(
                kept,
                Sentence(deckId, "食事の前に少し食べた。", 7221, "食べた"),
                Sentence(deckId, "朝から晩まで何も口にしていなかったので、家に帰ってからすぐに冷蔵庫にあったものを山ほど食べた。", 7221, "食べた"),
                Sentence(deckId, "食べた。", 7221, "食べた"));
            db.SaveChanges();
            keptId = kept.SentenceId;
        });

        var sentences = await GetList("/api/kanji/writing/sentences?wordId=7221&readingIndex=0&kanji=食", userId: null);

        sentences.Should().HaveCount(1);
        sentences[0].GetProperty("text").GetString().Should().Be("昨日はパンを食べた。");
        sentences[0].GetProperty("wordStart").GetInt32().Should().Be(6);
        sentences[0].GetProperty("wordLength").GetInt32().Should().Be(3);
        sentences[0].GetProperty("reading").GetString().Should().Be("たべた");

        (await GetList($"/api/kanji/writing/sentences?wordId=7221&readingIndex=0&kanji=食&exclude={keptId}", userId: null)).Should().BeEmpty();
        (await GetList("/api/kanji/writing/sentences?wordId=7229&readingIndex=0", userId: null)).Should().BeEmpty();
        (await _client.GetAsync("/api/kanji/writing/sentences?wordId=7221&readingIndex=0&exclude=abc")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Sentences_FromTheDeck_ComeFirst()
    {
        await Seed(db =>
        {
            db.Kanjis.Add(Kanji("飲", ["drink"]));
            AddWord(db, 7231, "飲む", "飲[の]む", "to drink", 60, "飲");
        });
        var other = await SeedDeck("Other", 7231);
        var mine = await SeedDeck("Mine", 7231);
        await Seed(db => db.ExampleSentences.AddRange(Sentence(other, "毎朝コーヒーを飲む。", 7231, "飲む"),
                                                      Sentence(other, "夜はお茶を飲む。", 7231, "飲む"),
                                                      Sentence(mine, "水をたくさん飲む。", 7231, "飲む")));

        var sentences = await GetList($"/api/kanji/writing/sentences?wordId=7231&readingIndex=0&kanji=飲&deckId={mine}", userId: null);

        sentences.Should().HaveCount(3);
        sentences[0].GetProperty("text").GetString().Should().Be("水をたくさん飲む。");
        sentences[0].GetProperty("reading").GetString().Should().Be("のむ");
    }

    private static string DrawSentences(string character, string query = "") =>
        $"/api/srs/kanji/{Uri.EscapeDataString(character)}/draw-sentences{query}";

    private async Task SeedSavedSentences(params UserExampleSentence[] sentences)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.UserExampleSentences.ExecuteDeleteAsync();
        for (var i = 0; i < sentences.Length; i++)
            sentences[i].SortOrder = (byte)i;
        userDb.UserExampleSentences.AddRange(sentences);
        await userDb.SaveChangesAsync();
    }

    private static UserExampleSentence Saved(int wordId, string text, byte readingIndex = 0, string userId = TestUsers.UserA) =>
        new() { UserId = userId, WordId = wordId, ReadingIndex = readingIndex, Text = text };

    [Fact]
    public async Task DrawSentences_PutTheUsersSavedOnesFirst_WithTheWordTheyWereSavedUnder()
    {
        await Seed(db =>
        {
            db.Kanjis.Add(Kanji("泳", ["swim"]));
            AddWord(db, 7271, "泳ぐ", "泳[およ]ぐ", "to swim", 70, "泳");
            AddWord(db, 7272, "水泳", "水[すい]泳[えい]", "swimming", 71, "泳");
            db.WordForms.Add(new JmDictWordForm
                             {
                                 WordId = 7272, ReadingIndex = 1, Text = "すいえい", RubyText = "すいえい", FormType = JmDictFormType.KanaForm
                             });
        });
        var deckId = await SeedDeck("Swim", 7271);
        await Seed(db => db.ExampleSentences.AddRange(Sentence(deckId, "毎朝プールで泳ぐ。", 7271, "泳ぐ"),
                                                      Sentence(deckId, "夏は海で泳ぐ。", 7271, "泳ぐ")));
        await SeedSavedSentences(
            Saved(7272, "**水泳**の授業が\nとても長くて疲れてしまったので、家に帰ってからすぐに布団に入って朝まで眠った。", readingIndex: 1),
            Saved(7271, "夏は海で**泳ぐ**。"),
            Saved(7271, "泳げないのに**泳いだ**。"),
            Saved(7271, "プールで**泳ぎ始めた**。"),
            Saved(7271, "もう水泳は**嫌だ**。"),
            Saved(7271, "川で**泳ぐ**。", userId: TestUsers.UserB));

        var sentences = await GetList(DrawSentences("泳", "?wordId=7271&readingIndex=0"));

        sentences.Should().HaveCount(3);
        sentences.Take(2).Should().OnlyContain(s => s.GetProperty("isSaved").GetBoolean() && s.GetProperty("sentenceId").GetInt64() < 0);
        var compound = sentences.Single(s => s.GetProperty("word").GetProperty("wordId").GetInt32() == 7272);
        compound.GetProperty("text").GetString().Should().StartWith("水泳の授業が とても");
        compound.GetProperty("wordStart").GetInt32().Should().Be(0);
        compound.GetProperty("wordLength").GetInt32().Should().Be(2);
        compound.GetProperty("reading").GetString().Should().Be("すいえい");
        compound.GetProperty("word").GetProperty("text").GetString().Should().Be("水泳");
        compound.GetProperty("word").GetProperty("readingIndex").GetInt32().Should().Be(0);
        compound.GetProperty("word").GetProperty("kanjiStart").GetInt32().Should().Be(1);
        compound.GetProperty("word").GetProperty("gloss").GetString().Should().Be("swimming");

        var stored = sentences[2];
        stored.GetProperty("isSaved").GetBoolean().Should().BeFalse();
        stored.GetProperty("text").GetString().Should().Be("毎朝プールで泳ぐ。", "the other stored sentence is already saved");
        stored.GetProperty("word").GetProperty("text").GetString().Should().Be("泳ぐ");
        stored.GetProperty("word").GetProperty("reading").GetString().Should().Be("およぐ");

        var exclude = string.Join(",", sentences.Select(s => s.GetProperty("sentenceId").GetInt64()));
        (await GetList(DrawSentences("泳", $"?wordId=7271&readingIndex=0&exclude={exclude}"))).Should().BeEmpty();

        var withoutForm = await GetList(DrawSentences("泳"));
        withoutForm.Should().HaveCount(3);
        withoutForm[2].GetProperty("word").GetProperty("wordId").GetInt32().Should().Be(7271, "without a form the kanji's example word is used");
        withoutForm[2].GetProperty("text").GetString().Should().Be("毎朝プールで泳ぐ。");
    }

    [Fact]
    public async Task DrawSentences_PreferStudyDecks()
    {
        await Seed(db =>
        {
            db.Kanjis.Add(Kanji("走", ["run"]));
            AddWord(db, 7281, "走る", "走[はし]る", "to run", 80, "走");
        });
        var other = await SeedDeck("Other", 7281);
        var studied = await SeedDeck("Studied", 7281);
        await Seed(db =>
        {
            db.ExampleSentences.AddRange(Enumerable.Range(0, 9).Select(i => Sentence(other, $"毎日{i}時に走る。", 7281, "走る")));
            db.ExampleSentences.Add(Sentence(studied, "犬が庭を走る。", 7281, "走る"));
        });
        await SeedSavedSentences();
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            await userDb.UserFsrsSettings.ExecuteDeleteAsync();
            userDb.UserStudyDecks.Add(new UserStudyDeck
                                      {
                                          UserId = TestUsers.UserA, DeckType = StudyDeckType.MediaDeck, DeckId = studied, Name = "Studied", IsActive = true
                                      });
            await userDb.SaveChangesAsync();
        }

        var sentences = await GetList(DrawSentences("走", "?wordId=7281&readingIndex=0"));

        sentences.Should().HaveCount(KanjiWritingWordService.MaxSentences);
        sentences[0].GetProperty("text").GetString().Should().Be("犬が庭を走る。");
    }

    [Fact]
    public async Task DrawSentences_NeedASignedInUser_OneKanji_AndValidExcludedIds()
    {
        (await _client.GetAsync(DrawSentences("走"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        async Task<HttpStatusCode> Status(string url) =>
            (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, url).WithUser(TestUsers.UserA))).StatusCode;

        (await Status(DrawSentences("走る"))).Should().Be(HttpStatusCode.BadRequest);
        (await Status(DrawSentences("走", "?exclude=abc"))).Should().Be(HttpStatusCode.BadRequest);
        (await Status(DrawSentences("走", "?exclude=-3,4"))).Should().Be(HttpStatusCode.OK);
        (await Status(DrawSentences("走", "?exclude=" + string.Join(",", Enumerable.Range(1, 101))))).Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Decks_ListTheMediaDecksOfTheUsersStudyDecks()
    {
        var studied = await SeedDeck("Studied");
        await SeedDeck("Not studied");
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserStudyDecks.AddRange(
                new UserStudyDeck { UserId = TestUsers.UserA, DeckType = StudyDeckType.MediaDeck, DeckId = studied, Name = "Studied", IsActive = true },
                new UserStudyDeck { UserId = TestUsers.UserA, DeckType = StudyDeckType.StaticWordList, Name = "Static", IsActive = true });
            await userDb.SaveChangesAsync();
        }

        (await _client.GetAsync("/api/kanji/writing/decks")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var decks = await GetList("/api/kanji/writing/decks");

        decks.Should().HaveCount(1);
        decks[0].GetProperty("deckId").GetInt32().Should().Be(studied);
        decks[0].GetProperty("originalTitle").GetString().Should().Be("Studied");
    }
}

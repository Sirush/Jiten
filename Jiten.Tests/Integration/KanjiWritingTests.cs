using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Controllers;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

// Dictionary tables outlive ResetDatabaseAsync and the prompts endpoint is response-cached, so each test uses its own kanji and word ids.
public class KanjiWritingTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<UserDbContext>().UserKanjiGrids.ExecuteDeleteAsync();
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
    public async Task KnownKanji_RequiresAuth_AndReturnsKnownKanjiWithStrokeDataInLearningOrder()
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
                                          KanjiScores = new Dictionary<string, KanjiScoreEntry>
                                                        {
                                                            ["森"] = new() { Score = 0.9, WordCount = 3 }, ["林"] = new() { Score = 0.8, WordCount = 3 },
                                                            ["桜"] = new() { Score = 0.9, WordCount = 3 }, ["杉"] = new() { Score = 0.1, WordCount = 1 }
                                                        },
                                          LastComputedAt = DateTimeOffset.UtcNow
                                      });
            await userDb.SaveChangesAsync();
        }

        (await _client.GetAsync("/api/kanji/writing/known")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/kanji/writing/known").WithUser(TestUsers.UserA));
        var known = await response.Content.ReadFromJsonAsync<List<string>>();

        known.Should().Equal("林", "森");
    }
}

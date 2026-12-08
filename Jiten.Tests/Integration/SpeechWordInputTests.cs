using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.Speech;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class SpeechWordInputTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private const int SingleReadingWord = 9_420_001;
    private const int FirstOfTwoReadings = 9_420_002;
    private const int SecondOfTwoReadings = 9_420_003;
    private const string Voice = "w01";

    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        if (!await db.JMDictWords.AnyAsync(w => w.WordId == SingleReadingWord))
        {
            AddWord(db, SingleReadingWord, "械", "かせ");
            AddWord(db, FirstOfTwoReadings, "人", "ひと");
            AddWord(db, SecondOfTwoReadings, "人", "じん");
        }

        db.SpeechWordInputs.RemoveRange(db.SpeechWordInputs);
        db.SpeechClipReports.RemoveRange(db.SpeechClipReports);
        await db.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<SpeechWordInputCatalog>().Invalidate();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static void AddWord(JitenDbContext db, int wordId, string surface, string reading)
    {
        db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["n"], PitchAccents = [0] });
        db.WordForms.Add(new JmDictWordForm
        {
            WordId = wordId, ReadingIndex = 0, Text = surface, RubyText = $"{surface}[{reading}]", FormType = JmDictFormType.KanjiForm
        });
        db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 1, Text = reading, RubyText = reading, FormType = JmDictFormType.KanaForm });
        db.Lookups.Add(new JmDictLookup { WordId = wordId, LookupKey = surface });
        db.Lookups.Add(new JmDictLookup { WordId = wordId, LookupKey = reading });
    }

    private async Task<WordSpeechFacts> FactsAsync(int wordId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ITtsService>().GetWordSpeechFactsAsync(wordId, 0, CancellationToken.None);
    }

    private Task<HttpResponseMessage> SetAsync(string text, string reading, string form) =>
        _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-word-inputs").WithAdmin()
                              .WithJsonContent(new { text, reading, form }));

    private async Task<JsonElement> ListAsync(bool scan)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/admin/speech-word-inputs?scan={scan}").WithAdmin());
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task KanaInput_SpeaksASingleReadingWordFromKanaUnderANewClip()
    {
        var before = await FactsAsync(SingleReadingWord);
        before.ReadingUnambiguous.Should().BeTrue();

        (await SetAsync("械", "カセ", "kana")).StatusCode.Should().Be(HttpStatusCode.OK);

        var forced = await FactsAsync(SingleReadingWord);
        forced.ReadingUnambiguous.Should().BeFalse();
        WorkerSpeechService.WordHash(forced).Should().NotBe(WorkerSpeechService.WordHash(before));

        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-word-inputs/remove").WithAdmin()
                                     .WithJsonContent(new { text = "械", reading = "かせ" })))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        WorkerSpeechService.WordHash(await FactsAsync(SingleReadingWord)).Should().Be(WorkerSpeechService.WordHash(before));
    }

    [Fact]
    public async Task KanjiInput_SpeaksAWordWithSeveralReadingsFromItsKanji()
    {
        (await FactsAsync(FirstOfTwoReadings)).ReadingUnambiguous.Should().BeFalse();

        (await SetAsync("人", "ひと", "kanji")).StatusCode.Should().Be(HttpStatusCode.OK);

        var forced = await FactsAsync(FirstOfTwoReadings);
        forced.ReadingUnambiguous.Should().BeTrue();
        forced.UsuallyKana.Should().BeFalse();
        (await FactsAsync(SecondOfTwoReadings)).ReadingUnambiguous.Should().BeFalse();
    }

    [Fact]
    public async Task Set_RefusesWhatIsNotADictionaryWordAndAnyoneButAnAdmin()
    {
        (await SetAsync("械", "かい", "kana")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SetAsync("かせ", "かせ", "kana")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SetAsync("械", "械", "kana")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SetAsync("械", "かせ", "romaji")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var asUser = new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-word-inputs").WithUser(TestUsers.UserA)
            .WithJsonContent(new { text = "械", reading = "かせ", form = "kana" });
        (await _client.SendAsync(asUser)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await ListAsync(scan: true)).GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Import_ReplacesTheScanAndKeepsWordsAddedByHand()
    {
        (await SetAsync("人", "ひと", "kanji")).StatusCode.Should().Be(HttpStatusCode.OK);

        async Task<JsonElement> ImportAsync(string revision, params string[][] words)
        {
            var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-word-inputs/import").WithAdmin()
                                                       .WithJsonContent(new { revision, words }));
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        var first = await ImportAsync("1", ["械", "かせ"], ["人", "ひと"], ["人", "じん"]);
        first.GetProperty("imported").GetInt32().Should().Be(2);
        first.GetProperty("keptManual").GetInt32().Should().Be(1);
        (await FactsAsync(SingleReadingWord)).ReadingUnambiguous.Should().BeFalse();
        (await FactsAsync(FirstOfTwoReadings)).ReadingUnambiguous.Should().BeTrue();

        await ImportAsync("2", ["人", "じん"]);

        (await FactsAsync(SingleReadingWord)).ReadingUnambiguous.Should().BeTrue();
        var all = await ListAsync(scan: true);
        all.GetProperty("manualCount").GetInt32().Should().Be(1);
        all.GetProperty("scanCount").GetInt32().Should().Be(1);
        all.GetProperty("scanRevision").GetString().Should().Be("2");
        (await ListAsync(scan: false)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("text").GetString())
            .Should().Equal("人");
    }

    [Fact]
    public async Task Import_RefusesAnEntryThatIsNotAWordAndItsReading()
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-word-inputs/import").WithAdmin()
                                                   .WithJsonContent(new { revision = "1", words = new[] { new[] { "械", "かせ" }, new[] { "械" } } }));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ListAsync(scan: true)).GetProperty("scanCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Report_OfAWordCanFixItsSpokenFormForEveryVoice()
    {
        var facts = await FactsAsync(SingleReadingWord);
        int reportId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var clip = WorkerSpeechService.ForWord(Voice, facts);
            var report = new SpeechClipReport
            {
                VoiceId = Voice, Kind = SpeechClipKind.Word, Hash = clip.Hash, UserId = TestUsers.UserA, Text = facts.Text,
                PayloadJson = clip.PayloadJson, BeforePath = "tts/reports/before.ogg", CreatedAt = DateTime.UtcNow
            };
            db.SpeechClipReports.Add(report);
            await db.SaveChangesAsync();
            reportId = report.Id;
        }

        async Task<JsonElement> ReportAsync()
        {
            var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/speech-reports").WithAdmin());
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().Single();
        }

        var listed = await ReportAsync();
        listed.GetProperty("wordInput").GetString().Should().Be("kanji");
        listed.GetProperty("wordInputForced").GetBoolean().Should().BeFalse();

        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/admin/speech-reports/{reportId}/word-input").WithAdmin()
                                     .WithJsonContent(new { form = "kana" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        listed = await ReportAsync();
        listed.GetProperty("wordInput").GetString().Should().Be("kana");
        listed.GetProperty("wordInputForced").GetBoolean().Should().BeTrue();
        listed.GetProperty("reading").GetString().Should().Be("かせ");
        (await FactsAsync(SingleReadingWord)).ReadingUnambiguous.Should().BeFalse();
    }
}

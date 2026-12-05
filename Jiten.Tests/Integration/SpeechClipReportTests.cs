using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Api.Services.UserVoices;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.Speech;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Jiten.Tests.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class SpeechClipReportTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private const int WordId = 9_410_001;
    private const string Surface = "視線";
    private const string Reading = "しせん";
    private const string SentenceText = "視線を強く前へ向ける。";
    private const string LiveVoice = "r01";
    private const string QuietVoice = "r02";

    private long _sentenceId;

    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        if (!await db.JMDictWords.AnyAsync(w => w.WordId == WordId))
        {
            db.JMDictWords.Add(new JmDictWord { WordId = WordId, PartsOfSpeech = ["n"], PitchAccents = [0] });
            db.WordForms.Add(new JmDictWordForm
            {
                WordId = WordId, ReadingIndex = 0, Text = Surface, RubyText = "視線[しせん]", FormType = JmDictFormType.KanjiForm
            });
            db.WordForms.Add(new JmDictWordForm
            {
                WordId = WordId, ReadingIndex = 1, Text = Reading, RubyText = Reading, FormType = JmDictFormType.KanaForm
            });
            db.Lookups.Add(new JmDictLookup { WordId = WordId, LookupKey = Surface });
            db.Lookups.Add(new JmDictLookup { WordId = WordId, LookupKey = Reading });
        }

        var sentence = await db.ExampleSentences.FirstOrDefaultAsync(e => e.Text == SentenceText);
        if (sentence == null)
        {
            var deck = new Deck { OriginalTitle = "Clip report test deck", MediaType = MediaType.Novel };
            db.Decks.Add(deck);
            await db.SaveChangesAsync();
            sentence = new ExampleSentence { DeckId = deck.DeckId, Text = SentenceText, Tokens = [], WordKeys = [] };
            db.ExampleSentences.Add(sentence);
            await db.SaveChangesAsync();
        }
        _sentenceId = sentence.SentenceId;

        foreach (var voice in new[] { LiveVoice, QuietVoice })
        {
            if (!await db.SpeechVoices.AnyAsync(v => v.Id == voice))
                db.SpeechVoices.Add(TestSpeechVoices.Create(voice, SpeechVoiceTier.Free, true, true));
        }

        await db.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<SpeechVoiceCatalog>().Invalidate();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<string> WordHashAsync()
    {
        using var scope = factory.Services.CreateScope();
        var facts = await scope.ServiceProvider.GetRequiredService<ITtsService>().GetWordSpeechFactsAsync(WordId, 0, CancellationToken.None);
        return WorkerSpeechService.WordHash(facts);
    }

    private async Task StoreClipAsync(string voice, SpeechClipKind kind, string hash)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        if (await db.SpeechClips.AnyAsync(c => c.VoiceId == voice && c.Kind == kind && c.Hash == hash)) return;

        db.SpeechClips.Add(new SpeechClip
        {
            VoiceId = voice, Kind = kind, Hash = hash, RecipeVersion = "stub-1", WorkerId = JitenWebApplicationFactory.WorkerId,
            CreatedAt = DateTime.UtcNow, ByteSize = 2
        });
        await db.SaveChangesAsync();
    }

    private HttpRequestMessage WordReport(string voice, string? userId = TestUsers.UserA)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/tts/report")
            .WithJsonContent(new { kind = "word", wordId = WordId, readingIndex = 0, voice });
        if (userId != null) request.WithUser(userId);
        return request;
    }

    private async Task<JsonElement> LeaseAsync(string voice, int waitSeconds)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/worker/lease").WithWorker()
            .WithJsonContent(new { capabilities = new[] { "speech" }, voices = new[] { voice }, max = 1, waitSeconds });
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobs");
    }

    private Task<HttpResponseMessage> PostResultAsync(string jobId, byte[] audio)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/worker/jobs/{Uri.EscapeDataString(jobId)}/result").WithWorker();
        request.Content = new ByteArrayContent(audio);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/ogg");
        request.Headers.Add("X-Recipe-Version", "stub-1");
        return _client.SendAsync(request);
    }

    private async Task<JsonElement> OpenReportsAsync()
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/speech-reports").WithAdmin());
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items");
    }

    [Fact]
    public async Task Report_NeedsASignedInSessionAndRefusesApiKeys()
    {
        (await _client.SendAsync(WordReport(LiveVoice, userId: null))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var withKey = WordReport(LiveVoice, TestUsers.UserB);
        withKey.Headers.Add("X-Test-ApiKey", "1");
        (await _client.SendAsync(withKey)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Report_OfALegacyVoiceOrAClipNeverStored_ChangesNothing()
    {
        (await _client.SendAsync(WordReport("female", TestUsers.UserB))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var unstored = new HttpRequestMessage(HttpMethod.Post, "/api/tts/report").WithUser(TestUsers.UserB)
            .WithJsonContent(new { kind = "sentence", sentenceId = _sentenceId, voice = LiveVoice });
        (await _client.SendAsync(unstored)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Report_RegeneratesTheClipAtOnceAndTheAdminCanCompareAndRestore()
    {
        var hash = await WordHashAsync();
        await StoreClipAsync(LiveVoice, SpeechClipKind.Word, hash);
        (await LeaseAsync(LiveVoice, waitSeconds: 0)).GetArrayLength().Should().Be(0);

        var leaseTask = LeaseAsync(LiveVoice, waitSeconds: 10);
        var reportTask = _client.SendAsync(WordReport(LiveVoice));

        var job = (await leaseTask)[0];
        var jobId = job.GetProperty("id").GetString()!;
        jobId.Should().Be($"{LiveVoice}.w.{hash}.t1");
        job.GetProperty("payload").GetProperty("take").GetInt32().Should().Be(1);
        job.GetProperty("payload").GetProperty("text").GetString().Should().Be(Surface);

        var retake = TestOpus.Create(0.4, sampleRate: 48000, silent: true);
        (await PostResultAsync(jobId, retake)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var report = await reportTask;
        report.StatusCode.Should().Be(HttpStatusCode.OK);
        report.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await report.Content.ReadAsByteArrayAsync()).Should().Equal(retake);

        var cdn = factory.Services.GetRequiredService<StubCdnService>();
        var clipPath = $"tts/{LiveVoice}/w/{hash}.opus";
        for (var i = 0; i < 50 && !cdn.Uploads.Any(u => u.FileName == clipPath); i++) await Task.Delay(100);
        cdn.Uploads.Should().Contain(u => u.FileName == clipPath && u.File.SequenceEqual(retake));

        var listed = (await OpenReportsAsync()).EnumerateArray().Single(r => r.GetProperty("voice").GetString() == LiveVoice);
        listed.GetProperty("kind").GetString().Should().Be("word");
        listed.GetProperty("text").GetString().Should().Be($"{Surface} ({Reading})");
        listed.GetProperty("take").GetInt32().Should().Be(1);
        listed.GetProperty("currentUrl").GetString().Should().Be($"https://cdn.test/{clipPath}");
        var beforePath = listed.GetProperty("beforeUrl").GetString()!["https://cdn.test/".Length..];
        beforePath.Should().StartWith("tts/reports/").And.EndWith(".opus");
        var before = cdn.Uploads.Single(u => u.FileName == beforePath).File;

        var id = listed.GetProperty("id").GetInt32();
        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/admin/speech-reports/{id}/restore").WithAdmin()))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        cdn.Uploads.Last(u => u.FileName == clipPath).File.Should().Equal(before);
        cdn.Purges.Should().Contain($"https://cdn.test/{clipPath}");

        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/admin/speech-reports/{id}/review").WithAdmin()))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await OpenReportsAsync()).EnumerateArray().Should().NotContain(r => r.GetProperty("id").GetInt32() == id);
    }

    [Fact]
    public async Task SentenceReport_WithNoLiveWorker_QueuesARetakeThatCarriesTheReading()
    {
        var hash = SpeechClipLocation.Hash(SpeechClipKind.Sentence, SentenceText);
        await StoreClipAsync(QuietVoice, SpeechClipKind.Sentence, hash);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/tts/report").WithUser(TestUsers.UserA)
            .WithJsonContent(new { kind = "sentence", sentenceId = _sentenceId, voice = QuietVoice });
        (await _client.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        var job = (await LeaseAsync(QuietVoice, waitSeconds: 0))[0];
        job.GetProperty("id").GetString().Should().Be($"{QuietVoice}.s.{hash}.t1");
        var payload = job.GetProperty("payload");
        payload.GetProperty("text").GetString().Should().Be(SentenceText);
        payload.GetProperty("take").GetInt32().Should().Be(1);
        payload.GetProperty("reading").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task OwnVoiceReport_QueuesARetakeForTheOwnerAndStaysOutOfAdminReach()
    {
        const string owner = TestUsers.UserB;
        var hash = await WordHashAsync();
        int key;
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var code = new PromoCode { Code = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), DurationDays = 5, GrantsFullTier = false };
            userDb.PromoCodes.Add(code);
            await userDb.SaveChangesAsync();
            userDb.UserPromoCredits.Add(new UserPromoCredit
            {
                UserId = owner, PromoCodeId = code.CodeId, GrantsFullTier = false, RemainingDays = 5, GrantedAt = DateTime.UtcNow
            });
            var voice = new UserVoice { UserId = owner, Name = "Mine", ClipCount = 2, Number = 41, KeptAt = DateTime.UtcNow, ConsentedAt = DateTime.UtcNow };
            userDb.UserVoices.Add(voice);
            await userDb.SaveChangesAsync();
            key = voice.UserVoiceId;
            scope.ServiceProvider.GetRequiredService<IJitenPlusService>().InvalidateTier(owner);
        }

        var voiceId = UserVoiceIds.Format(key);
        var cdn = factory.Services.GetRequiredService<StubCdnService>();
        await cdn.UploadFile([1, 2, 3], SpeechClipLocation.UserVoicePath(owner, key, SpeechClipKind.Word, hash), secure: true);
        await StoreClipAsync(voiceId, SpeechClipKind.Word, hash);
        int reportsBefore;
        lock (cdn.Uploads) reportsBefore = cdn.Uploads.Count(u => u.FileName.StartsWith("tts/reports/"));

        (await _client.SendAsync(WordReport(voiceId, TestUsers.UserA))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(WordReport(voiceId, owner))).StatusCode.Should().Be(HttpStatusCode.Accepted);

        var job = (await LeaseAsync(UserVoiceIds.QueueVoice, waitSeconds: 0))[0];
        job.GetProperty("id").GetString().Should().Be($"{voiceId}.w.{hash}.t1");
        var payload = job.GetProperty("payload");
        payload.GetProperty("take").GetInt32().Should().Be(1);
        payload.GetProperty("reference").GetProperty("voice").GetInt32().Should().Be(key);
        payload.GetProperty("reference").GetProperty("number").GetInt32().Should().Be(41);

        lock (cdn.Uploads) cdn.Uploads.Count(u => u.FileName.StartsWith("tts/reports/")).Should().Be(reportsBefore);
        (await OpenReportsAsync()).EnumerateArray().Should().NotContain(r => r.GetProperty("voice").GetString() == voiceId);

        int reportId;
        using (var scope = factory.Services.CreateScope())
            reportId = await scope.ServiceProvider.GetRequiredService<JitenDbContext>().SpeechClipReports
                                  .Where(r => r.VoiceId == voiceId).Select(r => r.Id).SingleAsync();
        foreach (var action in new[] { "regenerate", "restore", "review" })
            (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/admin/speech-reports/{reportId}/{action}").WithAdmin()))
                .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DailyLimit_CountsDistinctClipsAndCapsRepeatsOfOneClip()
    {
        var hash = await WordHashAsync();
        var seeded = new[] { TestUsers.UserA, TestUsers.Admin }.SelectMany(user =>
            Enumerable.Range(0, SpeechClipReportService.DailyClipLimit).Select(i => new SpeechClipReport
            {
                VoiceId = QuietVoice, Kind = SpeechClipKind.Word, Hash = i == 0 ? hash : $"limit{i:D4}", UserId = user,
                Text = "x", PayloadJson = "{}", Take = 1, BeforePath = "tts/reports/limit.opus", CreatedAt = DateTime.UtcNow
            })).ToList();
        seeded.AddRange(Enumerable.Range(0, SpeechClipReportService.DailyReportsPerClip - 1).Select(_ => new SpeechClipReport
        {
            VoiceId = QuietVoice, Kind = SpeechClipKind.Word, Hash = "limit0001", UserId = TestUsers.UserA,
            Text = "x", PayloadJson = "{}", Take = 1, BeforePath = "tts/reports/limit.opus", CreatedAt = DateTime.UtcNow
        }));
        var repeated = SpeechClipLocation.Hash(SpeechClipKind.Sentence, SentenceText);
        seeded.AddRange(Enumerable.Range(0, SpeechClipReportService.DailyReportsPerClip).Select(_ => new SpeechClipReport
        {
            VoiceId = QuietVoice, Kind = SpeechClipKind.Sentence, Hash = repeated, UserId = TestUsers.UserA,
            Text = "x", PayloadJson = "{}", Take = 1, BeforePath = "tts/reports/limit.opus", CreatedAt = DateTime.UtcNow
        }));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.SpeechClipReports.AddRange(seeded);
            await db.SaveChangesAsync();
        }

        try
        {
            (await _client.SendAsync(WordReport(LiveVoice))).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
            (await _client.SendAsync(WordReport(QuietVoice))).StatusCode.Should().Be(HttpStatusCode.Conflict);
            var tenthRepeat = new HttpRequestMessage(HttpMethod.Post, "/api/tts/report").WithUser(TestUsers.UserA)
                .WithJsonContent(new { kind = "sentence", sentenceId = _sentenceId, voice = QuietVoice });
            (await _client.SendAsync(tenthRepeat)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
            var asAdmin = new HttpRequestMessage(HttpMethod.Post, "/api/tts/report").WithAdmin()
                .WithJsonContent(new { kind = "sentence", sentenceId = _sentenceId, voice = LiveVoice });
            (await _client.SendAsync(asAdmin)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.SpeechClipReports.RemoveRange(db.SpeechClipReports.Where(r => r.BeforePath == "tts/reports/limit.opus"));
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Summary_CountsOpenReportsAndSeesTheWorker()
    {
        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/speech-reports/summary").WithUser(TestUsers.UserA)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        const string voice = "r03";
        const string beforePath = "tts/reports/summary.opus";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.SpeechVoices.Add(TestSpeechVoices.Create(voice, SpeechVoiceTier.Free, true, true));
            db.SpeechClipReports.Add(new SpeechClipReport
            {
                VoiceId = voice, Kind = SpeechClipKind.Word, Hash = "summary0001", UserId = TestUsers.UserB,
                Text = "x", PayloadJson = "{}", Take = 1, BeforePath = beforePath, CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await StoreClipAsync(voice, SpeechClipKind.Word, "summary0001");
        await LeaseAsync(voice, 0);

        try
        {
            var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/speech-reports/summary").WithAdmin());
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var summary = await response.Content.ReadFromJsonAsync<JsonElement>();

            summary.GetProperty("workerLive").GetBoolean().Should().BeTrue();
            summary.GetProperty("openReports").GetInt32().Should().BeGreaterThan(0);
            summary.GetProperty("reportsLast24Hours").GetInt32().Should().BeGreaterThan(0);
            summary.GetProperty("clipsLast24Hours").GetInt32().Should().BeGreaterThan(0);
            summary.GetProperty("requestedClipsWaiting").GetInt64().Should().BeGreaterThanOrEqualTo(0);
            summary.GetProperty("bulkClipsWaiting").GetInt64().Should().BeGreaterThanOrEqualTo(0);
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.SpeechClipReports.RemoveRange(db.SpeechClipReports.Where(r => r.BeforePath == beforePath));
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task AdminQueue_IsClosedToOrdinaryUsers()
    {
        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/speech-reports").WithUser(TestUsers.UserA)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.Speech;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Jiten.Tests.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class WorkerSpeechTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private const int WordId = 9_400_001;
    private const string Surface = "食べる";
    private const string Reading = "たべる";
    private const string SentenceText = "毎朝パンを食べる。";
    private const string CustomSentenceText = "夜に**食べる**のは好きだ。";

    private long _sentenceId;
    private int _customSentenceId;
    private int _otherUsersSentenceId;

    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();

        if (!await db.JMDictWords.AnyAsync(w => w.WordId == UsuallyKanaWordId))
        {
            SeedKanaUsageWord(db, UsuallyKanaWordId, "迄", "まで", kanjiObserved: 0.000001, kanaObserved: 0.0017);
            SeedKanaUsageWord(db, EverydayKanjiWordId, "下さる", "くださる", kanjiObserved: 0.00014, kanaObserved: 0.00079);
            SeedKanaUsageWord(db, UnobservedWordId, "此れ", "これ", kanjiObserved: 0, kanaObserved: 0);
            db.JMDictWords.Add(new JmDictWord { WordId = KanaOnlyWordId, PartsOfSpeech = ["adv"] });
            db.WordForms.Add(new JmDictWordForm { WordId = KanaOnlyWordId, ReadingIndex = 0, Text = "ちょっと", RubyText = "ちょっと", FormType = JmDictFormType.KanaForm });
        }

        if (!await db.JMDictWords.AnyAsync(w => w.WordId == WordId))
        {
            db.JMDictWords.Add(new JmDictWord { WordId = WordId, PartsOfSpeech = ["v1"], PitchAccents = [2] });
            db.WordForms.Add(new JmDictWordForm
            {
                WordId = WordId, ReadingIndex = 0, Text = Surface, RubyText = "食[た]べる", FormType = JmDictFormType.KanjiForm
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
            var deck = new Deck { OriginalTitle = "Speech test deck", MediaType = MediaType.Novel };
            db.Decks.Add(deck);
            await db.SaveChangesAsync();
            sentence = new ExampleSentence { DeckId = deck.DeckId, Text = SentenceText, Tokens = [], WordKeys = [] };
            db.ExampleSentences.Add(sentence);
            await db.SaveChangesAsync();
        }
        _sentenceId = sentence.SentenceId;

        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        foreach (var owner in new[] { TestUsers.UserA, TestUsers.UserB })
        {
            if (!await userDb.UserExampleSentences.AnyAsync(e => e.UserId == owner && e.Text == CustomSentenceText))
                userDb.UserExampleSentences.Add(new UserExampleSentence { UserId = owner, WordId = WordId, Text = CustomSentenceText });
        }
        await userDb.SaveChangesAsync();
        _customSentenceId = await userDb.UserExampleSentences.Where(e => e.UserId == TestUsers.UserA && e.Text == CustomSentenceText)
                                        .Select(e => e.UserExampleSentenceId).FirstAsync();
        _otherUsersSentenceId = await userDb.UserExampleSentences.Where(e => e.UserId == TestUsers.UserB && e.Text == CustomSentenceText)
                                            .Select(e => e.UserExampleSentenceId).FirstAsync();

        foreach (var voice in new[]
                 {
                     Voice("f08"), Voice("m06"), Voice("f06"), Voice("m08"), Voice("m09"), Voice("c01"),
                     Voice("pw1"), Voice("pw2"), Voice("pw3"), Voice("pw4"),
                     Voice("p01", tier: SpeechVoiceTier.Plus), Voice("off1", enabled: false),
                     Voice("s01", words: false)
                 })
        {
            if (!await db.SpeechVoices.AnyAsync(v => v.Id == voice.Id)) db.SpeechVoices.Add(voice);
        }

        await db.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<SpeechVoiceCatalog>().Invalidate();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private const int UsuallyKanaWordId = 9_400_002;
    private const int EverydayKanjiWordId = 9_400_003;
    private const int UnobservedWordId = 9_400_004;
    private const int KanaOnlyWordId = 9_400_005;

    private static void SeedKanaUsageWord(JitenDbContext db, int wordId, string kanji, string kana, double kanjiObserved, double kanaObserved)
    {
        db.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["prt"] });
        db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 0, Text = kanji, RubyText = $"{kanji}[{kana}]", FormType = JmDictFormType.KanjiForm });
        db.WordForms.Add(new JmDictWordForm { WordId = wordId, ReadingIndex = 1, Text = kana, RubyText = kana, FormType = JmDictFormType.KanaForm });
        db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 0, EnglishMeanings = ["meaning"], PartsOfSpeech = ["prt"], Misc = ["uk"] });
        db.Definitions.Add(new JmDictDefinition { WordId = wordId, SenseIndex = 1, EnglishMeanings = ["other"], PartsOfSpeech = ["prt"] });
        db.WordFormFrequencies.Add(new JmDictWordFormFrequency { WordId = wordId, ReadingIndex = 0, FrequencyRank = 10, ObservedFrequency = kanjiObserved });
        db.WordFormFrequencies.Add(new JmDictWordFormFrequency { WordId = wordId, ReadingIndex = 1, FrequencyRank = 5, ObservedFrequency = kanaObserved });
    }

    private static SpeechVoice Voice(string id, SpeechVoiceTier tier = SpeechVoiceTier.Free, bool enabled = true, bool words = true) =>
        TestSpeechVoices.Create(id, tier, enabled, words);

    private static HttpRequestMessage WorkerRequest(HttpMethod method, string url, string token = JitenWebApplicationFactory.WorkerToken) =>
        new HttpRequestMessage(method, url).WithWorker(token);

    private async Task<JsonElement> LeaseAsync(string voice, int waitSeconds, string token = JitenWebApplicationFactory.WorkerToken, int max = 1)
    {
        var request = WorkerRequest(HttpMethod.Post, "/api/worker/lease", token)
            .WithJsonContent(new { capabilities = new[] { "speech" }, voices = new[] { voice }, max, waitSeconds });
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobs");
    }

    private Task<HttpResponseMessage> PostResultAsync(string jobId, byte[] audio, string token = JitenWebApplicationFactory.WorkerToken)
    {
        var request = WorkerRequest(HttpMethod.Post, $"/api/worker/jobs/{Uri.EscapeDataString(jobId)}/result", token);
        request.Content = new ByteArrayContent(audio);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/ogg");
        request.Headers.Add("X-Recipe-Version", "stub-1");
        return _client.SendAsync(request);
    }

    private Task<HttpResponseMessage> GetWordAudioAsync(string voice, string? userId = TestUsers.UserA)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/tts/word/{WordId}/0?voice={voice}");
        if (userId != null) request.WithUser(userId);
        return _client.SendAsync(request);
    }

    private static string ExpectedWordHash(string voice) =>
        WorkerSpeechService.ForWord(voice, new WordSpeechFacts(Surface, Reading, true, false, 2)).Hash;

    [Fact]
    public async Task LiveWorker_GeneratesTheClipAndTheWaitingRequestGetsItsBytes()
    {
        (await LeaseAsync("f08", waitSeconds: 0)).GetArrayLength().Should().Be(0);

        var leaseTask = LeaseAsync("f08", waitSeconds: 10);
        var audioTask = GetWordAudioAsync("f08");

        var jobs = await leaseTask;
        jobs.GetArrayLength().Should().Be(1);
        var job = jobs[0];
        job.GetProperty("kind").GetString().Should().Be("speech.word");
        job.GetProperty("leaseSeconds").GetInt32().Should().Be(30);
        var payload = job.GetProperty("payload");
        payload.GetProperty("voice").GetString().Should().Be("f08");
        payload.GetProperty("text").GetString().Should().Be(Surface);
        payload.GetProperty("reading").GetString().Should().Be(Reading);
        payload.GetProperty("readingUnambiguous").GetBoolean().Should().BeTrue();
        payload.GetProperty("usuallyKana").GetBoolean().Should().BeFalse();
        payload.GetProperty("pitchAccent").GetInt32().Should().Be(2);

        var clip = TestOpus.Create(0.37, sampleRate: 48000, silent: true);
        var jobId = job.GetProperty("id").GetString()!;
        (await PostResultAsync(jobId, clip)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var audio = await audioTask;
        audio.StatusCode.Should().Be(HttpStatusCode.OK);
        audio.Headers.Contains("X-Tts-Fallback").Should().BeFalse();
        (await audio.Content.ReadAsByteArrayAsync()).Should().Equal(clip);

        var hash = ExpectedWordHash("f08");
        SpeechClip? row = null;
        for (var i = 0; i < 50 && row == null; i++)
        {
            await Task.Delay(100);
            using var scope = factory.Services.CreateScope();
            row = await scope.ServiceProvider.GetRequiredService<JitenDbContext>().SpeechClips.AsNoTracking()
                             .FirstOrDefaultAsync(c => c.VoiceId == "f08" && c.Kind == SpeechClipKind.Word && c.Hash == hash);
        }

        row.Should().NotBeNull();
        row!.WorkerId.Should().Be(JitenWebApplicationFactory.WorkerId);
        row.RecipeVersion.Should().Be("stub-1");
        row.ByteSize.Should().Be(clip.Length);
        factory.Services.GetRequiredService<StubCdnService>().Uploads
               .Should().Contain(u => u.FileName == $"tts/f08/w/{hash}.opus" && u.File.SequenceEqual(clip));

        var again = await GetWordAudioAsync("f08");
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        again.Headers.Contains("X-Tts-Fallback").Should().BeFalse();
        (await LeaseAsync("f08", waitSeconds: 0)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task NoLiveWorker_AnswersWithTheFallbackVoiceAndKeepsTheJobQueued()
    {
        var audio = await GetWordAudioAsync("m06", userId: null);

        audio.StatusCode.Should().Be(HttpStatusCode.OK);
        audio.Headers.GetValues("X-Tts-Fallback").Should().Equal("1");
        audio.Headers.CacheControl!.NoStore.Should().BeTrue();

        var jobs = await LeaseAsync("m06", waitSeconds: 0);
        jobs.GetArrayLength().Should().Be(1);
        jobs[0].GetProperty("payload").GetProperty("voice").GetString().Should().Be("m06");
    }

    [Fact]
    public async Task LiveWorkerThatNeverLeases_FallsBackAfterTheDelay()
    {
        (await LeaseAsync("f06", waitSeconds: 0)).GetArrayLength().Should().Be(0);

        var audio = await GetWordAudioAsync("f06");

        audio.StatusCode.Should().Be(HttpStatusCode.OK);
        audio.Headers.GetValues("X-Tts-Fallback").Should().Equal("1");
        (await LeaseAsync("f06", waitSeconds: 0)).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task PermanentFailure_SendsTheWaiterToTheFallbackAtOnce()
    {
        (await LeaseAsync("m09", waitSeconds: 0)).GetArrayLength().Should().Be(0);

        var leaseTask = LeaseAsync("m09", waitSeconds: 10);
        var audioTask = GetWordAudioAsync("m09");
        var jobId = (await leaseTask)[0].GetProperty("id").GetString()!;

        var fail = WorkerRequest(HttpMethod.Post, $"/api/worker/jobs/{Uri.EscapeDataString(jobId)}/fail")
            .WithJsonContent(new { retryable = false, reason = "unsupported text" });
        (await _client.SendAsync(fail)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var failedAt = System.Diagnostics.Stopwatch.StartNew();

        var audio = await audioTask;
        failedAt.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        audio.StatusCode.Should().Be(HttpStatusCode.OK);
        audio.Headers.GetValues("X-Tts-Fallback").Should().Equal("1");
        (await LeaseAsync("m09", waitSeconds: 0)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task RequesterOverTheCap_GetsTheFallbackInsteadOfAnError()
    {
        const string guestIp = "203.0.113.7";
        var queue = factory.Services.GetRequiredService<IWorkerJobQueue>();
        var guest = new WorkerRequester(guestIp, RequesterTier.Guest);
        for (var i = 0; i < 5; i++)
            (await queue.EnqueueAsync(WorkerSpeechService.ForSentence("zz", $"cap {i}").ToSpec(), WorkerJobClass.Soon, guest))
                .Should().Be(EnqueueOutcome.Created);
        (await LeaseAsync("c01", waitSeconds: 0)).GetArrayLength().Should().Be(0);

        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/tts/word/{WordId}/0?voice=c01");
        request.Headers.Add("X-Forwarded-For", guestIp);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var audio = await _client.SendAsync(request);

        elapsed.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        audio.StatusCode.Should().Be(HttpStatusCode.OK);
        audio.Headers.GetValues("X-Tts-Fallback").Should().Equal("1");
        (await LeaseAsync("c01", waitSeconds: 0)).GetArrayLength().Should().Be(0);
    }

    private async Task<List<string>> PrewarmAsync(object[] items, string? userId = TestUsers.UserA, string? forwardedFor = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/tts/prewarm").WithJsonContent(new { items });
        if (userId != null) request.WithUser(userId);
        if (forwardedFor != null) request.Headers.Add("X-Forwarded-For", forwardedFor);
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("status").GetString()!).ToList();
    }

    [Fact]
    public async Task Prewarm_QueuesEligibleItemsInTheSoonClassAndSkipsTheRest()
    {
        var statuses = await PrewarmAsync(
        [
            new { kind = "word", wordId = WordId, readingIndex = 0, voice = "pw1" },
            new { kind = "sentence", sentenceId = _sentenceId, voice = "pw1" },
            new { kind = "customSentence", id = _customSentenceId, voice = "pw1" },
            new { kind = "customSentence", id = _otherUsersSentenceId, voice = "pw1" },
            new { kind = "word", wordId = 9_999_999, readingIndex = 0, voice = "pw1" },
            new { kind = "word", wordId = WordId, readingIndex = 0, voice = "female" },
            new { kind = "word", wordId = WordId, readingIndex = 0, voice = "p01" },
            new { kind = "word", wordId = WordId, readingIndex = 0, voice = "off1" },
            new { kind = "word", wordId = WordId, readingIndex = 0, voice = "s01" },
            new { kind = "word", voice = "pw1" },
            new { kind = "image", id = 1, voice = "pw1" },
            "not an item"
        ]);

        statuses.Should().Equal("queued", "queued", "queued", "skipped", "skipped", "skipped", "skipped", "skipped", "skipped", "skipped",
                                "skipped", "skipped");

        var leased = await LeaseAsync("pw1", waitSeconds: 0, max: 10);
        leased.EnumerateArray().Select(j => j.GetProperty("id").GetString()).Should().Equal(
        [
            WorkerSpeechService.ForWord("pw1", new WordSpeechFacts(Surface, Reading, true, false, 2)).JobId,
            WorkerSpeechService.ForSentence("pw1", SentenceText).JobId,
            WorkerSpeechService.ForSentence("pw1", "夜に食べるのは好きだ。").JobId
        ]);
        (await LeaseAsync("female", waitSeconds: 0)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Prewarm_ReportsIndexedAndParkedClipsAsCached()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.SpeechClips.Add(new SpeechClip
            {
                VoiceId = "pw2", Kind = SpeechClipKind.Word, Hash = ExpectedWordHash("pw2"), RecipeVersion = "r1", WorkerId = "w",
                CreatedAt = DateTime.UtcNow, ByteSize = 10
            });
            await db.SaveChangesAsync();
        }

        var queue = factory.Services.GetRequiredService<IWorkerJobQueue>();
        var sentence = WorkerSpeechService.ForSentence("pw2", SentenceText);
        await queue.EnqueueAsync(sentence.ToSpec(), WorkerJobClass.Waiting, null);
        await queue.LeaseAsync("w", ["pw2"], 1);
        await queue.CompleteAsync(sentence.JobId, "w", [1, 2, 3]);

        var statuses = await PrewarmAsync(
        [
            new { kind = "word", wordId = WordId, readingIndex = 1, voice = "pw2" },
            new { kind = "sentence", sentenceId = _sentenceId, voice = "pw2" },
            new { kind = "customSentence", id = _customSentenceId, voice = "pw2" }
        ]);

        statuses.Should().Equal("cached", "cached", "queued");
    }

    [Fact]
    public async Task Prewarm_ForAGuest_SkipsCustomSentencesAndRespectsTheCap()
    {
        const string guestIp = "203.0.113.9";
        var queue = factory.Services.GetRequiredService<IWorkerJobQueue>();

        var first = await PrewarmAsync(
        [
            new { kind = "word", wordId = WordId, readingIndex = 0, voice = "pw3" },
            new { kind = "customSentence", id = _customSentenceId, voice = "pw3" }
        ], userId: null, forwardedFor: guestIp);
        first.Should().Equal("queued", "skipped");

        var guest = new WorkerRequester(guestIp, RequesterTier.Guest);
        for (var i = 0; i < 4; i++)
            await queue.EnqueueAsync(WorkerSpeechService.ForSentence("zz", $"guest {i}").ToSpec(), WorkerJobClass.Soon, guest);

        var capped = await PrewarmAsync([new { kind = "sentence", sentenceId = _sentenceId, voice = "pw3" }], userId: null, forwardedFor: guestIp);
        capped.Should().Equal("skipped");
    }

    [Fact]
    public async Task Prewarm_RejectsOversizedBatchesAndAcceptsEmptyOnes()
    {
        var thirteen = Enumerable.Range(0, 13).Select(_ => (object)new { kind = "word", wordId = WordId, readingIndex = 0, voice = "pw4" }).ToArray();
        var tooMany = new HttpRequestMessage(HttpMethod.Post, "/api/tts/prewarm").WithUser(TestUsers.UserA).WithJsonContent(new { items = thirteen });
        (await _client.SendAsync(tooMany)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await PrewarmAsync([])).Should().BeEmpty();
        (await LeaseAsync("pw4", waitSeconds: 0)).GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData(UsuallyKanaWordId, true, "迄")]
    [InlineData(EverydayKanjiWordId, false, "下さる")]
    [InlineData(UnobservedWordId, true, "此れ")]
    [InlineData(KanaOnlyWordId, true, "ちょっと")]
    [InlineData(WordId, false, Surface)]
    public async Task WordFacts_FlagUsuallyKanaFromTheMarkingGatedByObservedUse(int wordId, bool usuallyKana, string text)
    {
        var tts = factory.Services.GetRequiredService<ITtsService>();
        var forms = new List<(int WordId, int ReadingIndex)> { (wordId, 0), (wordId, 1) };

        var facts = await tts.GetWordSpeechFactsAsync(forms, CancellationToken.None);

        foreach (var form in facts.Values)
        {
            form.UsuallyKana.Should().Be(usuallyKana);
            form.Text.Should().Be(text);
        }
        facts.Should().ContainKey((wordId, 0));
    }

    [Fact]
    public async Task UsuallyKana_ReachesThePayloadAndChangesTheClip()
    {
        var facts = await factory.Services.GetRequiredService<ITtsService>().GetWordSpeechFactsAsync(UsuallyKanaWordId, 0, CancellationToken.None);
        var job = WorkerSpeechService.ForWord("pw1", facts);

        JsonDocument.Parse(job.PayloadJson).RootElement.GetProperty("usuallyKana").GetBoolean().Should().BeTrue();
        job.Hash.Should().NotBe(WorkerSpeechService.ForWord("pw1", facts with { UsuallyKana = false }).Hash);
    }

    [Fact]
    public async Task WorkerEndpoints_RejectUnknownTokens()
    {
        var bad = WorkerRequest(HttpMethod.Post, "/api/worker/lease", "nope").WithJsonContent(new { voices = new[] { "f08" } });
        (await _client.SendAsync(bad)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var none = new HttpRequestMessage(HttpMethod.Post, "/api/worker/jobs/x/fail").WithJsonContent(new { retryable = true });
        (await _client.SendAsync(none)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ResultEndpoints_EnforceTheLeaseAndValidateTheAudio()
    {
        var queue = factory.Services.GetRequiredService<IWorkerJobQueue>();
        var spec = WorkerSpeechService.ForSentence("m08", "テストの文です。");
        await queue.EnqueueAsync(spec.ToSpec(), WorkerJobClass.Soon, null);

        var jobs = await LeaseAsync("m08", waitSeconds: 0);
        var jobId = jobs[0].GetProperty("id").GetString()!;
        jobs[0].GetProperty("kind").GetString().Should().Be("speech.sentence");
        jobs[0].GetProperty("payload").GetProperty("text").GetString().Should().Be("テストの文です。");

        (await PostResultAsync(jobId, TestOpus.Create(0.5), JitenWebApplicationFactory.OtherWorkerToken))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await PostResultAsync("m08.s.missing", TestOpus.Create(0.5))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await PostResultAsync(jobId, "not audio"u8.ToArray())).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var requeued = await LeaseAsync("m08", waitSeconds: 0);
        requeued[0].GetProperty("id").GetString().Should().Be(jobId);

        var extend = WorkerRequest(HttpMethod.Post, $"/api/worker/jobs/{jobId}/extend").WithJsonContent(new { leaseSeconds = 30 });
        (await _client.SendAsync(extend)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var fail = WorkerRequest(HttpMethod.Post, $"/api/worker/jobs/{jobId}/fail").WithJsonContent(new { retryable = false, reason = "test" });
        (await _client.SendAsync(fail)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await queue.GetStateAsync(jobId)).Should().Be(WorkerJobState.None);

        var extendGone = WorkerRequest(HttpMethod.Post, $"/api/worker/jobs/{jobId}/extend").WithJsonContent(new { leaseSeconds = 30 });
        (await _client.SendAsync(extendGone)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task PlusVoice_IsForbiddenWithoutTheEntitlement()
    {
        (await GetWordAudioAsync("p01")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await GetWordAudioAsync("p01", userId: null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PlusVoice_SampleIsOpenToEveryTier()
    {
        (await LeaseAsync("p01", waitSeconds: 0)).GetArrayLength().Should().Be(0);

        var leaseTask = LeaseAsync("p01", waitSeconds: 10);
        var sampleTask = _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/tts/sample/sentence/0?voice=p01"));

        var jobs = await leaseTask;
        jobs.GetArrayLength().Should().Be(1);
        jobs[0].GetProperty("payload").GetProperty("text").GetString().Should().Be(TtsSamples.Sentences[0]);
        var clip = TestOpus.Create(0.5);
        (await PostResultAsync(jobs[0].GetProperty("id").GetString()!, clip)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var sample = await sampleTask;
        sample.StatusCode.Should().Be(HttpStatusCode.OK);
        (await sample.Content.ReadAsByteArrayAsync()).Should().Equal(clip);
    }

    [Fact]
    public async Task Sample_OfASwitchedOffVoice_AnswersLikeAnUnknownId()
    {
        var hidden = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/tts/sample/sentence/0?voice=off1"));
        var unknown = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/tts/sample/sentence/0?voice=nosuchvoice"));

        hidden.StatusCode.Should().Be(unknown.StatusCode);
        (await hidden.Content.ReadAsByteArrayAsync()).Should().Equal(await unknown.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Sample_WithNoWorker_Answers503InsteadOfALegacyVoice()
    {
        var sample = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/tts/sample/sentence/0?voice=m08"));

        sample.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        sample.Headers.Contains("X-Tts-Fallback").Should().BeFalse();
    }

    [Fact]
    public async Task DisabledVoice_PlaysItsFallbackWithoutQueueing()
    {
        var audio = await GetWordAudioAsync("off1");

        audio.StatusCode.Should().Be(HttpStatusCode.OK);
        audio.Headers.GetValues("X-Tts-Fallback").Should().Equal("1");
        (await LeaseAsync("off1", waitSeconds: 0)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task SentenceOnlyVoice_RejectsWordRequests()
    {
        (await GetWordAudioAsync("s01")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task VoiceList_ShowsEnabledVoicesInSortOrderWithTheirGender()
    {
        var voices = (await _client.GetFromJsonAsync<JsonElement>("/api/tts/voices")).EnumerateArray().ToList();
        JsonElement Find(string id) => voices.Single(v => v.GetProperty("id").GetString() == id);

        voices.Select(v => v.GetProperty("id").GetString()).Should().Contain(["f08", "m06", "p01", "s01"]).And.NotContain("off1");
        voices.Select(v => v.GetProperty("id").GetString()!.Length)
              .Should().BeInAscendingOrder("seeded voices take the length of their id as sort order");
        Find("f08").GetProperty("gender").GetString().Should().Be("female");
        Find("m06").GetProperty("gender").GetString().Should().Be("male");
        Find("f08").GetProperty("supportsWords").GetBoolean().Should().BeTrue();
        Find("s01").GetProperty("supportsSentences").GetBoolean().Should().BeTrue();
        Find("p01").GetProperty("requiresPlus").GetBoolean().Should().BeTrue();
        Find("f08").GetProperty("requiresPlus").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task AdminEndpoints_CreateAndUpdateVoices()
    {
        var body = new
        {
            id = "adm1", label = "Admin voice", supportsWords = true, supportsSentences = false, tier = 1, gender = 1,
            legacyFallbackVoice = "male", enabled = true, sortOrder = 9
        };

        var created = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-voices").WithAdmin().WithJsonContent(body));
        created.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);

        var legacyId = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-voices").WithAdmin()
                                                   .WithJsonContent(body with { id = "female" }));
        legacyId.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var noGender = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-voices").WithAdmin()
                                                   .WithJsonContent(new
                                                   {
                                                       id = "adm2", label = "No gender", supportsWords = true, supportsSentences = true,
                                                       tier = 0, legacyFallbackVoice = "male", enabled = true, sortOrder = 1
                                                   }));
        noGender.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var badGender = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-voices").WithAdmin()
                                                    .WithJsonContent(body with { id = "adm3", gender = 7 }));
        badGender.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var forbidden = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-voices").WithUser(TestUsers.UserA)
                                                    .WithJsonContent(body));
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var updated = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/admin/speech-voices/adm1").WithAdmin()
                                                  .WithJsonContent(new
                                                  {
                                                      label = "Renamed", supportsWords = true, supportsSentences = true, tier = 0,
                                                      gender = 0, legacyFallbackVoice = "female2", enabled = false, sortOrder = 3
                                                  }));
        updated.StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/speech-voices").WithAdmin());
        var voice = (await list.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Single(v => v.GetProperty("id").GetString() == "adm1");
        voice.GetProperty("label").GetString().Should().Be("Renamed");
        voice.GetProperty("legacyFallbackVoice").GetString().Should().Be("female2");
        voice.GetProperty("enabled").GetBoolean().Should().BeFalse();
        voice.GetProperty("gender").GetInt32().Should().Be((int)SpeechVoiceGender.Female);
    }
}

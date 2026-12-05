using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Jobs;
using Jiten.Api.Services;
using Jiten.Api.Services.UserVoices;
using Jiten.Core;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.Speech;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Jiten.Tests.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class UserVoiceTests(JitenWebApplicationFactory factory) : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private const string Route = "/api/user/voices";

    private readonly HttpClient _client = factory.CreateClient();
    private StubCdnService Cdn => factory.Services.GetRequiredService<StubCdnService>();

    private List<string> SecureUploads(string prefix)
    {
        lock (Cdn.SecureUploads) return Cdn.SecureUploads.Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).ToList();
    }

    private bool WasDeleted(string path)
    {
        lock (Cdn.Deletions) return Cdn.Deletions.Contains(path);
    }

    private async Task WaitUntilDeleted(params string[] paths)
    {
        for (var i = 0; i < 50 && !paths.All(WasDeleted); i++) await Task.Delay(50);
    }

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserVoices.RemoveRange(userDb.UserVoices);
        userDb.UserPromoCredits.RemoveRange(userDb.UserPromoCredits);
        await userDb.SaveChangesAsync();
        var plus = scope.ServiceProvider.GetRequiredService<IJitenPlusService>();
        plus.InvalidateTier(TestUsers.UserA);
        plus.InvalidateTier(TestUsers.UserB);
        lock (Cdn.Uploads) Cdn.Uploads.Clear();
        lock (Cdn.SecureUploads) Cdn.SecureUploads.Clear();
        lock (Cdn.Deletions) Cdn.Deletions.Clear();
        await MakeTrial(TestUsers.UserA);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task MakeTrial(string userId)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var code = new PromoCode { Code = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), DurationDays = 5, GrantsFullTier = false };
        userDb.PromoCodes.Add(code);
        await userDb.SaveChangesAsync();
        userDb.UserPromoCredits.Add(new UserPromoCredit
        {
            UserId = userId, PromoCodeId = code.CodeId, GrantsFullTier = false, RemainingDays = 5, GrantedAt = DateTime.UtcNow
        });
        await userDb.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<IJitenPlusService>().InvalidateTier(userId);
    }

    private static byte[] Wav(double seconds, int sampleRate = 48000, short channels = 1)
    {
        var samples = (int)(seconds * sampleRate) * channels;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * 2);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * 2);
        writer.Write((short)(channels * 2));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        writer.Write(new byte[samples * 2]);
        return stream.ToArray();
    }

    private Task<HttpResponseMessage> Create(string? userId, string name = "Mine", bool consent = true, params byte[][] clips)
    {
        var content = new MultipartFormDataContent { { new StringContent(name), "name" }, { new StringContent(consent ? "true" : "false"), "consent" } };
        for (var i = 0; i < clips.Length; i++)
        {
            var part = new ByteArrayContent(clips[i]);
            part.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            content.Add(part, "clips", $"{i}.wav");
        }

        var request = new HttpRequestMessage(HttpMethod.Post, Route) { Content = content };
        if (userId != null) request.WithUser(userId);
        return _client.SendAsync(request);
    }

    private async Task<string> CreateOk(string userId = TestUsers.UserA, string name = "Mine")
    {
        var response = await Create(userId, name, true, Wav(6), Wav(6));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string url, string? userId = TestUsers.UserA, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (userId != null) request.WithUser(userId);
        if (body != null) request.WithJsonContent(body);
        return _client.SendAsync(request);
    }

    private async Task<JsonElement> List(string userId = TestUsers.UserA) =>
        await (await Send(HttpMethod.Get, Route, userId)).Content.ReadFromJsonAsync<JsonElement>();

    private static HttpRequestMessage WorkerRequest(HttpMethod method, string url) => new HttpRequestMessage(method, url).WithWorker();

    private async Task<JsonElement> LeaseUserQueue(int waitSeconds)
    {
        var request = WorkerRequest(HttpMethod.Post, "/api/worker/lease")
            .WithJsonContent(new { capabilities = new[] { "speech" }, voices = new[] { UserVoiceIds.QueueVoice }, max = 1, waitSeconds });
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobs");
    }

    [Fact]
    public async Task Create_NeedsAnAccountAndJitenPlus()
    {
        (await Create(null, "Mine", true, Wav(6), Wav(6))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Create(TestUsers.UserB, "Mine", true, Wav(6), Wav(6))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Create_StoresTheRecordingsAsADraft()
    {
        var id = await CreateOk();

        UserVoiceIds.TryParse(id, out var key).Should().BeTrue();
        SecureUploads($"voices/{TestUsers.UserA}/").Should().BeEquivalentTo(
            UserVoiceIds.ReferencePath(TestUsers.UserA, key, 0), UserVoiceIds.ReferencePath(TestUsers.UserA, key, 1));

        var list = await List();
        list.GetProperty("maxVoices").GetInt32().Should().Be(UserVoice.MaxPerUser);
        var voice = list.GetProperty("voices")[0];
        voice.GetProperty("id").GetString().Should().Be(id);
        voice.GetProperty("status").GetString().Should().Be("draft");
        voice.GetProperty("durationSeconds").GetDouble().Should().Be(12);
    }

    [Fact]
    public async Task Create_RefusesWhatItCannotUse()
    {
        (await Create(TestUsers.UserA, "Mine", false, Wav(6), Wav(6))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Create(TestUsers.UserA, "Mine", true)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Create(TestUsers.UserA, " ", true, Wav(6), Wav(6))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Create(TestUsers.UserA, "Mine", true, Wav(4))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Create(TestUsers.UserA, "Mine", true, Wav(25), Wav(25), Wav(25))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Create(TestUsers.UserA, "Mine", true, Wav(12, sampleRate: 44100))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Create(TestUsers.UserA, "Mine", true, Wav(12, channels: 2))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Create(TestUsers.UserA, "Mine", true, "not audio at all, just text"u8.ToArray())).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await List()).GetProperty("voices").GetArrayLength().Should().Be(0);
        lock (Cdn.Uploads) Cdn.Uploads.Should().BeEmpty();
    }

    [Fact]
    public async Task ANewDraft_ReplacesTheEarlierOne_ButNeverAKeptVoice()
    {
        var kept = await CreateOk(name: "Kept");
        (await Send(HttpMethod.Post, $"{Route}/{kept}/activate")).StatusCode.Should().Be(HttpStatusCode.OK);
        var first = await CreateOk(name: "First try");
        var second = await CreateOk(name: "Second try");

        var ids = (await List()).GetProperty("voices").EnumerateArray().Select(v => v.GetProperty("id").GetString()).ToList();
        ids.Should().Equal(kept, second);
        ids.Should().NotContain(first);
    }

    [Fact]
    public async Task Activate_Rename_Delete_AreForTheOwnerOnly()
    {
        var id = await CreateOk();
        UserVoiceIds.TryParse(id, out var key);
        await MakeTrial(TestUsers.UserB);

        (await Send(HttpMethod.Post, $"{Route}/{id}/activate", TestUsers.UserB)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Send(HttpMethod.Put, $"{Route}/{id}", TestUsers.UserB, new { name = "Stolen" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Send(HttpMethod.Delete, $"{Route}/{id}", TestUsers.UserB)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var activated = await (await Send(HttpMethod.Post, $"{Route}/{id}/activate")).Content.ReadFromJsonAsync<JsonElement>();
        activated.GetProperty("status").GetString().Should().Be("active");
        var renamed = await (await Send(HttpMethod.Put, $"{Route}/{id}", body: new { name = "  Evening voice " })).Content.ReadFromJsonAsync<JsonElement>();
        renamed.GetProperty("name").GetString().Should().Be("Evening voice");

        (await Send(HttpMethod.Delete, $"{Route}/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await List()).GetProperty("voices").GetArrayLength().Should().Be(0);
        var recordings = new[] { UserVoiceIds.ReferencePath(TestUsers.UserA, key, 0), UserVoiceIds.ReferencePath(TestUsers.UserA, key, 1) };
        recordings.Should().NotContain(path => WasDeleted(path), "the files are removed by the job, not by the request");
        await RunFileDeletion(key);
        recordings.Should().OnlyContain(path => WasDeleted(path));

        using var scope = factory.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<UserDbContext>().UserVoices.AsNoTracking().SingleAsync(v => v.UserVoiceId == key);
        row.UserId.Should().Be(TestUsers.UserA);
        row.DeletedAt.Should().NotBeNull();
    }

    private async Task RunFileDeletion(int key)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<UserVoiceFileDeletionJob>().Run(key);
    }

    private async Task AddClip(int key, string hash)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        db.SpeechClips.Add(new SpeechClip
        {
            VoiceId = UserVoiceIds.Format(key), Kind = SpeechClipKind.Word, Hash = hash, RecipeVersion = "test", WorkerId = "test",
            CreatedAt = DateTime.UtcNow, ByteSize = 1
        });
        await db.SaveChangesAsync();
    }

    private async Task<List<string>> ClipHashes(int key)
    {
        using var scope = factory.Services.CreateScope();
        var voiceId = UserVoiceIds.Format(key);
        return await scope.ServiceProvider.GetRequiredService<JitenDbContext>().SpeechClips.AsNoTracking()
                          .Where(c => c.VoiceId == voiceId).Select(c => c.Hash).ToListAsync();
    }

    [Fact]
    public async Task FileDeletion_LeavesAVoiceThatIsNotDeletedUntouched()
    {
        var id = await CreateOk();
        UserVoiceIds.TryParse(id, out var key);
        await AddClip(key, "aa");

        await RunFileDeletion(key);
        await RunFileDeletion(key + 1000);

        lock (Cdn.Deletions) Cdn.Deletions.Should().BeEmpty();
        (await ClipHashes(key)).Should().Equal("aa");
    }

    [Fact]
    public async Task FileDeletion_RemovesOnlyTheFilesOfTheDeletedVoice()
    {
        var deleted = await CreateOk();
        UserVoiceIds.TryParse(deleted, out var deletedKey);
        (await Send(HttpMethod.Post, $"{Route}/{deleted}/activate")).StatusCode.Should().Be(HttpStatusCode.OK);
        var kept = await CreateOk(name: "Kept");
        UserVoiceIds.TryParse(kept, out var keptKey);
        await MakeTrial(TestUsers.UserB);
        var other = await CreateOk(TestUsers.UserB);
        UserVoiceIds.TryParse(other, out var otherKey);
        await AddClip(deletedKey, "aa");
        await AddClip(keptKey, "aa");
        await AddClip(otherKey, "aa");
        (await Send(HttpMethod.Delete, $"{Route}/{deleted}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await RunFileDeletion(deletedKey);
        await RunFileDeletion(deletedKey);

        string[] expected =
        [
            UserVoiceIds.ReferencePath(TestUsers.UserA, deletedKey, 0), UserVoiceIds.ReferencePath(TestUsers.UserA, deletedKey, 1),
            SpeechClipLocation.UserVoicePath(TestUsers.UserA, deletedKey, SpeechClipKind.Word, "aa")
        ];
        lock (Cdn.Deletions) Cdn.Deletions.Distinct().Should().BeEquivalentTo(expected);
        (await ClipHashes(deletedKey)).Should().BeEmpty();
        (await ClipHashes(keptKey)).Should().Equal("aa");
        (await ClipHashes(otherKey)).Should().Equal("aa");
    }

    private async Task<UserVoice> Row(string id)
    {
        UserVoiceIds.TryParse(id, out var key);
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserDbContext>().UserVoices.AsNoTracking().SingleAsync(v => v.UserVoiceId == key);
    }

    [Fact]
    public async Task Admin_CanTraceANumberAfterTheVoiceIsDeleted()
    {
        var id = await CreateOk();
        await Send(HttpMethod.Post, $"{Route}/{id}/activate");
        var number = (await Row(id)).Number!.Value;
        await Send(HttpMethod.Delete, $"{Route}/{id}");

        (await Send(HttpMethod.Get, $"/api/admin/user-voices/{number}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var trace = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/admin/user-voices/{number}").WithAdmin());
        trace.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await trace.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("userId").GetString().Should().Be(TestUsers.UserA);
        body.GetProperty("deletedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task ANumber_IsGivenOnlyWhenAVoiceIsKept()
    {
        var discarded = await CreateOk(name: "First try");
        var replaced = await CreateOk(name: "Second try");
        var kept = await CreateOk(name: "Third try");
        (await Row(kept)).Number.Should().BeNull();

        (await Send(HttpMethod.Post, $"{Route}/{kept}/activate")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Send(HttpMethod.Post, $"{Route}/{kept}/activate")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Row(discarded)).Number.Should().BeNull();
        (await Row(replaced)).Number.Should().BeNull();
        var row = await Row(kept);
        row.Number.Should().Be(1);
        row.KeptAt.Should().NotBeNull();

        var next = await CreateOk(name: "Another");
        await Send(HttpMethod.Post, $"{Route}/{next}/activate");
        (await Row(next)).Number.Should().Be(2);
    }

    [Fact]
    public async Task KeepingVoices_IsLimitedPerMonth_EvenAfterDeletingThem()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            for (var i = 1; i <= UserVoice.MaxKeptPerMonth; i++)
                userDb.UserVoices.Add(new UserVoice
                {
                    UserId = TestUsers.UserA, Name = $"Old {i}", ClipCount = 1, Number = i,
                    KeptAt = DateTime.UtcNow.AddDays(-1), DeletedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow.AddDays(-1)
                });
            await userDb.SaveChangesAsync();
        }

        var id = await CreateOk();
        var refused = await Send(HttpMethod.Post, $"{Route}/{id}/activate");
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Row(id)).Number.Should().BeNull();

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var oldest = await userDb.UserVoices.SingleAsync(v => v.Number == 1);
            oldest.KeptAt = DateTime.UtcNow.AddDays(-31);
            await userDb.SaveChangesAsync();
        }

        (await Send(HttpMethod.Post, $"{Route}/{id}/activate")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Row(id)).Number.Should().Be(UserVoice.MaxKeptPerMonth + 1);
    }

    [Fact]
    public async Task Worker_FetchesTheRecordings_OnlyForAJobItHolds()
    {
        var id = await CreateOk();
        UserVoiceIds.TryParse(id, out var key);
        var url = $"/api/worker/user-voices/{key}/clips";

        (await _client.GetAsync($"{url}/0")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.SendAsync(WorkerRequest(HttpMethod.Get, $"{url}/0"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(WorkerRequest(HttpMethod.Get, $"{url}/0?job={id}.s.madeup"))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await LeaseUserQueue(waitSeconds: 0)).GetArrayLength().Should().Be(0);
        var leaseTask = LeaseUserQueue(waitSeconds: 10);
        var sampleTask = Send(HttpMethod.Get, $"/api/tts/sample/sentence/0?voice={id}");
        var job = Uri.EscapeDataString((await leaseTask)[0].GetProperty("id").GetString()!);

        var clip = await _client.SendAsync(WorkerRequest(HttpMethod.Get, $"{url}/1?job={job}"));
        clip.StatusCode.Should().Be(HttpStatusCode.OK);
        (await clip.Content.ReadAsByteArrayAsync()).Should().Equal(Wav(6));
        (await _client.SendAsync(WorkerRequest(HttpMethod.Get, $"{url}/2?job={job}"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsync(WorkerRequest(HttpMethod.Get, $"/api/worker/user-voices/{key + 1}/clips/0?job={job}"))).StatusCode
            .Should().Be(HttpStatusCode.NotFound);

        var other = new HttpRequestMessage(HttpMethod.Get, $"{url}/1?job={job}").WithWorker(JitenWebApplicationFactory.OtherWorkerToken);
        (await _client.SendAsync(other)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var fail = WorkerRequest(HttpMethod.Post, $"/api/worker/jobs/{job}/fail").WithJsonContent(new { retryable = false, reason = "test" });
        (await _client.SendAsync(fail)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await sampleTask).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await _client.SendAsync(WorkerRequest(HttpMethod.Get, $"{url}/1?job={job}"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Sample_SpeaksInTheDraftVoice_AndKeepsTheClipPrivate()
    {
        var id = await CreateOk();
        UserVoiceIds.TryParse(id, out var key);
        var sampleUrl = $"/api/tts/sample/sentence/0?voice={id}";
        (await LeaseUserQueue(waitSeconds: 0)).GetArrayLength().Should().Be(0);

        var leaseTask = LeaseUserQueue(waitSeconds: 10);
        var sampleTask = Send(HttpMethod.Get, sampleUrl);

        var jobs = await leaseTask;
        jobs.GetArrayLength().Should().Be(1);
        var payload = jobs[0].GetProperty("payload");
        payload.GetProperty("voice").GetString().Should().Be(id);
        payload.GetProperty("text").GetString().Should().Be(TtsSamples.Sentences[0]);
        payload.GetProperty("reference").GetProperty("voice").GetInt32().Should().Be(key);
        payload.GetProperty("reference").GetProperty("number").GetInt32().Should().Be(UserVoiceIds.DraftMarkNumber);
        payload.GetProperty("reference").GetProperty("clips").GetInt32().Should().Be(2);

        var clip = TestOpus.Create(0.5);
        var result = WorkerRequest(HttpMethod.Post, $"/api/worker/jobs/{Uri.EscapeDataString(jobs[0].GetProperty("id").GetString()!)}/result");
        result.Content = new ByteArrayContent(clip);
        result.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/ogg");
        result.Headers.Add("X-Recipe-Version", "stub-1");
        (await _client.SendAsync(result)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var sample = await sampleTask;
        sample.StatusCode.Should().Be(HttpStatusCode.OK);
        sample.Headers.CacheControl!.Private.Should().BeTrue();
        (await sample.Content.ReadAsByteArrayAsync()).Should().Equal(clip);

        var hash = WorkerSpeechHash(TtsSamples.Sentences[0]);
        var path = SpeechClipLocation.UserVoicePath(TestUsers.UserA, key, SpeechClipKind.Sentence, hash);
        for (var i = 0; i < 50 && SecureUploads(path).Count == 0; i++) await Task.Delay(50);
        SecureUploads(path).Should().Equal(path);
        (await Cdn.DownloadFile(path, secure: true)).Should().Equal(clip);
        List<string> written;
        lock (Cdn.Uploads) written = Cdn.Uploads.Select(u => u.FileName).Where(name => name.Contains($"/{key}/")).ToList();
        written.Should().BeSubsetOf(SecureUploads(""), "a user voice file is only ever written to the private zone");

        var again = await Send(HttpMethod.Get, sampleUrl);
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        (await again.Content.ReadAsByteArrayAsync()).Should().Equal(clip);

        (await Send(HttpMethod.Post, $"{Route}/{id}/activate")).StatusCode.Should().Be(HttpStatusCode.OK);
        await WaitUntilDeleted(path);
        WasDeleted(path).Should().BeTrue("a clip made while the voice was a draft carries the draft mark");
    }

    [Fact]
    public async Task AVoice_IsHeardOnlyByItsOwner_WithJitenPlus()
    {
        var id = await CreateOk();
        var url = $"/api/tts/sample/sentence/0?voice={id}";
        await MakeTrial(TestUsers.UserB);

        (await Send(HttpMethod.Get, url, userId: null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Send(HttpMethod.Get, url, TestUsers.UserB)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Send(HttpMethod.Get, "/api/tts/sample/sentence/0?voice=u500000")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserPromoCredits.RemoveRange(userDb.UserPromoCredits.Where(c => c.UserId == TestUsers.UserA));
            await userDb.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IJitenPlusService>().InvalidateTier(TestUsers.UserA);
        }

        (await Send(HttpMethod.Get, url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await List();
        (await Send(HttpMethod.Post, $"{Route}/{id}/activate")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Send(HttpMethod.Delete, $"{Route}/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData("u5")]
    [InlineData("user")]
    public async Task ACatalogueVoice_CannotTakeAnIdMeantForUserVoices(string id)
    {
        var body = new { id, label = "Clash", supportsWords = true, supportsSentences = true, tier = 0, gender = 0, legacyFallbackVoice = "female", enabled = true, sortOrder = 1 };
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/speech-voices").WithAdmin().WithJsonContent(body));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AnotherAccount_CannotReachAVoiceThroughAnyEndpoint()
    {
        var id = await CreateOk();
        await Send(HttpMethod.Post, $"{Route}/{id}/activate");
        await MakeTrial(TestUsers.UserB);

        foreach (var url in new[]
                 {
                     $"/api/tts/word/1/0?voice={id}", $"/api/tts/sentence/1?voice={id}", $"/api/tts/custom-sentence/1?voice={id}",
                     $"/api/tts/sample/word/0?voice={id}", $"/api/tts/sample/sentence/0?voice={id}", $"{Route}/{id}/recording"
                 })
            (await Send(HttpMethod.Get, url, TestUsers.UserB)).StatusCode.Should().Be(HttpStatusCode.NotFound, url);

        var prewarm = await Send(HttpMethod.Post, "/api/tts/prewarm", TestUsers.UserB,
            new { items = new object[] { new { kind = "sentence", voice = id, sentenceId = 1 }, new { kind = "word", voice = id, wordId = 1, readingIndex = 0 } } });
        prewarm.StatusCode.Should().Be(HttpStatusCode.OK);
        var statuses = (await prewarm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("status").GetString());
        statuses.Should().OnlyContain(status => status == "skipped");

        (await LeaseUserQueue(waitSeconds: 0)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Recordings_StayDownloadableByTheirOwner_AtAnyTier()
    {
        var id = await CreateOk();
        var url = $"{Route}/{id}/recording";
        await MakeTrial(TestUsers.UserB);
        (await Send(HttpMethod.Get, url, TestUsers.UserB)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Send(HttpMethod.Get, url, userId: null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserPromoCredits.RemoveRange(userDb.UserPromoCredits.Where(c => c.UserId == TestUsers.UserA));
            await userDb.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IJitenPlusService>().InvalidateTier(TestUsers.UserA);
        }

        var download = await Send(HttpMethod.Get, url);
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Content.Headers.ContentType!.MediaType.Should().Be("audio/wav");
        var wav = await download.Content.ReadAsByteArrayAsync();
        WavInspector.TryGetDuration(wav, out var seconds, out _).Should().BeTrue();
        seconds.Should().Be(12);
    }

    [Fact]
    public async Task TheRecordOfADeletedVoice_IsRemovedOnceItsRetentionEnds()
    {
        var old = await CreateOk(name: "Old");
        UserVoiceIds.TryParse(old, out var oldKey);
        await Send(HttpMethod.Delete, $"{Route}/{old}");
        var recent = await CreateOk(name: "Recent");
        UserVoiceIds.TryParse(recent, out var recentKey);
        await Send(HttpMethod.Delete, $"{Route}/{recent}");
        var kept = await CreateOk(name: "Kept");
        UserVoiceIds.TryParse(kept, out var keptKey);

        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var row = await userDb.UserVoices.SingleAsync(v => v.UserVoiceId == oldKey);
        row.DeletedAt = DateTime.UtcNow - UserVoiceService.DeletedRecordRetention - TimeSpan.FromDays(1);
        await userDb.SaveChangesAsync();

        (await scope.ServiceProvider.GetRequiredService<UserVoiceService>().PurgeExpiredRecordsAsync(CancellationToken.None)).Should().Be(1);

        var remaining = await userDb.UserVoices.AsNoTracking().Select(v => v.UserVoiceId).ToListAsync();
        remaining.Should().BeEquivalentTo([recentKey, keptKey]);
    }

    private static string WorkerSpeechHash(string text) => Jiten.Api.Services.Worker.WorkerSpeechService.ForSentence("x", text).Hash;
}

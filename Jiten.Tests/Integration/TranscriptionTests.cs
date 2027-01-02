using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Api.Services.Transcription;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Jiten.Parser.Tests.Integration;

public class TranscriptionWebApplicationFactory : JitenWebApplicationFactory
{
    public const double FairUseHours = 3;
    public const int MaxWaitingFiles = 3;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, cfg) =>
            cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Transcription:FairUseHoursPerDay"] = FairUseHours.ToString(),
                ["Transcription:MaxWaitingFiles"] = MaxWaitingFiles.ToString(),
                ["Transcription:MaxPartBytes"] = "16",
                ["Transcription:MaxFileBytes"] = "64",
                ["Transcription:StreamInputBytes"] = "8",
                ["Transcription:SegmentUploadsPerMinute"] = "1000",
                ["Transcription:PollsPerMinute"] = "1000",
                ["Transcription:PartUploadsPerMinute"] = "1000"
            }));
        base.ConfigureWebHost(builder);
    }
}

public class TranscriptionTests(TranscriptionWebApplicationFactory factory)
    : IClassFixture<TranscriptionWebApplicationFactory>, IAsyncLifetime
{
    private const string VideoId = "dQw4w9WgXcQ";

    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserTranscriptions.RemoveRange(userDb.UserTranscriptions);
        userDb.UserTranscriptionUsages.RemoveRange(userDb.UserTranscriptionUsages);
        userDb.UserPromoCredits.RemoveRange(userDb.UserPromoCredits);
        await userDb.SaveChangesAsync();

        foreach (var userId in new[] { TestUsers.UserA, TestUsers.UserB })
        {
            var code = new PromoCode { Code = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), DurationDays = 7, GrantsFullTier = false };
            userDb.PromoCodes.Add(code);
            await userDb.SaveChangesAsync();
            userDb.UserPromoCredits.Add(new UserPromoCredit
            {
                UserId = userId, PromoCodeId = code.CodeId, GrantsFullTier = false, RemainingDays = 7, GrantedAt = DateTime.UtcNow
            });
        }

        await userDb.SaveChangesAsync();

        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        db.Notifications.RemoveRange(db.Notifications);
        await db.SaveChangesAsync();

        var jitenPlus = scope.ServiceProvider.GetRequiredService<IJitenPlusService>();
        foreach (var id in new[] { TestUsers.UserA, TestUsers.UserB, TestUsers.Admin }) jitenPlus.InvalidateTier(id);

        JsonElement jobs;
        while ((jobs = await LeaseAsync()).GetArrayLength() > 0)
        {
            foreach (var job in jobs.EnumerateArray())
            {
                var fail = new HttpRequestMessage(HttpMethod.Post, $"/api/worker/jobs/{Uri.EscapeDataString(job.GetProperty("id").GetString()!)}/fail")
                    .WithWorker().WithJsonContent(new { retryable = false });
                await _client.SendAsync(fail);
            }
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string userId = TestUsers.UserA, object? json = null,
                                                byte[]? body = null)
    {
        var request = new HttpRequestMessage(method, url).WithUser(userId);
        if (json != null) request.WithJsonContent(json);
        if (body != null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }

        return _client.SendAsync(request);
    }

    private async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<Guid> StartAsync(object request, string userId = TestUsers.UserA) =>
        (await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions", userId, request))).GetProperty("id").GetGuid();

    private async Task<Guid> QueueFileAsync(string userId = TestUsers.UserA, string title = "Episode", double durationSeconds = 60)
    {
        var id = await StartAsync(new { source = "web", method = "whole", durationSeconds, totalBytes = 20, title }, userId);
        (await SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/0?offset=0", userId, body: Bytes(16, 1))).StatusCode
            .Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/1?offset=16", userId, body: Bytes(4, 2))).StatusCode
            .Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(HttpMethod.Post, $"/api/transcriptions/{id}/finish", userId, new { totalBytes = 20 })).StatusCode
            .Should().Be(HttpStatusCode.NoContent);
        return id;
    }

    private static byte[] Bytes(int length, byte value) => Enumerable.Repeat(value, length).ToArray();

    private async Task<JsonElement> LeaseAsync(string token = JitenWebApplicationFactory.WorkerToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/worker/lease").WithWorker(token)
            .WithJsonContent(new { capabilities = new[] { "transcribe" }, voices = Array.Empty<string>(), max = 1, waitSeconds = 0 });
        return (await JsonAsync(await _client.SendAsync(request))).GetProperty("jobs");
    }

    private async Task<JsonElement> LeaseOneAsync()
    {
        var jobs = await LeaseAsync();
        jobs.GetArrayLength().Should().Be(1);
        jobs[0].GetProperty("kind").GetString().Should().Be("transcribe");
        return jobs[0];
    }

    private Task<HttpResponseMessage> PostResultAsync(string jobId, object result)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/worker/jobs/{Uri.EscapeDataString(jobId)}/result").WithWorker();
        request.Content = new StringContent(JsonSerializer.Serialize(result), Encoding.UTF8, "application/json");
        request.Headers.Add("X-Recipe-Version", "stub-1");
        return _client.SendAsync(request);
    }

    private Task<HttpResponseMessage> GetInputAsync(string jobId, int index, string token = JitenWebApplicationFactory.WorkerToken) =>
        _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/worker/jobs/{Uri.EscapeDataString(jobId)}/inputs/{index}").WithWorker(token));

    private static object Line(double start, double end, string text) => new { start, end, text };

    private async Task<T> WithDbAsync<T>(Func<UserDbContext, Task<T>> read)
    {
        using var scope = factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<UserDbContext>());
    }

    [Fact]
    public async Task Start_WithoutJitenPlus_IsRefused()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/transcriptions", TestUsers.Admin,
                                       new { source = "web", method = "whole", durationSeconds = 60, totalBytes = 20 });
        var body = await JsonAsync(response, HttpStatusCode.Forbidden);
        body.GetProperty("jitenPlus").GetBoolean().Should().BeTrue();
        body.GetProperty("requiredTier").GetString().Should().Be("trial");
    }

    [Fact]
    public async Task WholeFile_IsQueuedTranscribedAndItsAudioDeleted()
    {
        var id = await QueueFileAsync(title: "Episode 1");

        var job = await LeaseOneAsync();
        var jobId = job.GetProperty("id").GetString()!;
        var payload = job.GetProperty("payload");
        payload.GetProperty("mode").GetString().Should().Be("whole");
        payload.GetProperty("inputs").GetArrayLength().Should().Be(2);
        payload.GetProperty("inputs")[1].GetProperty("bytes").GetInt64().Should().Be(4);

        (await (await GetInputAsync(jobId, 0)).Content.ReadAsByteArrayAsync()).Should().Equal(Bytes(16, 1));
        (await (await GetInputAsync(jobId, 1)).Content.ReadAsByteArrayAsync()).Should().Equal(Bytes(4, 2));
        (await GetInputAsync(jobId, 2)).StatusCode.Should().Be(HttpStatusCode.Gone);
        (await GetInputAsync(jobId, 0, JitenWebApplicationFactory.OtherWorkerToken)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}"))).GetProperty("status").GetString().Should().Be("running");

        var result = new
        {
            audioSeconds = 58.5,
            lines = new[] { Line(4.2, 6.0, "二つ目。"), Line(1.0, 2.5, "一つ目。") },
            runs = new[] { new { start = 0.0, end = 58.5 } }
        };
        (await PostResultAsync(jobId, result)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var detail = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}"));
        detail.GetProperty("status").GetString().Should().Be("done");
        detail.GetProperty("lineCount").GetInt32().Should().Be(2);
        detail.GetProperty("audioSeconds").GetDouble().Should().Be(58.5);

        var srt = await (await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/download?format=srt")).Content.ReadAsStringAsync();
        srt.Should().Be("1\n00:00:01,000 --> 00:00:02,500\n一つ目。\n\n2\n00:00:04,200 --> 00:00:06,000\n二つ目。\n\n");
        var vtt = await (await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/download?format=vtt")).Content.ReadAsStringAsync();
        vtt.Should().StartWith("WEBVTT\n\n00:00:01.000 --> 00:00:02.500\n一つ目。");
        var text = await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/download?format=txt");
        (await text.Content.ReadAsStringAsync()).Should().Be("一つ目。\n二つ目。\n");
        text.Content.Headers.ContentDisposition!.FileNameStar.Should().Be("Episode 1.txt");

        var cdn = factory.Services.GetRequiredService<StubCdnService>();
        cdn.Deletions.Should().Contain($"transcribe/{TestUsers.UserA}/{id:N}/0").And.Contain($"transcribe/{TestUsers.UserA}/{id:N}/1");
        (await WithDbAsync(db => db.UserTranscriptionParts.CountAsync(p => p.TranscriptionId == id))).Should().Be(0);

        var usage = await WithDbAsync(db => db.UserTranscriptionUsages.SingleAsync(u => u.UserId == TestUsers.UserA));
        usage.Channel.Should().Be(TranscriptionChannel.Web);
        usage.AudioSeconds.Should().Be(58.5);
        usage.Transcriptions.Should().Be(1);

        using var scope = factory.Services.CreateScope();
        var notification = await scope.ServiceProvider.GetRequiredService<JitenDbContext>().Notifications.SingleAsync();
        notification.Type.Should().Be(NotificationType.TranscriptionReady);
        notification.UserId.Should().Be(TestUsers.UserA);

        var list = await JsonAsync(await SendAsync(HttpMethod.Get, "/api/transcriptions"));
        list.GetProperty("items").GetArrayLength().Should().Be(1);
        (await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}", TestUsers.UserB)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/download", TestUsers.UserB)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Delete, $"/api/transcriptions/{id}", TestUsers.UserB)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Parts_OutOfOrderOrIncomplete_AreRefused()
    {
        var id = await StartAsync(new { source = "web", method = "whole", durationSeconds = 60, totalBytes = 20 });

        (await JsonAsync(await SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/1?offset=0", body: Bytes(4, 1)), HttpStatusCode.Conflict))
            .GetProperty("error").GetString().Should().Be("out-of-order");
        (await JsonAsync(await SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/0?offset=0", body: Bytes(17, 1)), HttpStatusCode.BadRequest))
            .GetProperty("error").GetString().Should().Be("part-too-large");

        (await SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/0?offset=0", body: Bytes(8, 1))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/0?offset=0", body: Bytes(16, 3))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await JsonAsync(await SendAsync(HttpMethod.Post, $"/api/transcriptions/{id}/finish", json: new { }), HttpStatusCode.Conflict))
            .GetProperty("error").GetString().Should().Be("incomplete");
        (await JsonAsync(await SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/1?offset=16", body: Bytes(5, 1)), HttpStatusCode.BadRequest))
            .GetProperty("error").GetString().Should().Be("too-large");
        (await LeaseAsync()).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task FileUpload_InOneCall_IsCutIntoPartsAndQueued()
    {
        var response = await SendAsync(HttpMethod.Post, "/api/transcriptions/file?source=mpv&title=Film&durationSeconds=120&terms=a&terms=b",
                                       body: Bytes(40, 7));
        var started = await JsonAsync(response);
        started.GetProperty("status").GetString().Should().Be("queued");

        var job = await LeaseOneAsync();
        job.GetProperty("payload").GetProperty("inputs").GetArrayLength().Should().Be(3);
        var row = await WithDbAsync(db => db.UserTranscriptions.SingleAsync());
        row.Source.Should().Be(TranscriptionSource.Mpv);
        row.Terms.Should().Be("[\"a\",\"b\"]");
        row.ReceivedBytes.Should().Be(40);

        (await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions/file?source=web&title=Big", body: Bytes(65, 7)),
                         HttpStatusCode.BadRequest)).GetProperty("error").GetString().Should().Be("too-large");
        (await WithDbAsync(db => db.UserTranscriptions.CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task GeneratedVocabulary_SendsOwnTermsAsTypedThenNamesFromTheTitle()
    {
        var options = factory.Services.GetRequiredService<IOptions<TranscriptionOptions>>().Value;
        options.GenerateVocabulary = true;
        try
        {
            var title = Uri.EscapeDataString("【青木理/タブレット純】大晦日特別企画「青木理とタブレット純が好きだった曲」");
            var terms = $"&terms={Uri.EscapeDataString("竈門炭治郎")}&terms={Uri.EscapeDataString("青木理")}";
            await JsonAsync(await SendAsync(HttpMethod.Post, $"/api/transcriptions/file?source=mpv&title={title}&durationSeconds=120{terms}",
                                            body: Bytes(40, 7)));

            var vocabulary = (await LeaseOneAsync()).GetProperty("payload").GetProperty("vocabulary");
            vocabulary.EnumerateArray().Select(v => v.GetProperty("text").GetString()).Should().Equal("竈門炭治郎", "青木理", "タブレット純");
        }
        finally
        {
            options.GenerateVocabulary = false;
        }
    }

    [Fact]
    public async Task WorkerRejection_FailsTheFileAndDeletesItsAudio()
    {
        var id = await QueueFileAsync();
        var jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;

        var fail = new HttpRequestMessage(HttpMethod.Post, $"/api/worker/jobs/{Uri.EscapeDataString(jobId)}/fail").WithWorker()
            .WithJsonContent(new { retryable = false, reason = "cannot decode" });
        (await _client.SendAsync(fail)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var detail = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}"));
        detail.GetProperty("status").GetString().Should().Be("failed");
        detail.GetProperty("failureReason").GetString().Should().Be("unreadable");
        (await WithDbAsync(db => db.UserTranscriptionParts.CountAsync())).Should().Be(0);
        (await WithDbAsync(db => db.UserTranscriptionUsages.SumAsync(u => u.Failures))).Should().Be(1);
    }

    [Fact]
    public async Task InvalidResult_IsRejectedAndTheJobIsTriedAgain()
    {
        var id = await QueueFileAsync();
        var jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;

        (await PostResultAsync(jobId, new { audioSeconds = 10, lines = new[] { Line(5, 1, "逆") } })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}"))).GetProperty("status").GetString().Should().Be("queued");
        (await LeaseOneAsync()).GetProperty("id").GetString().Should().Be(jobId);
    }

    [Fact]
    public async Task QueuedFiles_TakeTurnsBetweenUsers()
    {
        var a1 = await QueueFileAsync(TestUsers.UserA, "A1");
        var a2 = await QueueFileAsync(TestUsers.UserA, "A2");
        var b1 = await QueueFileAsync(TestUsers.UserB, "B1");

        var order = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;
            order.Add(jobId);
            (await PostResultAsync(jobId, new { audioSeconds = 1, lines = Array.Empty<object>() })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        order.Should().Equal(TranscriptionService.JobId(a1, true, 1), TranscriptionService.JobId(b1, true, 1),
                             TranscriptionService.JobId(a2, true, 1));
    }

    [Fact]
    public async Task Limits_RefuseWithARetryTime()
    {
        var tooMuch = await SendAsync(HttpMethod.Post, "/api/transcriptions",
                                      json: new { source = "web", method = "whole", durationSeconds = 4 * 3600, totalBytes = 20 });
        var body = await JsonAsync(tooMuch, HttpStatusCode.TooManyRequests);
        body.GetProperty("error").GetString().Should().Be("fair-use");
        body.GetProperty("retryAfterSeconds").GetInt32().Should().BeGreaterThan(0);
        tooMuch.Headers.RetryAfter.Should().NotBeNull();
        (await WithDbAsync(db => db.UserTranscriptionUsages.SumAsync(u => u.Refusals))).Should().Be(1);
        factory.Services.GetRequiredService<RecordingDiscordReportNotifier>().Sent
               .Should().Contain(r => r.Username == "Transcription" && r.ReporterId == TestUsers.UserA);

        for (var i = 0; i < TranscriptionWebApplicationFactory.MaxWaitingFiles; i++)
            await StartAsync(new { source = "web", method = "whole", durationSeconds = 60, totalBytes = 20 });
        (await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions",
                                         json: new { source = "web", method = "whole", durationSeconds = 60, totalBytes = 20 }),
                         HttpStatusCode.TooManyRequests)).GetProperty("error").GetString().Should().Be("too-many-waiting");

        (await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions",
                                         json: new { source = "web", method = "whole", durationSeconds = 60, totalBytes = 20, language = "en" }),
                         HttpStatusCode.BadRequest)).GetProperty("error").GetString().Should().Be("language");
    }

    [Fact]
    public async Task UsedAudio_CountsAgainstFairUse()
    {
        var id = await QueueFileAsync(durationSeconds: 2 * 3600);
        var jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;
        (await PostResultAsync(jobId, new { audioSeconds = 2 * 3600, lines = Array.Empty<object>() })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions",
                                         json: new { source = "web", method = "whole", durationSeconds = 2 * 3600, totalBytes = 20 }),
                         HttpStatusCode.TooManyRequests)).GetProperty("error").GetString().Should().Be("fair-use");
        await StartAsync(new { source = "web", method = "whole", durationSeconds = 1800, totalBytes = 20 });
        id.Should().NotBeEmpty();
    }

    private Task<HttpResponseMessage> SegmentAsync(Guid id, int seq, int init, byte[] body, string stream = "s1") =>
        SendAsync(HttpMethod.Post, $"/api/transcriptions/{id}/segments?seq={seq}&stream={stream}&timestampOffset=0&init={init}", body: body);

    [Fact]
    public async Task PassiveSession_JoinsUploadsThroughTheStableTime()
    {
        var started = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions",
                                                      json: new { source = "youtube", externalId = VideoId, method = "passive", title = "Video" }));
        var id = started.GetProperty("id").GetGuid();
        started.GetProperty("methods").EnumerateArray().Select(m => m.GetString()).Should().Equal("stream", "whole", "passive");
        started.GetProperty("status").GetString().Should().Be("active");

        (await JsonAsync(await SegmentAsync(id, 0, 0, Bytes(8, 1)), HttpStatusCode.Conflict)).GetProperty("error").GetString()
            .Should().Be("init-required");

        var first = Bytes(3, 9).Concat(Bytes(8, 1)).ToArray();
        (await SegmentAsync(id, 0, 3, first)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var job1 = await LeaseOneAsync();
        var jobId1 = job1.GetProperty("id").GetString()!;
        var payload1 = job1.GetProperty("payload");
        payload1.GetProperty("mode").GetString().Should().Be("segments");
        payload1.TryGetProperty("fromSeconds", out _).Should().BeFalse();
        payload1.GetProperty("inputs")[0].GetProperty("role").GetString().Should().Be("init");
        payload1.GetProperty("inputs")[1].GetProperty("role").GetString().Should().Be("audio");
        (await (await GetInputAsync(jobId1, 0)).Content.ReadAsByteArrayAsync()).Should().Equal(Bytes(3, 9));
        (await (await GetInputAsync(jobId1, 1)).Content.ReadAsByteArrayAsync()).Should().Equal(Bytes(8, 1));

        (await SegmentAsync(id, 1, 0, Bytes(8, 2))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await LeaseAsync()).GetArrayLength().Should().Be(0);

        (await PostResultAsync(jobId1, new
        {
            audioSeconds = 20,
            lines = new[] { Line(100, 105, "最初の文。"), Line(115, 120, "途中で切れ") },
            runs = new[] { new { start = 100.0, end = 120.0 } },
            inputs = new[] { new { index = 1, start = 100.0, end = 120.0 } },
            stableUntil = 115.0,
            keepFrom = 1
        })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var poll1 = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/lines?since=0"));
        var revision1 = poll1.GetProperty("revision").GetInt32();
        poll1.GetProperty("lines").GetArrayLength().Should().Be(2);
        poll1.GetProperty("lines")[0].GetProperty("provisional").GetBoolean().Should().BeFalse();
        poll1.GetProperty("lines")[1].GetProperty("provisional").GetBoolean().Should().BeTrue();

        var job2 = await LeaseOneAsync();
        var jobId2 = job2.GetProperty("id").GetString()!;
        var payload2 = job2.GetProperty("payload");
        payload2.GetProperty("fromSeconds").GetDouble().Should().Be(115);
        payload2.GetProperty("inputs").GetArrayLength().Should().Be(3);
        (await (await GetInputAsync(jobId2, 1)).Content.ReadAsByteArrayAsync()).Should().Equal(Bytes(8, 1));
        (await (await GetInputAsync(jobId2, 2)).Content.ReadAsByteArrayAsync()).Should().Equal(Bytes(8, 2));

        (await PostResultAsync(jobId2, new
        {
            audioSeconds = 25,
            lines = new[] { Line(115, 122, "途中で切れた文。"), Line(130, 138, "次の文。") },
            runs = new[] { new { start = 115.0, end = 140.0 } },
            inputs = new[] { new { index = 1, start = 100.0, end = 120.0 }, new { index = 2, start = 120.0, end = 140.0 } },
            stableUntil = 140.0,
            keepFrom = 3
        })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var poll2 = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/lines?since={revision1}"));
        poll2.GetProperty("from").GetDouble().Should().BeApproximately(115, 0.02);
        poll2.GetProperty("to").GetDouble().Should().Be(140);
        poll2.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("text").GetString())
             .Should().Equal("途中で切れた文。", "次の文。");
        poll2.GetProperty("coveredRanges")[0].EnumerateArray().Select(v => v.GetDouble()).Should().Equal(100, 140);

        (await WithDbAsync(db => db.UserTranscriptionParts.CountAsync(p => p.Role == TranscriptionPartRole.Audio))).Should().Be(0);
        (await WithDbAsync(db => db.UserTranscriptionUsages.SumAsync(u => u.AudioSeconds))).Should().Be(40);

        (await SendAsync(HttpMethod.Post, $"/api/transcriptions/{id}/finish", json: new { })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var detail = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}"));
        detail.GetProperty("status").GetString().Should().Be("done");
        detail.GetProperty("lineCount").GetInt32().Should().Be(3);
        (await WithDbAsync(db => db.UserTranscriptionParts.CountAsync())).Should().Be(0);
        (await JsonAsync(await SegmentAsync(id, 2, 0, Bytes(8, 3)), HttpStatusCode.Conflict)).GetProperty("error").GetString()
            .Should().Be("session-closed");

        var again = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions",
                                                    json: new { source = "youtube", externalId = VideoId, method = "passive" }));
        again.GetProperty("id").GetGuid().Should().Be(id);
        again.GetProperty("coveredRanges").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task NewPassiveSession_EndsTheUsersPreviousOne()
    {
        var first = await StartAsync(new { source = "youtube", externalId = VideoId, method = "passive" });
        var second = await StartAsync(new { source = "youtube", externalId = "aaaaaaaaaaa", method = "passive" });

        second.Should().NotBe(first);
        (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{first}"))).GetProperty("status").GetString().Should().Be("done");
    }

    [Fact]
    public async Task WholeFile_ReplacesPassiveLines_AndACompleteVideoIsNotSentAgain()
    {
        var id = await StartAsync(new { source = "youtube", externalId = VideoId, method = "passive" });
        (await SegmentAsync(id, 0, 3, Bytes(3, 9).Concat(Bytes(8, 1)).ToArray())).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var passiveJob = (await LeaseOneAsync()).GetProperty("id").GetString()!;
        (await PostResultAsync(passiveJob, new
        {
            audioSeconds = 20, lines = new[] { Line(100, 105, "一部。") }, runs = new[] { new { start = 100.0, end = 120.0 } },
            inputs = new[] { new { index = 1, start = 100.0, end = 120.0 } }, stableUntil = 120.0
        })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var whole = await StartAsync(new { source = "youtube", externalId = VideoId, method = "whole", durationSeconds = 300, totalBytes = 8 });
        whole.Should().Be(id);
        (await SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/0?offset=0", body: Bytes(8, 1))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(HttpMethod.Post, $"/api/transcriptions/{id}/finish", json: new { })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;
        (await PostResultAsync(jobId, new { audioSeconds = 300, lines = new[] { Line(1, 2, "全部。") } })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var lines = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/lines?since=0"));
        lines.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("text").GetString()).Should().Equal("全部。");

        var again = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions",
                                                    json: new { source = "youtube", externalId = VideoId, method = "whole", totalBytes = 8 }));
        again.GetProperty("complete").GetBoolean().Should().BeTrue();
        again.GetProperty("methods").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Lookup_FindsTheUsersRowForAVideo_WithoutCreatingOne()
    {
        var url = $"/api/transcriptions/lookup?source=youtube&externalId={VideoId}";
        (await SendAsync(HttpMethod.Get, url)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await WithDbAsync(db => db.UserTranscriptions.CountAsync())).Should().Be(0);
        (await SendAsync(HttpMethod.Get, "/api/transcriptions/lookup?source=youtube&externalId=a%20b")).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        var id = await StartAsync(new { source = "youtube", externalId = VideoId, method = "whole", durationSeconds = 300, totalBytes = 8 });
        var uploading = await JsonAsync(await SendAsync(HttpMethod.Get, url));
        uploading.GetProperty("id").GetGuid().Should().Be(id);
        uploading.GetProperty("status").GetString().Should().Be("uploading");
        uploading.GetProperty("complete").GetBoolean().Should().BeFalse();
        uploading.GetProperty("lineCount").GetInt32().Should().Be(0);

        (await PartAsync(id, 0, 0, Bytes(8, 1))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(HttpMethod.Post, $"/api/transcriptions/{id}/finish", json: new { })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;
        (await PostResultAsync(jobId, new { audioSeconds = 300, lines = new[] { Line(1, 2, "全部。") } })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var done = await JsonAsync(await SendAsync(HttpMethod.Get, url));
        done.GetProperty("status").GetString().Should().Be("done");
        done.GetProperty("method").GetString().Should().Be("whole");
        done.GetProperty("complete").GetBoolean().Should().BeTrue();
        done.GetProperty("lineCount").GetInt32().Should().Be(1);
        done.GetProperty("revision").GetInt32().Should().BeGreaterThan(0);
        done.GetProperty("coveredRanges").GetArrayLength().Should().BeGreaterThan(0);

        (await SendAsync(HttpMethod.Get, url, TestUsers.UserB)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static readonly byte[] StreamHead =[0x1A, 0x45, 0xDF, 0xA3, 9, 9, 0x1F, 0x43, 0xB6, 0x75, 1, 1, 1, 1, 1, 1];

    private Task<HttpResponseMessage> PartAsync(Guid id, int number, long offset, byte[] body) =>
        SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/{number}?offset={offset}", body: body);

    [Fact]
    public async Task Stream_IsTranscribedWhileItUploads_AndSettlesAtFinish()
    {
        (await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions",
                                         json: new { source = "web", method = "stream", durationSeconds = 300, totalBytes = 28 }),
                         HttpStatusCode.BadRequest)).GetProperty("error").GetString().Should().Be("method");

        var request = new { source = "youtube", externalId = VideoId, method = "stream", durationSeconds = 300, totalBytes = 28 };
        var started = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions", json: request));
        var id = started.GetProperty("id").GetGuid();
        started.GetProperty("status").GetString().Should().Be("uploading");

        (await JsonAsync(await PartAsync(id, 0, 0, Bytes(16, 1)), HttpStatusCode.BadRequest)).GetProperty("error").GetString()
            .Should().Be("unreadable-head");
        (await PartAsync(id, 0, 0, StreamHead)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var job1 = await LeaseOneAsync();
        var jobId1 = job1.GetProperty("id").GetString()!;
        var payload1 = job1.GetProperty("payload");
        payload1.GetProperty("mode").GetString().Should().Be("segments");
        payload1.TryGetProperty("fromSeconds", out _).Should().BeFalse();
        payload1.GetProperty("inputs").EnumerateArray().Select(i => i.GetProperty("role").GetString()).Should().Equal("init", "audio", "audio");
        (await (await GetInputAsync(jobId1, 0)).Content.ReadAsByteArrayAsync()).Should().Equal(StreamHead[..6]);
        (await (await GetInputAsync(jobId1, 1)).Content.ReadAsByteArrayAsync()).Should().Equal(StreamHead[6..14]);
        (await (await GetInputAsync(jobId1, 2)).Content.ReadAsByteArrayAsync()).Should().Equal(StreamHead[14..]);

        (await PartAsync(id, 1, 16, Bytes(12, 2))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await PartAsync(id, 1, 16, Bytes(12, 2))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await JsonAsync(await PartAsync(id, 3, 28, Bytes(1, 2)), HttpStatusCode.Conflict)).GetProperty("error").GetString()
            .Should().Be("out-of-order");
        (await LeaseAsync()).GetArrayLength().Should().Be(0);

        (await PostResultAsync(jobId1, new
        {
            audioSeconds = 10,
            lines = new[] { Line(1, 4, "最初の文。"), Line(8, 10, "途中で切れ") },
            runs = new[] { new { start = 0.0, end = 10.0 } },
            inputs = new[] { new { index = 1, start = 0.0, end = 8.0 }, new { index = 2, start = 8.0, end = 10.0 } },
            stableUntil = 8.0,
            keepFrom = 2
        })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var poll1 = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/lines?since=0"));
        poll1.GetProperty("status").GetString().Should().Be("uploading");
        poll1.GetProperty("lines")[1].GetProperty("provisional").GetBoolean().Should().BeTrue();
        poll1.GetProperty("coveredRanges")[0].EnumerateArray().Select(v => v.GetDouble()).Should().Equal(0, 10);

        var job2 = await LeaseOneAsync();
        var jobId2 = job2.GetProperty("id").GetString()!;
        var payload2 = job2.GetProperty("payload");
        payload2.GetProperty("fromSeconds").GetDouble().Should().Be(8);
        payload2.GetProperty("inputs").EnumerateArray().Select(i => i.GetProperty("bytes").GetInt64()).Should().Equal(6, 2, 8, 4);

        (await JsonAsync(await SendAsync(HttpMethod.Post, $"/api/transcriptions/{id}/finish", json: new { totalBytes = 30 }),
                         HttpStatusCode.Conflict)).GetProperty("error").GetString().Should().Be("incomplete");
        (await SendAsync(HttpMethod.Post, $"/api/transcriptions/{id}/finish", json: new { totalBytes = 28 })).StatusCode
            .Should().Be(HttpStatusCode.NoContent);
        (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}"))).GetProperty("status").GetString().Should().Be("finishing");
        (await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions", json: request), HttpStatusCode.Conflict))
            .GetProperty("error").GetString().Should().Be("in-progress");

        (await PostResultAsync(jobId2, new
        {
            audioSeconds = 12,
            lines = new[] { Line(8, 11, "途中で切れた文。"), Line(15, 19, "最後の文。") },
            runs = new[] { new { start = 8.0, end = 20.0 } },
            inputs = new[] { new { index = 1, start = 8.0, end = 10.0 }, new { index = 2, start = 10.0, end = 20.0 } },
            stableUntil = 19.5
        })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var detail = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}"));
        detail.GetProperty("status").GetString().Should().Be("done");
        detail.GetProperty("method").GetString().Should().Be("stream");
        detail.GetProperty("lineCount").GetInt32().Should().Be(3);
        var lines = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/lines?since=0"));
        lines.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("text").GetString())
             .Should().Equal("最初の文。", "途中で切れた文。", "最後の文。");
        lines.GetProperty("lines").EnumerateArray().Any(l => l.GetProperty("provisional").GetBoolean()).Should().BeFalse();
        lines.GetProperty("coveredRanges")[0].EnumerateArray().Select(v => v.GetDouble()).Should().Equal(0, 20);
        (await WithDbAsync(db => db.UserTranscriptionParts.CountAsync())).Should().Be(0);
        (await WithDbAsync(db => db.UserTranscriptionUsages.SumAsync(u => u.AudioSeconds))).Should().Be(20);

        (await JsonAsync(await PartAsync(id, 2, 28, Bytes(1, 2)), HttpStatusCode.Conflict)).GetProperty("error").GetString()
            .Should().Be("not-uploading");
        var again = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions", json: request));
        again.GetProperty("complete").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AbandonedStream_KeepsItsLines_AndPassiveCanContinueIt()
    {
        var request = new { source = "youtube", externalId = VideoId, method = "stream", durationSeconds = 300, totalBytes = 28 };
        var id = await StartAsync(request);
        (await PartAsync(id, 0, 0, StreamHead)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;
        (await PostResultAsync(jobId, new
        {
            audioSeconds = 10, lines = new[] { Line(1, 4, "一部。"), Line(8, 10, "切れ") }, runs = new[] { new { start = 0.0, end = 10.0 } },
            inputs = new[] { new { index = 1, start = 0.0, end = 10.0 } }, stableUntil = 8.0, keepFrom = 2
        })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            await db.UserTranscriptions.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, DateTime.UtcNow.AddHours(-3)));
        }

        using (var scope = factory.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<TranscriptionService>().SweepAsync(CancellationToken.None)).Should().Be(1);

        var lines = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}/lines?since=0"));
        lines.GetProperty("status").GetString().Should().Be("done");
        lines.GetProperty("lines").GetArrayLength().Should().Be(2);
        lines.GetProperty("lines").EnumerateArray().Any(l => l.GetProperty("provisional").GetBoolean()).Should().BeFalse();
        (await WithDbAsync(db => db.UserTranscriptionParts.CountAsync())).Should().Be(0);

        var passive = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions",
                                                      json: new { source = "youtube", externalId = VideoId, method = "passive" }));
        passive.GetProperty("id").GetGuid().Should().Be(id);
        passive.GetProperty("complete").GetBoolean().Should().BeFalse();
        passive.GetProperty("status").GetString().Should().Be("active");
        passive.GetProperty("coveredRanges")[0].EnumerateArray().Select(v => v.GetDouble()).Should().Equal(0, 10);
    }

    [Fact]
    public async Task StreamJobTheWorkerRejects_EndsTheStreamWithTheLinesItHas()
    {
        var request = new { source = "youtube", externalId = VideoId, method = "stream", durationSeconds = 300, totalBytes = 28 };
        var id = await StartAsync(request);
        (await PartAsync(id, 0, 0, StreamHead)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;
        (await PostResultAsync(jobId, new
        {
            audioSeconds = 10, lines = new[] { Line(1, 4, "一部。") }, runs = new[] { new { start = 0.0, end = 10.0 } },
            inputs = new[] { new { index = 1, start = 0.0, end = 10.0 } }, stableUntil = 10.0
        })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await PartAsync(id, 1, 16, Bytes(12, 2))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var second = (await LeaseOneAsync()).GetProperty("id").GetString()!;
        var fail = new HttpRequestMessage(HttpMethod.Post, $"/api/worker/jobs/{Uri.EscapeDataString(second)}/fail").WithWorker()
            .WithJsonContent(new { retryable = false, reason = "unreadable" });
        (await _client.SendAsync(fail)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var detail = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}"));
        detail.GetProperty("status").GetString().Should().Be("done");
        detail.GetProperty("lineCount").GetInt32().Should().Be(1);
        (await WithDbAsync(db => db.UserTranscriptionParts.CountAsync())).Should().Be(0);

        var row = await WithDbAsync(db => db.UserTranscriptions.SingleAsync(t => t.Id == id));
        row.ReceivedBytes.Should().Be(28);
        row.Complete.Should().BeFalse();
        (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/lookup?source=youtube&externalId={VideoId}")))
            .GetProperty("complete").GetBoolean().Should().BeFalse();
        (await JsonAsync(await SendAsync(HttpMethod.Post, "/api/transcriptions", json: request))).GetProperty("complete").GetBoolean()
            .Should().BeFalse();
    }

    [Fact]
    public async Task JobWhoseLeasesRunOut_FailsTheFileAtTheNextLease_Once()
    {
        var id = await QueueFileAsync();
        var attempts = factory.Services.GetRequiredService<IOptions<WorkerOptions>>().Value.MaxAttempts;
        var jobId = "";
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;
            jobId.Should().Be(TranscriptionService.JobId(id, true, 1));
            var extend = new HttpRequestMessage(HttpMethod.Post, $"/api/worker/jobs/{Uri.EscapeDataString(jobId)}/extend").WithWorker()
                .WithJsonContent(new { leaseSeconds = 1 });
            (await _client.SendAsync(extend)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            await Task.Delay(1100);
        }

        (await LeaseAsync()).GetArrayLength().Should().Be(0);

        var detail = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}"));
        detail.GetProperty("status").GetString().Should().Be("failed");
        detail.GetProperty("failureReason").GetString().Should().Be("failed");
        (await WithDbAsync(db => db.UserTranscriptionParts.CountAsync())).Should().Be(0);

        await factory.Services.GetRequiredService<IWorkerJobQueue>().Signals.SignalFailedAsync(jobId);
        (await WithDbAsync(db => db.UserTranscriptionUsages.SumAsync(u => u.Failures))).Should().Be(1);
    }

    [Fact]
    public async Task Status_AnswersForTheCallersOwnRows_AndCapsTheIds()
    {
        var mine = await QueueFileAsync(title: "Mine");
        var waiting = await StartAsync(new { source = "web", method = "whole", durationSeconds = 60, totalBytes = 20 });
        var theirs = await QueueFileAsync(TestUsers.UserB, "Theirs");
        (await LeaseOneAsync()).GetProperty("id").GetString().Should().Be(TranscriptionService.JobId(mine, true, 1));

        var url = $"/api/transcriptions/status?ids={mine},{theirs},{Guid.NewGuid()},{waiting}";
        var items = (await JsonAsync(await SendAsync(HttpMethod.Get, url))).GetProperty("items");
        items.EnumerateArray().Select(i => (i.GetProperty("id").GetGuid(), i.GetProperty("status").GetString()))
             .Should().BeEquivalentTo(new[] { (mine, "running"), (waiting, "uploading") });

        (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/transcriptions/status?ids="))).GetProperty("items").GetArrayLength().Should().Be(0);

        var tooMany = string.Join(',', Enumerable.Range(0, TranscriptionService.MaxStatusIds + 1).Select(_ => Guid.NewGuid()));
        (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/transcriptions/status?ids={tooMany}"), HttpStatusCode.BadRequest))
            .GetProperty("error").GetString().Should().Be("too-many-ids");
        (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/transcriptions/status?ids=nope"), HttpStatusCode.BadRequest))
            .GetProperty("error").GetString().Should().Be("ids");
    }

    [Fact]
    public async Task List_CarriesTheUploadLimits()
    {
        var limits = (await JsonAsync(await SendAsync(HttpMethod.Get, "/api/transcriptions"))).GetProperty("limits");

        limits.GetProperty("maxFileBytes").GetInt64().Should().Be(64);
        limits.GetProperty("maxFileSeconds").GetDouble().Should().Be(6 * 3600);
        limits.GetProperty("partBytes").GetInt32().Should().Be(16);
        limits.GetProperty("titleMaxLength").GetInt32().Should().Be(UserTranscription.TitleMaxLength);
        limits.GetProperty("fairUseHoursPerDay").GetDouble().Should().Be(TranscriptionWebApplicationFactory.FairUseHours);
    }

    [Fact]
    public async Task PassiveUpload_ThatIsNotKept_LeavesNoFileBehind()
    {
        var id = await StartAsync(new { source = "youtube", externalId = VideoId, method = "passive", mimeType = "audio/webm" });

        (await SegmentAsync(id, 0, 3, Bytes(3, 9).Concat(Bytes(8, 1)).ToArray())).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SegmentAsync(id, 0, 0, Bytes(8, 2))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await JsonAsync(await SegmentAsync(id, 1, 0, Bytes(8, 3), stream: "s2"), HttpStatusCode.Conflict)).GetProperty("error").GetString()
            .Should().Be("init-required");

        var prefix = $"transcribe/{TestUsers.UserA}/{id:N}/";
        var cdn = factory.Services.GetRequiredService<StubCdnService>();
        List<string> uploaded;
        lock (cdn.SecureUploads) uploaded = cdn.SecureUploads.Where(p => p.StartsWith(prefix)).ToList();
        List<string> deleted;
        lock (cdn.Deletions) deleted = cdn.Deletions.Where(p => p.StartsWith(prefix)).ToList();
        var stored = await WithDbAsync(db => db.UserTranscriptionParts.Where(p => p.TranscriptionId == id).Select(p => p.StoragePath).ToListAsync());

        stored.Should().HaveCount(2);
        uploaded.Should().HaveCount(4);
        uploaded.Except(deleted).Should().BeEquivalentTo(stored);
    }

    [Fact]
    public async Task Sweep_EndsIdleSessions_RemovesAbandonedUploads_AndFailsLostJobs()
    {
        var session = await StartAsync(new { source = "youtube", externalId = VideoId, method = "passive" });
        var abandoned = await StartAsync(new { source = "web", method = "whole", durationSeconds = 60, totalBytes = 20 });
        var lost = await QueueFileAsync(title: "Lost");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var old = DateTime.UtcNow.AddHours(-3);
            await db.UserTranscriptions.Where(t => t.Id == session).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUploadAt, old));
            await db.UserTranscriptions.Where(t => t.Id == abandoned).ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, old));
            await db.UserTranscriptions.Where(t => t.Id == lost)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.JobQueuedAt, old).SetProperty(t => t.JobId, "tr.missing.w1"));
        }

        using (var scope = factory.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<TranscriptionService>().SweepAsync(CancellationToken.None)).Should().Be(3);

        (await WithDbAsync(db => db.UserTranscriptions.Where(t => t.Id == session).Select(t => t.Status).SingleAsync()))
            .Should().Be(TranscriptionStatus.Done);
        (await WithDbAsync(db => db.UserTranscriptions.AnyAsync(t => t.Id == abandoned))).Should().BeFalse();
        var failed = await WithDbAsync(db => db.UserTranscriptions.SingleAsync(t => t.Id == lost));
        failed.Status.Should().Be(TranscriptionStatus.Failed);
        failed.FailureReason.Should().Be("failed");
    }

    [Fact]
    public async Task AdminUsage_ShowsHoursPerUserAndNeverTheText()
    {
        var id = await QueueFileAsync(title: "Episode 1");
        var jobId = (await LeaseOneAsync()).GetProperty("id").GetString()!;
        (await PostResultAsync(jobId, new { audioSeconds = 1800, lines = new[] { Line(1, 2, "秘密の文。") } })).StatusCode
            .Should().Be(HttpStatusCode.NoContent);

        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/transcriptions/usage").WithUser(TestUsers.UserA)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var usage = await JsonAsync(await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/transcriptions/usage").WithAdmin()));
        usage.GetProperty("days")[0].GetProperty("totals").GetProperty("audioSeconds").GetDouble().Should().Be(1800);
        usage.GetProperty("days")[0].GetProperty("secondsByChannel").GetProperty("web").GetDouble().Should().Be(1800);
        var top = usage.GetProperty("top24Hours")[0];
        top.GetProperty("userId").GetString().Should().Be(TestUsers.UserA);
        top.GetProperty("share").GetDouble().Should().Be(1);
        usage.GetProperty("queue").GetProperty("waitingFiles").GetInt64().Should().Be(0);

        var response = await _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/admin/transcriptions/users/{TestUsers.UserA}").WithAdmin());
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().Contain("Episode 1").And.NotContain("秘密");
        JsonDocument.Parse(raw).RootElement.GetProperty("items")[0].GetProperty("id").GetGuid().Should().Be(id);
    }

    [Fact]
    public async Task Delete_RemovesTheRowAndItsAudio()
    {
        var id = await StartAsync(new { source = "web", method = "whole", durationSeconds = 60, totalBytes = 20 });
        (await SendAsync(HttpMethod.Put, $"/api/transcriptions/{id}/parts/0?offset=0", body: Bytes(16, 1))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await SendAsync(HttpMethod.Delete, $"/api/transcriptions/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        factory.Services.GetRequiredService<StubCdnService>().Deletions.Should().Contain($"transcribe/{TestUsers.UserA}/{id:N}/0");
        (await SendAsync(HttpMethod.Get, $"/api/transcriptions/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Jiten.Api.Helpers;
using Jiten.Api.Services.UserVoices;
using Jiten.Core;
using Jiten.Core.Data.Speech;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Jiten.Api.Services.Worker;

public sealed record SpeechJobRequest(string Voice, SpeechClipKind Kind, string Hash, string PayloadJson, UserVoiceReference? Reference = null,
                                      int Take = 0)
{
    /// <summary>A retake gets its own job, so it never joins the first take's queue entry or picks up its parked result.</summary>
    public string JobId => Take == 0 ? WorkerSpeechService.JobId(Voice, Kind, Hash) : $"{WorkerSpeechService.JobId(Voice, Kind, Hash)}.t{Take}";

    public string QueueVoice => Reference == null ? Voice : UserVoiceIds.QueueVoice;

    public SpeechClipTarget Target => new(Voice, Kind, Hash, Reference?.UserId, Reference?.Key ?? 0);

    public WorkerJobSpec ToSpec() =>
        new(JobId, Kind == SpeechClipKind.Word ? WorkerJobKinds.SpeechWord : WorkerJobKinds.SpeechSentence, QueueVoice, PayloadJson,
            JsonSerializer.Serialize(Target));
}

public sealed record SpeechClipTarget(string Voice, SpeechClipKind Kind, string Hash, string? OwnerId, int UserVoiceKey)
{
    [JsonIgnore]
    public bool IsUserVoice => OwnerId != null;

    [JsonIgnore]
    public string Path => OwnerId == null
        ? SpeechClipLocation.CatalogPath(Voice, Kind, Hash)
        : SpeechClipLocation.UserVoicePath(OwnerId, UserVoiceKey, Kind, Hash);
}

public enum PrewarmStatus
{
    Cached,
    Queued,
    Skipped
}

public enum ResultAcceptance
{
    Accepted,
    NotLeased,
    Invalid
}

public sealed class WorkerSpeechService(
    IWorkerJobQueue queue,
    IOptions<WorkerOptions> options,
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    UserVoiceService userVoices,
    TimeProvider time,
    ILogger<WorkerSpeechService> logger)
{
    private static readonly TimeSpan LeasePollInterval = TimeSpan.FromSeconds(2);
    private const int MaxLeaseBatch = 32;
    private const int MaxRecipeVersionLength = 64;

    private readonly WorkerOptions _options = options.Value;

    public int MaxPrewarmItems => _options.MaxPrewarmItems;

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    public static string JobId(string voice, SpeechClipKind kind, string hash) => $"{voice}.{SpeechClipLocation.KindLetter(kind)}.{hash}";

    /// <summary>The hash covers every fact sent to the worker, so a change in any of them yields a new clip.</summary>
    public static SpeechJobRequest ForWord(string voice, WordSpeechFacts facts, UserVoiceReference? reference = null)
    {
        var payload = JsonSerializer.Serialize(new
        {
            voice, text = facts.Text, reading = facts.Reading, readingUnambiguous = facts.ReadingUnambiguous,
            usuallyKana = facts.UsuallyKana, pitchAccent = facts.PitchAccent
        }, PayloadJson);
        return new SpeechJobRequest(voice, SpeechClipKind.Word, WordHash(facts), WithReference(payload, reference), reference);
    }

    /// <summary>A user voice job tells the worker which recordings to fetch; catalogue payloads stay exactly as they were.</summary>
    private static string WithReference(string payload, UserVoiceReference? reference)
    {
        if (reference == null) return payload;
        var node = JsonNode.Parse(payload)!.AsObject();
        node["reference"] = new JsonObject { ["voice"] = reference.Key, ["number"] = reference.MarkNumber, ["clips"] = reference.Clips };
        return node.ToJsonString(PayloadJson);
    }

    public static string WordHash(WordSpeechFacts facts) =>
        SpeechClipLocation.Hash(SpeechClipKind.Word,
            $"{facts.Text}|{facts.Reading}|{(facts.ReadingUnambiguous ? 1 : 0)}|{(facts.UsuallyKana ? 1 : 0)}|{facts.PitchAccent?.ToString() ?? "-"}");

    public static SpeechJobRequest ForSentence(string voice, string text, UserVoiceReference? reference = null)
    {
        var payload = JsonSerializer.Serialize(new { voice, text }, PayloadJson);
        return new SpeechJobRequest(voice, SpeechClipKind.Sentence, SpeechClipLocation.Hash(SpeechClipKind.Sentence, text),
                                    WithReference(payload, reference), reference);
    }

    /// <summary>The hash stays the clip's own, so the result replaces the stored clip; the take number asks the worker for a different rendering.</summary>
    public static SpeechJobRequest Retake(string voice, SpeechClipKind kind, string hash, string payloadJson, int take, string? sentenceReading,
                                          UserVoiceReference? reference = null)
    {
        var node = JsonNode.Parse(payloadJson)!.AsObject();
        node["take"] = take;
        if (sentenceReading != null) node["reading"] = sentenceReading;
        return new SpeechJobRequest(voice, kind, hash, WithReference(node.ToJsonString(PayloadJson), reference), reference, take);
    }

    public Task<byte[]?> ReadStoredClipAsync(SpeechJobRequest request, CancellationToken ct) => TryReadIndexedClipAsync(request, ct);

    /// <summary>Null means the retake is queued without an expiry and replaces the clip once a worker takes it.</summary>
    public async Task<byte[]?> RetakeAsync(SpeechJobRequest request, CancellationToken ct)
    {
        try
        {
            return await EnqueueAndWaitAsync(request, WorkerJobClass.Bulk, requester: null, bypassCap: true, ct);
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            logger.LogWarning(ex, "Worker queue unavailable, retake of {Voice} not queued", request.Voice);
            return null;
        }
    }

    /// <summary>Never waits for generation: indexed or parked clips report cached, everything else joins the soon class in request order.</summary>
    public async Task<IReadOnlyList<PrewarmStatus>> PrewarmAsync(IReadOnlyList<SpeechJobRequest?> jobs, WorkerRequester requester, bool bypassCap,
                                                                 CancellationToken ct)
    {
        var statuses = Enumerable.Repeat(PrewarmStatus.Skipped, jobs.Count).ToArray();
        var candidates = jobs.Select((job, index) => (Job: job, Index: index)).Where(c => c.Job != null).ToList();
        if (candidates.Count == 0) return statuses;

        var indexed = new HashSet<(string Voice, SpeechClipKind Kind, string Hash)>();
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            foreach (var kind in candidates.Select(c => c.Job!.Kind).Distinct())
            {
                var ofKind = candidates.Where(c => c.Job!.Kind == kind).ToList();
                var voices = ofKind.Select(c => c.Job!.Voice).Distinct().ToList();
                var hashes = ofKind.Select(c => c.Job!.Hash).Distinct().ToList();
                var rows = await db.SpeechClips.AsNoTracking()
                                   .Where(c => voices.Contains(c.VoiceId) && c.Kind == kind && hashes.Contains(c.Hash))
                                   .Select(c => new { c.VoiceId, c.Hash })
                                   .ToListAsync(ct);
                foreach (var row in rows) indexed.Add((row.VoiceId, kind, row.Hash));
            }
        }

        try
        {
            var pending = candidates.Where(c => !indexed.Contains((c.Job!.Voice, c.Job.Kind, c.Job.Hash))).ToList();
            var parked = await Task.WhenAll(pending.Select(c => queue.IsParkedAsync(c.Job!.JobId)));
            for (var i = 0; i < pending.Count; i++)
                if (parked[i]) indexed.Add((pending[i].Job!.Voice, pending[i].Job!.Kind, pending[i].Job!.Hash));

            foreach (var (job, index) in candidates)
            {
                if (indexed.Contains((job!.Voice, job.Kind, job.Hash)))
                {
                    statuses[index] = PrewarmStatus.Cached;
                    continue;
                }

                var outcome = await queue.EnqueueAsync(job.ToSpec(), WorkerJobClass.Soon, requester, bypassCap);
                statuses[index] = outcome is EnqueueOutcome.Created or EnqueueOutcome.Joined ? PrewarmStatus.Queued : PrewarmStatus.Skipped;
            }
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            logger.LogWarning(ex, "Worker queue unavailable, prewarm skipped");
        }

        return statuses;
    }

    /// <summary>Null means fall back.</summary>
    public async Task<byte[]?> GetAsync(SpeechJobRequest request, WorkerRequester requester, bool bypassCap, CancellationToken ct)
    {
        var indexed = await TryReadIndexedClipAsync(request, ct);
        if (indexed != null) return indexed;

        try
        {
            return await EnqueueAndWaitAsync(request, WorkerJobClass.Soon, requester, bypassCap, ct);
        }
        catch (Exception ex) when (ex is RedisException or RedisTimeoutException)
        {
            logger.LogWarning(ex, "Worker queue unavailable, answering {Voice} with the fallback voice", request.Voice);
            return null;
        }
    }

    /// <summary>With no live worker the job is only queued in <paramref name="classWithoutWorker"/>. The waiter is registered before the parked check, so a result that lands in between still wakes it.</summary>
    private async Task<byte[]?> EnqueueAndWaitAsync(SpeechJobRequest request, WorkerJobClass classWithoutWorker, WorkerRequester? requester,
                                                    bool bypassCap, CancellationToken ct)
    {
        var jobId = request.JobId;
        using var waiter = queue.Signals.Register(jobId);
        var parked = await queue.GetParkedResultAsync(jobId);
        if (parked != null) return parked;

        if (!await queue.IsVoiceLiveAsync(request.QueueVoice))
        {
            await queue.EnqueueAsync(request.ToSpec(), classWithoutWorker, requester, bypassCap);
            return null;
        }

        var outcome = await queue.EnqueueAsync(request.ToSpec(), WorkerJobClass.Waiting, requester, bypassCap);
        if (outcome is EnqueueOutcome.CapExceeded or EnqueueOutcome.RecentlyFailed) return null;

        byte[]? audio;
        try
        {
            audio = await WaitForResultAsync(jobId, waiter, ct);
        }
        catch (OperationCanceledException)
        {
            _ = DemoteQuietlyAsync(jobId);
            throw;
        }

        if (audio == null) await queue.DemoteToSoonAsync(jobId);
        return audio;
    }

    /// <summary>Waits up to the fallback delay for the job to start, then up to the hard cap for a started job to finish; null means fall back.</summary>
    private async Task<byte[]?> WaitForResultAsync(string jobId, WorkerSignals.OutcomeWaiter waiter, CancellationToken ct)
    {
        var started = time.GetTimestamp();

        var signal = await WaitForSignalAsync(waiter, TimeSpan.FromMilliseconds(_options.FallbackDelayMs), ct);
        if (signal.HasValue)
            return signal == WorkerJobSignal.Done ? await queue.GetParkedResultAsync(jobId) : null;

        if (await queue.GetStateAsync(jobId) != WorkerJobState.Leased)
            return await queue.GetParkedResultAsync(jobId);

        var remaining = TimeSpan.FromMilliseconds(_options.HardWaitMs) - time.GetElapsedTime(started);
        if (remaining > TimeSpan.Zero)
        {
            signal = await WaitForSignalAsync(waiter, remaining, ct);
            if (signal == WorkerJobSignal.Failed) return null;
        }

        return await queue.GetParkedResultAsync(jobId);
    }

    private async Task<WorkerJobSignal?> WaitForSignalAsync(WorkerSignals.OutcomeWaiter waiter, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await waiter.Outcome.WaitAsync(timeout, time, ct);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private async Task DemoteQuietlyAsync(string jobId)
    {
        try
        {
            await queue.DemoteToSoonAsync(jobId);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Demote after a cancelled wait failed for {JobId}", jobId);
        }
    }

    private async Task<byte[]?> TryReadIndexedClipAsync(SpeechJobRequest request, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        var indexed = await db.SpeechClips.AsNoTracking()
                              .AnyAsync(c => c.VoiceId == request.Voice && c.Kind == request.Kind && c.Hash == request.Hash, ct);
        if (!indexed) return null;

        var target = request.Target;
        var cdn = scope.ServiceProvider.GetRequiredService<ICdnService>();
        if (target.IsUserVoice) return await cdn.DownloadFile(target.Path, secure: true);

        var url = cdn.GetCdnUrl(target.Path);
        try
        {
            var audio = await httpClientFactory.GetFileOrNullAsync(url, ct);
            if (audio == null) logger.LogWarning("Indexed speech clip missing on the CDN: {Url}", url);
            return audio;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Indexed speech clip fetch failed: {Url}", url);
            return null;
        }
    }

    /// <summary>A poll the worker abandoned never keeps a job: jobs leased as the abort lands go back unchanged.</summary>
    public async Task<IReadOnlyList<LeasedWorkerJob>> HoldLeaseAsync(string workerId, IReadOnlyCollection<string> capabilities,
                                                                     IReadOnlyCollection<string> voices, int max, int waitSeconds,
                                                                     CancellationToken ct)
    {
        var canSpeak = capabilities.Contains(WorkerJobKinds.SpeechCapability) && voices.Count > 0;
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 0, _options.MaxLeaseWaitSeconds));
        var liveRefresh = TimeSpan.FromSeconds(_options.LiveWindowSeconds / 3.0);
        DateTimeOffset? liveRecordedAt = null;
        max = Math.Clamp(max, 1, MaxLeaseBatch);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var wake = queue.Signals.NextJobsSignal;
            if (canSpeak)
            {
                var now = time.GetUtcNow();
                if (liveRecordedAt == null || now - liveRecordedAt >= liveRefresh)
                {
                    await queue.RecordPollAsync(voices);
                    liveRecordedAt = now;
                }

                var jobs = await queue.LeaseAsync(workerId, voices, max);
                if (jobs.Count > 0)
                {
                    if (!ct.IsCancellationRequested) return jobs;
                    foreach (var job in jobs) await queue.ReleaseAsync(job.Id, workerId);
                    ct.ThrowIfCancellationRequested();
                }
            }

            var remaining = deadline - time.GetUtcNow();
            if (remaining <= TimeSpan.Zero) return [];

            try
            {
                await wake.WaitAsync(remaining < LeasePollInterval ? remaining : LeasePollInterval, time, ct);
            }
            catch (TimeoutException)
            {
            }
        }
    }

    public async Task<(ResultAcceptance Acceptance, string? Error)> AcceptResultAsync(string jobId, string workerId, byte[] audio,
                                                                                     string? recipeVersion)
    {
        if (!await queue.IsLeasedToAsync(jobId, workerId)) return (ResultAcceptance.NotLeased, null);

        var error = Validate(audio, recipeVersion);
        if (error != null)
        {
            logger.LogWarning("Worker {WorkerId} posted an invalid result for {JobId}: {Error}", workerId, jobId, error);
            await queue.FailAsync(jobId, workerId, retryable: true);
            return (ResultAcceptance.Invalid, error);
        }

        var target = await queue.CompleteAsync(jobId, workerId, audio);
        if (target == null) return (ResultAcceptance.NotLeased, null);

        var clip = ParseTarget(target);
        if (clip == null)
            logger.LogWarning("Job {JobId} has no clip target; its result is parked but not stored", jobId);
        else
            _ = Task.Run(() => StoreClipAsync(clip, audio, recipeVersion!, workerId));
        return (ResultAcceptance.Accepted, null);
    }

    private static SpeechClipTarget? ParseTarget(string target)
    {
        if (target.Length == 0) return null;
        try
        {
            return JsonSerializer.Deserialize<SpeechClipTarget>(target);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string? Validate(byte[] audio, string? recipeVersion)
    {
        if (string.IsNullOrWhiteSpace(recipeVersion)) return "Missing recipe version";
        if (recipeVersion.Length > MaxRecipeVersionLength) return "Recipe version too long";
        if (audio.Length == 0) return "Empty body";
        if (audio.Length > _options.MaxResultBytes) return "Result too large";
        if (!OggOpusValidator.TryGetDuration(audio, out var seconds, out var error)) return error;
        if (seconds > _options.MaxClipSeconds) return "Clip too long";
        return null;
    }

    /// <summary>The clip row is written only after the upload succeeds, so the index never points at a missing file.</summary>
    private async Task StoreClipAsync(SpeechClipTarget target, byte[] audio, string recipeVersion, string workerId)
    {
        var path = target.Path;
        try
        {
            if (target.IsUserVoice && !await userVoices.ExistsAsync(target.UserVoiceKey)) return;

            using var scope = scopeFactory.CreateScope();
            var cdn = scope.ServiceProvider.GetRequiredService<ICdnService>();
            await cdn.UploadFile(audio, path, secure: target.IsUserVoice);

            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            var existing = await db.SpeechClips.FirstOrDefaultAsync(c => c.VoiceId == target.Voice && c.Kind == target.Kind && c.Hash == target.Hash);
            if (existing == null)
            {
                db.SpeechClips.Add(new SpeechClip
                {
                    VoiceId = target.Voice, Kind = target.Kind, Hash = target.Hash, RecipeVersion = recipeVersion, WorkerId = workerId,
                    CreatedAt = time.GetUtcNow().UtcDateTime, ByteSize = audio.Length
                });
                await db.SaveChangesAsync();
                return;
            }

            existing.RecipeVersion = recipeVersion;
            existing.WorkerId = workerId;
            existing.CreatedAt = time.GetUtcNow().UtcDateTime;
            existing.ByteSize = audio.Length;
            await db.SaveChangesAsync();
            if (!target.IsUserVoice) await cdn.PurgeUrl(cdn.GetCdnUrl(path));
        }
        catch (DbUpdateException ex)
        {
            logger.LogDebug(ex, "Speech clip row already present: {Path}", path);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Storing speech clip failed: {Path}", path);
        }
    }
}

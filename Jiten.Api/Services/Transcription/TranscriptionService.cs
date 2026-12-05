using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jiten.Api.Helpers;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.User;
using Jiten.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Services.Transcription;

/// <summary>Uploaded audio lives in the private storage zone only until its lines are stored; the lines are all that is kept.</summary>
public sealed partial class TranscriptionService(
    UserDbContext db,
    ICdnService cdn,
    IWorkerJobQueue queue,
    NotificationService notifications,
    TranscriptionVocabularyBuilder vocabularyBuilder,
    IDiscordReportNotifier adminAlerts,
    IOptions<TranscriptionOptions> optionsAccessor,
    TimeProvider time,
    ILogger<TranscriptionService> logger)
{
    private const int OwnerLockClass = 0x545243;
    private const int RowLockClass = 0x545252;
    private const int PageSize = 50;
    public const int MaxStatusIds = 50;
    private const int MaxChanges = 64;
    private const int MaxTermChars = 50;
    private const int CdnDeleteParallelism = 8;
    private const double LineEdgeTolerance = 0.01;

    private const string DirectStreamId = "direct";
    public const string UnreadableReason = "unreadable";
    public const string FailedReason = "failed";

    private readonly TranscriptionOptions _options = optionsAccessor.Value;

    /// <summary>Storage paths of parts removed in the open transaction; the files go only once it commits, so a rollback never leaves a part without its file.</summary>
    private readonly List<string> _filesToDelete = [];

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>The files a user has waiting for the worker; the same filter as the partial index that serves it.</summary>
    private static readonly Expression<Func<UserTranscription, bool>> IsWaitingFile = t =>
        t.Method != TranscriptionMethod.Passive
        && (t.Status == TranscriptionStatus.Uploading || t.Status == TranscriptionStatus.Queued || t.Status == TranscriptionStatus.Finishing);

    private static readonly Expression<Func<UserTranscription, Summary>> ToSummary = t =>
        new Summary(t.Id, t.Source, t.ExternalId, t.Title, t.Channel, t.Method, t.Status, t.AudioSeconds, t.DeclaredSeconds, t.LineCount,
                    t.CreatedAt, t.CompletedAt, t.FailureReason, t.JobId);

    [GeneratedRegex("^[A-Za-z0-9_-]{6,20}$")]
    private static partial Regex ExternalIdRegex();

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,64}$")]
    private static partial Regex StreamIdRegex();

    public TranscriptionLimits Limits => new(_options.MaxFileBytes, _options.MaxFileSeconds, _options.MaxPartBytes, UserTranscription.TitleMaxLength,
                                             _options.FairUseHoursPerDay);

    public async Task<TranscriptionOutcome<TranscriptionStartResponse>> StartAsync(string userId, TranscriptionStartRequest request,
                                                                                  CancellationToken ct)
    {
        var method = TranscriptionMethod.Whole;
        if (!string.IsNullOrWhiteSpace(request.Method) && !WireName<TranscriptionMethod>.TryParse(request.Method, out method))
            return Invalid("method", "Unknown method.");
        return await StartAsync(userId, request, method, ct);
    }

    private async Task<TranscriptionOutcome<TranscriptionStartResponse>> StartAsync(string userId, TranscriptionStartRequest request,
                                                                                   TranscriptionMethod method, CancellationToken ct)
    {
        if (!WireName<TranscriptionSource>.TryParse(request.Source, out var source))
            return Invalid("source", "Unknown source.");
        if (!_options.AllowedMethods.Contains(WireName<TranscriptionMethod>.Of(method)))
            return new TranscriptionRefusal(TranscriptionError.Conflict, "method-unavailable", "This way of sending audio is turned off at the moment.");

        var isFile = method != TranscriptionMethod.Passive;
        if (method != TranscriptionMethod.Whole && source != TranscriptionSource.YouTube)
            return Invalid("method", "Only a video being watched can be sent in pieces.");

        if (!string.IsNullOrWhiteSpace(request.Language) && !request.Language.Trim().StartsWith("ja", StringComparison.OrdinalIgnoreCase))
            return Invalid("language", "Only Japanese audio can be transcribed.");

        string? externalId = null;
        if (source == TranscriptionSource.YouTube && !TryExternalId(request.ExternalId, out externalId))
            return MissingExternalId();

        if (!double.IsFinite(request.DurationSeconds) || request.DurationSeconds < 0)
            return Invalid("duration", "Invalid duration.");
        if (request.DurationSeconds > _options.MaxFileSeconds)
            return Invalid("too-long", $"The audio is longer than {_options.MaxFileSeconds / 3600:0.#} hours.");
        if (isFile && (request.TotalBytes < 0 || request.TotalBytes > _options.MaxFileBytes))
            return TooLarge();
        if (method == TranscriptionMethod.Stream && request.TotalBytes == 0)
            return Invalid("total-bytes", "The size of the audio is required.");

        await using var transaction = await BeginAsync(ct);
        await db.Database.LockForTransactionAsync(OwnerLockClass, userId, ct);

        var existingId = externalId == null
            ? null
            : await db.UserTranscriptions.Where(t => t.UserId == userId && t.Source == source && t.ExternalId == externalId)
                      .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        var row = existingId == null ? null : await LockRowAsync(existingId.Value, userId, ct);

        if (row is { Complete: true })
            return Started(row, complete: true);
        if (row is { Method: TranscriptionMethod.Whole, Status: TranscriptionStatus.Queued }
            or { Method: TranscriptionMethod.Stream, Status: TranscriptionStatus.Finishing })
            return new TranscriptionRefusal(TranscriptionError.Conflict, "in-progress", "This video is already being transcribed.");

        if (row == null && await db.UserTranscriptions.CountAsync(t => t.UserId == userId, ct) >= _options.MaxStoredTranscripts)
            return Limit("storage-full", "You have reached the number of transcriptions an account can keep. Delete some to add new ones.");

        var waiting = await WaitingFileSecondsAsync(userId, row?.Id, ct);
        if (isFile && waiting.Count >= _options.MaxWaitingFiles)
            return Limit("too-many-waiting", "Too many of your files are waiting. Try again when some have finished.");

        if (await FairUseRefusalAsync(userId, waiting.Sum(), isFile ? request.DurationSeconds : 0, ct) is { } refusal)
            return await RefuseFairUseAsync(transaction, userId, UserTranscription.ChannelFor(source, method), refusal, ct);

        if (method == TranscriptionMethod.Passive)
        {
            var open = await db.UserTranscriptions
                               .Where(t => t.UserId == userId && t.Id != existingId && t.Method == TranscriptionMethod.Passive
                                           && (t.Status == TranscriptionStatus.Active || t.Status == TranscriptionStatus.Finishing))
                               .Select(t => t.Id)
                               .ToListAsync(ct);
            foreach (var otherId in open)
            {
                if (await LockRowAsync(otherId, userId, ct) is { Status: TranscriptionStatus.Active or TranscriptionStatus.Finishing } other)
                    await CloseSessionAsync(other, ct);
            }
        }

        var now = Now;
        if (row == null)
        {
            row = new UserTranscription { Id = Guid.NewGuid(), UserId = userId, Source = source, ExternalId = externalId, CreatedAt = now };
            db.UserTranscriptions.Add(row);
        }
        else
        {
            DropParts(await PartsAsync(row.Id, ct), _ => true);
            SettleLines(row);
            ClearJob(row);
            ResetSegments(row);
        }

        row.Method = method;
        row.Status = isFile ? TranscriptionStatus.Uploading : TranscriptionStatus.Active;
        row.Title = CleanText(request.Title, UserTranscription.TitleMaxLength) ?? row.Title;
        if (row.Title.Length == 0) row.Title = externalId ?? "Untitled";
        row.Channel = CleanText(request.Channel, UserTranscription.ChannelMaxLength) ?? row.Channel;
        row.Terms = CleanTerms(request.Terms) ?? row.Terms;
        row.DeclaredSeconds = request.DurationSeconds;
        row.TotalBytes = isFile ? request.TotalBytes : 0;
        row.ReceivedBytes = 0;
        row.PartCount = 0;
        row.Complete = false;
        row.FailureReason = null;
        row.UpdatedAt = now;
        row.LastUploadAt = now;

        await CommitAsync(transaction, ct);
        return Started(row, complete: false);
    }

    private TranscriptionStartResponse Started(UserTranscription row, bool complete) =>
        new(row.Id, StatusName(row.Status), complete ? [] : _options.AllowedMethods, complete, row.Revision,
            TranscriptionJson.Ranges(row.CoveredRanges));

    /// <summary>The caller has already capped the body at <see cref="TranscriptionOptions.MaxPartBytes"/>.</summary>
    public async Task<TranscriptionRefusal?> UploadPartAsync(string userId, Guid id, int number, long offset, byte[] bytes, CancellationToken ct)
    {
        if (bytes.Length == 0) return Invalid("empty", "The part is empty.");

        await using var transaction = await BeginAsync(ct);
        var row = await LockRowAsync(id, userId, ct);
        if (row == null) return NotFound();
        if (row.Method == TranscriptionMethod.Passive || row.Status != TranscriptionStatus.Uploading)
            return NotUploading();

        var refusal = row.Method == TranscriptionMethod.Stream
            ? await StoreStreamPartAsync(row, number, offset, bytes, ct)
            : await StoreWholePartAsync(row, number, offset, bytes, ct);
        if (refusal == null) await CommitAsync(transaction, ct);
        return refusal;
    }

    /// <summary>The last part may be sent again and replaces the stored one, so a client can retry a part whose answer it never saw.</summary>
    private async Task<TranscriptionRefusal?> StoreWholePartAsync(UserTranscription row, int number, long offset, byte[] bytes, CancellationToken ct)
    {
        var replaced = number == row.PartCount - 1
            ? await db.UserTranscriptionParts.FirstOrDefaultAsync(p => p.TranscriptionId == row.Id && p.Sequence == number, ct)
            : null;
        var start = row.ReceivedBytes - (replaced?.Bytes ?? 0);
        if ((replaced == null && number != row.PartCount) || offset != start) return OutOfOrder();
        if (start + bytes.Length > FileLimit(row)) return TooLarge();

        var path = PartPath(row, $"{number}");
        await cdn.UploadFile(bytes, path, secure: true);
        if (replaced == null)
        {
            AddPart(row, number, TranscriptionPartRole.Audio, null, path, bytes.Length);
            row.PartCount++;
        }
        else
        {
            replaced.Bytes = bytes.Length;
        }

        row.ReceivedBytes = start + bytes.Length;
        MarkUpload(row);
        return null;
    }

    /// <summary>Parts of a stream are transcribed as they arrive, so one already stored is not replaced: a repeat of the last part is answered as stored.</summary>
    private async Task<TranscriptionRefusal?> StoreStreamPartAsync(UserTranscription row, int number, long offset, byte[] bytes, CancellationToken ct)
    {
        if (number == row.PartCount - 1 && offset < row.ReceivedBytes) return null;
        if (number != row.PartCount || offset != row.ReceivedBytes) return OutOfOrder();
        if (row.ReceivedBytes + bytes.Length > FileLimit(row)) return TooLarge();

        var mediaStart = 0;
        if (number == 0)
        {
            mediaStart = TranscriptionStreamHead.InitLength(bytes);
            if (mediaStart <= 0) return Invalid("unreadable-head", "The first part must hold the start of a WebM or fragmented MP4 audio file.");
            await StorePartAsync(row, "dinit", bytes[..mediaStart], 0, TranscriptionPartRole.Init, DirectStreamId);
        }

        for (var at = mediaStart; at < bytes.Length; at += _options.StreamInputBytes)
        {
            var sequence = ++row.LastSegmentSequence;
            await StorePartAsync(row, $"d{sequence}", bytes[at..Math.Min(bytes.Length, at + _options.StreamInputBytes)], sequence,
                                 TranscriptionPartRole.Audio, DirectStreamId);
        }

        row.PartCount++;
        row.ReceivedBytes += bytes.Length;
        MarkUpload(row);
        await db.SaveChangesAsync(ct);
        await DispatchSegmentsAsync(row, await PartsAsync(row.Id, ct), ct);
        return null;
    }

    /// <summary>The audio is stored before the row is locked, under names no other upload can take; whatever is not kept is deleted again.</summary>
    public async Task<TranscriptionRefusal?> UploadSegmentAsync(string userId, Guid id, int sequence, string? streamId, double timestampOffset,
                                                               int initLength, byte[] bytes, CancellationToken ct)
    {
        if (streamId == null || !StreamIdRegex().IsMatch(streamId)) return Invalid("stream", "Invalid stream ID.");
        if (!double.IsFinite(timestampOffset) || Math.Abs(timestampOffset) > 1_000_000) return Invalid("timestamp-offset", "Invalid timestamp offset.");
        if (initLength < 0 || initLength > bytes.Length) return Invalid("init", "Invalid init length.");
        if (bytes.Length == initLength) return Invalid("empty", "The upload holds no audio.");

        var initPath = initLength > 0 ? PartPath(userId, id, $"i{Guid.NewGuid():N}") : null;
        var audioPath = PartPath(userId, id, $"s{Guid.NewGuid():N}");
        var uploaded = new List<string>();
        var kept = false;
        try
        {
            if (initPath != null)
            {
                await cdn.UploadFile(bytes[..initLength], initPath, secure: true);
                uploaded.Add(initPath);
            }

            await cdn.UploadFile(bytes[initLength..], audioPath, secure: true);
            uploaded.Add(audioPath);

            await using var transaction = await BeginAsync(ct);
            var row = await LockRowAsync(id, userId, ct);
            if (row == null) return NotFound();
            if (row.Method != TranscriptionMethod.Passive || row.Status != TranscriptionStatus.Active)
                return new TranscriptionRefusal(TranscriptionError.Conflict, "session-closed", "This session has ended.");
            if (sequence <= row.LastSegmentSequence) return null;

            var parts = await PartsAsync(id, ct);
            if (parts.Count >= _options.MaxPendingSegments)
                return new TranscriptionRefusal(TranscriptionError.LimitReached, "backlog", "Earlier audio is still waiting to be transcribed.", 30);

            var reserved = (await WaitingFileSecondsAsync(userId, null, ct)).Sum();
            if (await FairUseRefusalAsync(userId, reserved, 0, ct) is { } refusal)
                return await RefuseFairUseAsync(transaction, userId, row.UsageChannel, refusal, ct);

            if (initPath != null)
            {
                DropParts(parts, p => p.Role == TranscriptionPartRole.Init && p.StreamId == streamId);
                parts.Add(AddPart(row, sequence, TranscriptionPartRole.Init, streamId, initPath, initLength));
            }
            else if (!parts.Any(p => p.Role == TranscriptionPartRole.Init && p.StreamId == streamId))
            {
                return new TranscriptionRefusal(TranscriptionError.Conflict, "init-required", "The first upload of a stream must carry its init segment.");
            }

            parts.Add(AddPart(row, sequence, TranscriptionPartRole.Audio, streamId, audioPath, bytes.Length - initLength, timestampOffset));
            row.LastSegmentSequence = sequence;
            MarkUpload(row);
            await DispatchSegmentsAsync(row, parts, ct);
            await CommitAsync(transaction, ct);
            kept = true;
            return null;
        }
        finally
        {
            if (!kept) await DeleteFilesAsync(uploaded);
        }
    }

    public async Task<TranscriptionRefusal?> FinishAsync(string userId, Guid id, long? totalBytes, CancellationToken ct)
    {
        await using var transaction = await BeginAsync(ct);
        var row = await LockRowAsync(id, userId, ct);
        if (row == null) return NotFound();

        if (row.Method == TranscriptionMethod.Passive)
        {
            if (row.Status == TranscriptionStatus.Active) await CloseSessionAsync(row, ct);
        }
        else
        {
            var stream = row.Method == TranscriptionMethod.Stream;
            var accepted = stream ? row.Status == TranscriptionStatus.Finishing || row.Complete : row.Status == TranscriptionStatus.Queued;
            if (row.Status != TranscriptionStatus.Uploading) return accepted ? null : NotUploading();
            if (row.ReceivedBytes == 0) return Invalid("empty", "No audio was uploaded.");
            if ((totalBytes != null && totalBytes != row.ReceivedBytes) || (row.TotalBytes > 0 && row.TotalBytes != row.ReceivedBytes))
                return new TranscriptionRefusal(TranscriptionError.Conflict, "incomplete", "The upload is incomplete.");
            if (stream) await CloseSessionAsync(row, ct);
            else await QueueWholeAsync(row, ct);
        }

        await CommitAsync(transaction, ct);
        return null;
    }

    /// <summary>One call for clients that hold the whole file: the body is cut into parts as it arrives, each committed on its own, and queued at its end.</summary>
    public async Task<TranscriptionOutcome<TranscriptionStartResponse>> UploadFileAsync(string userId, TranscriptionStartRequest request, Stream body,
                                                                                       CancellationToken ct)
    {
        var started = await StartAsync(userId, request, TranscriptionMethod.Whole, ct);
        if (started.Refusal != null || started.Value!.Complete) return started;

        var id = started.Value.Id;
        var number = 0;
        long offset = 0;
        TranscriptionRefusal? refusal = null;
        try
        {
            while (refusal == null)
            {
                var part = await body.ReadUpToAsync(_options.MaxPartBytes, ct);
                if (part.Length == 0) break;

                refusal = await UploadPartAsync(userId, id, number++, offset, part, ct);
                offset += part.Length;
            }

            refusal ??= await FinishAsync(userId, id, offset, ct);
        }
        catch
        {
            await DeleteAsync(userId, id, CancellationToken.None);
            throw;
        }

        if (refusal != null)
        {
            await DeleteAsync(userId, id, CancellationToken.None);
            return refusal;
        }

        return started.Value with { Status = StatusName(TranscriptionStatus.Queued) };
    }

    private async Task QueueWholeAsync(UserTranscription row, CancellationToken ct)
    {
        var parts = await PartsAsync(row.Id, ct);
        for (var i = 0; i < parts.Count; i++)
        {
            parts[i].JobIndex = i;
            parts[i].Sent = true;
        }

        var job = NewJob(row, whole: true, TranscriptionJson.Write(new
        {
            mode = "whole",
            inputs = parts.Select(p => new { index = p.JobIndex, bytes = p.Bytes, role = "audio" }),
            maxSeconds = _options.MaxFileSeconds,
            vocabulary = await VocabularyAsync(row, ct)
        }));
        row.QueuedAt = row.JobQueuedAt;
        row.Status = TranscriptionStatus.Queued;
        await EnqueueFileJobAsync(row, job, ct);
    }

    private async Task<List<TranscriptionVocabularyEntry>?> VocabularyAsync(UserTranscription row, CancellationToken ct)
    {
        if (!_options.GenerateVocabulary) return null;

        var terms = row.Terms == null ? [] : JsonSerializer.Deserialize<List<string>>(row.Terms) ?? [];
        var vocabulary = await vocabularyBuilder.BuildAsync(row.Title, row.Channel, terms, ct);
        return vocabulary.Count == 0 ? null : vocabulary;
    }

    /// <summary>One job per session at a time, and only when audio the worker has not seen is waiting; kept audio alone never starts one. The first job of a stream goes with the passive sessions, the rest takes turns with whole files.</summary>
    private async Task DispatchSegmentsAsync(UserTranscription row, List<UserTranscriptionPart> parts, CancellationToken ct)
    {
        if (row.JobId != null) return;

        var next = parts.FirstOrDefault(p => p is { Role: TranscriptionPartRole.Audio, Sent: false });
        if (next == null) return;

        var stream = next.StreamId;
        if (row.StableStreamId != null && row.StableStreamId != stream)
        {
            var previous = row.StableStreamId;
            DropParts(parts, p => p.StreamId == previous);
            SettleLines(row);
            ClearStableRun(row);
        }

        var init = parts.LastOrDefault(p => p.Role == TranscriptionPartRole.Init && p.StreamId == stream);
        if (init == null)
        {
            DropParts(parts, p => p.StreamId == stream);
            return;
        }

        var media = parts.Where(p => p.Role == TranscriptionPartRole.Audio && p.StreamId == stream).Take(_options.MaxInputsPerJob).ToList();
        init.JobIndex = 0;
        for (var i = 0; i < media.Count; i++)
        {
            media[i].JobIndex = i + 1;
            media[i].Sent = true;
        }

        var inputs = new List<object> { new { index = 0, bytes = init.Bytes, role = "init" } };
        inputs.AddRange(media.Select(p => (object)new { index = p.JobIndex, bytes = p.Bytes, role = "audio", timestampOffset = p.TimestampOffset }));
        var fromSeconds = row.StableStreamId == stream ? row.StableUntil : null;
        var job = NewJob(row, whole: false, TranscriptionJson.Write(new
        {
            mode = "segments",
            inputs,
            maxSeconds = _options.MaxFileSeconds,
            fromSeconds,
            vocabulary = await VocabularyAsync(row, ct)
        }));

        if (row.Method != TranscriptionMethod.Stream || next.Sequence == 0)
            await queue.EnqueueAsync(job, WorkerJobClass.Waiting, requester: null);
        else
            await EnqueueFileJobAsync(row, job, ct);
    }

    private WorkerJobSpec NewJob(UserTranscription row, bool whole, string payload)
    {
        var now = Now;
        row.JobSequence++;
        row.JobId = JobId(row.Id, whole, row.JobSequence);
        row.JobQueuedAt = now;
        row.UpdatedAt = now;
        return new WorkerJobSpec(row.JobId, WorkerJobKinds.Transcribe, WorkerJobKinds.TranscribeLane, payload);
    }

    /// <summary>Each of the user's other file jobs still waiting or running pushes this one back by one turn, so other users' files fit in between.</summary>
    private async Task EnqueueFileJobAsync(UserTranscription row, WorkerJobSpec job, CancellationToken ct)
    {
        var ahead = await db.UserTranscriptions.Where(IsWaitingFile)
                            .CountAsync(t => t.UserId == row.UserId && t.Id != row.Id && t.JobId != null, ct);
        await queue.EnqueueAsync(job, WorkerJobClass.Bulk, requester: null, scoreOffsetMs: ahead * _options.TurnSpacingSeconds * 1000L);
    }

    /// <summary>Lets the running job answer first when there is one; the session is settled once nothing is left to send.</summary>
    private async Task CloseSessionAsync(UserTranscription row, CancellationToken ct, List<UserTranscriptionPart>? parts = null,
                                         bool linesSettled = false)
    {
        parts ??= await PartsAsync(row.Id, ct);
        row.Status = TranscriptionStatus.Finishing;
        row.UpdatedAt = Now;
        await DispatchSegmentsAsync(row, parts, ct);
        if (row.JobId == null) SettleSession(row, parts, linesSettled);
    }

    /// <summary>A stream is complete only when it was finished with every declared byte and settles without a failed job.</summary>
    private void SettleSession(UserTranscription row, List<UserTranscriptionPart> parts, bool linesSettled = false)
    {
        DropParts(parts, _ => true);
        if (!linesSettled) SettleLines(row);
        ResetSegments(row);
        var now = Now;
        row.Complete = row is { Method: TranscriptionMethod.Stream, Status: TranscriptionStatus.Finishing };
        row.Status = TranscriptionStatus.Done;
        row.CompletedAt = now;
        row.UpdatedAt = now;
    }

    private static void SettleLines(UserTranscription row)
    {
        var lines = TranscriptionJson.Lines(row.Lines);
        var first = lines.FirstOrDefault(l => l.Provisional);
        if (first == null) return;

        row.Lines = TranscriptionJson.Write(lines.Select(l => l with { Provisional = false }));
        RecordChange(row, first.Start, null);
    }

    private static void RecordChange(UserTranscription row, double from, double? to)
    {
        row.Revision++;
        var changes = TranscriptionJson.Changes(row.Changes);
        changes.Add(new TranscriptChange(row.Revision, from, to));
        if (changes.Count > MaxChanges) changes.RemoveRange(0, changes.Count - MaxChanges);
        row.Changes = TranscriptionJson.Write(changes);
    }

    private static void ClearJob(UserTranscription row)
    {
        row.JobId = null;
        row.JobQueuedAt = null;
    }

    private static void ClearStableRun(UserTranscription row)
    {
        row.StableUntil = null;
        row.StableStreamId = null;
    }

    private static void ResetSegments(UserTranscription row)
    {
        ClearStableRun(row);
        row.LastSegmentSequence = -1;
    }

    private void MarkUpload(UserTranscription row)
    {
        var now = Now;
        row.UpdatedAt = now;
        row.LastUploadAt = now;
    }

    private long FileLimit(UserTranscription row) => row.TotalBytes > 0 ? Math.Min(row.TotalBytes, _options.MaxFileBytes) : _options.MaxFileBytes;

    public async Task<TranscriptionListResponse> ListAsync(string userId, int offset, CancellationToken ct)
    {
        var rows = await db.UserTranscriptions.AsNoTracking()
                           .Where(t => t.UserId == userId)
                           .OrderByDescending(t => t.CreatedAt).ThenBy(t => t.Id)
                           .Skip(Math.Max(0, offset)).Take(PageSize + 1)
                           .Select(ToSummary)
                           .ToListAsync(ct);
        return new TranscriptionListResponse(await ToDtosAsync(rows.Take(PageSize).ToList()), rows.Count > PageSize, Limits);
    }

    public async Task<TranscriptionDto?> GetAsync(string userId, Guid id, CancellationToken ct)
    {
        var row = await db.UserTranscriptions.AsNoTracking().Where(t => t.Id == id && t.UserId == userId).Select(ToSummary).FirstOrDefaultAsync(ct);
        return row == null ? null : (await ToDtosAsync([row]))[0];
    }

    /// <summary>Ids the caller does not own, or that do not exist, are left out of the answer.</summary>
    public async Task<TranscriptionOutcome<TranscriptionStatusResponse>> StatusAsync(string userId, string? ids, CancellationToken ct)
    {
        var wanted = new HashSet<Guid>();
        foreach (var text in (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Guid.TryParse(text, out var id)) return Invalid("ids", "Invalid transcription ID.");
            wanted.Add(id);
        }

        if (wanted.Count > MaxStatusIds) return Invalid("too-many-ids", $"Ask for at most {MaxStatusIds} transcriptions at once.");
        if (wanted.Count == 0) return new TranscriptionStatusResponse([]);

        var rows = await db.UserTranscriptions.AsNoTracking()
                           .Where(t => t.UserId == userId && wanted.Contains(t.Id))
                           .OrderByDescending(t => t.CreatedAt).ThenBy(t => t.Id)
                           .Select(ToSummary)
                           .ToListAsync(ct);
        return new TranscriptionStatusResponse(await ToDtosAsync(rows));
    }

    public async Task<TranscriptionOutcome<TranscriptionLookupResponse>> LookupAsync(string userId, string? sourceName, string? externalId,
                                                                                    CancellationToken ct)
    {
        if (!WireName<TranscriptionSource>.TryParse(sourceName, out var source))
            return Invalid("source", "Unknown source.");
        if (!TryExternalId(externalId, out var id))
            return MissingExternalId();

        var row = await db.UserTranscriptions.AsNoTracking()
                          .Where(t => t.UserId == userId && t.Source == source && t.ExternalId == id)
                          .Select(t => new { t.Id, t.Status, t.Method, t.JobId, t.Complete, t.Revision, t.LineCount, t.CoveredRanges })
                          .FirstOrDefaultAsync(ct);
        if (row == null) return NotFound();

        return new TranscriptionLookupResponse(row.Id, await LiveStatusAsync(row.Status, row.JobId), WireName<TranscriptionMethod>.Of(row.Method),
                                               row.Complete, row.Revision, row.LineCount, TranscriptionJson.Ranges(row.CoveredRanges));
    }

    private sealed record Summary(
        Guid Id, TranscriptionSource Source, string? ExternalId, string Title, string? Channel, TranscriptionMethod Method,
        TranscriptionStatus Status, double AudioSeconds, double DeclaredSeconds, int LineCount, DateTime CreatedAt, DateTime? CompletedAt,
        string? FailureReason, string? JobId);

    /// <summary>A queued file whose job a worker holds is reported as running; the job states are read in one round.</summary>
    private async Task<List<TranscriptionDto>> ToDtosAsync(IReadOnlyList<Summary> rows)
    {
        var queued = rows.Where(r => r is { Status: TranscriptionStatus.Queued, JobId: not null }).ToList();
        var states = await queue.GetStatesAsync(queued.Select(r => r.JobId!).ToList());
        var running = queued.Where((_, i) => states[i] == WorkerJobState.Leased).Select(r => r.Id).ToHashSet();

        return rows.Select(r => new TranscriptionDto(
                               r.Id, WireName<TranscriptionSource>.Of(r.Source), r.ExternalId, r.Title, r.Channel, WireName<TranscriptionMethod>.Of(r.Method),
                               running.Contains(r.Id) ? RunningStatus : StatusName(r.Status), r.AudioSeconds, r.DeclaredSeconds, r.LineCount,
                               r.CreatedAt, r.CompletedAt, r.FailureReason))
                   .ToList();
    }

    private const string RunningStatus = "running";

    private async Task<string> LiveStatusAsync(TranscriptionStatus status, string? jobId) =>
        status == TranscriptionStatus.Queued && jobId != null && await queue.GetStateAsync(jobId) == WorkerJobState.Leased
            ? RunningStatus
            : StatusName(status);

    public async Task<TranscriptionLinesResponse?> PollAsync(string userId, Guid id, int since, CancellationToken ct)
    {
        var row = await db.UserTranscriptions.AsNoTracking()
                          .Where(t => t.Id == id && t.UserId == userId)
                          .Select(t => new { t.Revision, t.Status, t.JobId, t.LineCount, t.CoveredRanges, t.Changes })
                          .FirstOrDefaultAsync(ct);
        if (row == null) return null;

        var status = await LiveStatusAsync(row.Status, row.JobId);
        var ranges = TranscriptionJson.Ranges(row.CoveredRanges);
        if (since >= row.Revision) return new TranscriptionLinesResponse(row.Revision, status, row.LineCount, ranges, null, null, null);

        var changes = TranscriptionJson.Changes(row.Changes);
        var unseen = changes.Where(c => c.Revision > since).ToList();
        double from = 0;
        double? to = null;
        if (since > 0 && unseen.Count > 0 && changes[0].Revision <= since + 1)
        {
            from = unseen.Min(c => c.From);
            to = unseen.Any(c => c.To == null) ? null : unseen.Max(c => c.To);
        }

        var json = await db.UserTranscriptions.AsNoTracking().Where(t => t.Id == id).Select(t => t.Lines).FirstAsync(ct);
        var lines = TranscriptionJson.Lines(json).Where(l => l.Start >= from && (to == null || l.Start < to)).ToList();
        return new TranscriptionLinesResponse(row.Revision, status, row.LineCount, ranges, from, to, lines);
    }

    public async Task<TranscriptionDownload?> DownloadAsync(string userId, Guid id, string? format, CancellationToken ct)
    {
        var row = await db.UserTranscriptions.AsNoTracking()
                          .Where(t => t.Id == id && t.UserId == userId)
                          .Select(t => new { t.Title, t.Lines })
                          .FirstOrDefaultAsync(ct);
        if (row == null) return null;

        (Func<IReadOnlyList<TranscriptLine>, string> Render, string ContentType, string Extension) file = (format ?? "srt").ToLowerInvariant() switch
        {
            "vtt" => (TranscriptFormats.Vtt, "text/vtt; charset=utf-8", "vtt"),
            "txt" => (TranscriptFormats.Text, "text/plain; charset=utf-8", "txt"),
            _ => (TranscriptFormats.Srt, "application/x-subrip; charset=utf-8", "srt")
        };
        var content = Encoding.UTF8.GetBytes(file.Render(TranscriptionJson.Lines(row.Lines)));
        return new TranscriptionDownload(content, file.ContentType, $"{DownloadFileName.From(row.Title, "transcript")}.{file.Extension}");
    }

    public async Task<bool> DeleteAsync(string userId, Guid id, CancellationToken ct)
    {
        await using var transaction = await BeginAsync(ct);
        var row = await LockRowAsync(id, userId, ct);
        if (row == null) return false;

        DropParts(await PartsAsync(row.Id, ct), _ => true);
        db.UserTranscriptions.Remove(row);
        await CommitAsync(transaction, ct);
        return true;
    }

    private async Task<IDbContextTransaction> BeginAsync(CancellationToken ct)
    {
        _filesToDelete.Clear();
        return await db.Database.BeginTransactionAsync(ct);
    }

    private async Task CommitAsync(IDbContextTransaction transaction, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var paths = _filesToDelete.ToList();
        _filesToDelete.Clear();
        await DeleteFilesAsync(paths);
    }

    private Task DeleteFilesAsync(IReadOnlyCollection<string> paths) =>
        Parallel.ForEachAsync(paths, new ParallelOptions { MaxDegreeOfParallelism = CdnDeleteParallelism }, async (path, _) =>
        {
            try
            {
                await cdn.DeleteFile(path, secure: true);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Deleting transcription audio {Path} failed", path);
            }
        });

    /// <summary>One read of the row under its lock; a row this context already tracks is reloaded, since a query would hand back the tracked copy unchanged.</summary>
    private async Task<UserTranscription?> LockRowAsync(Guid id, string? userId, CancellationToken ct)
    {
        await db.Database.LockForTransactionAsync(RowLockClass, id.ToString("N"), ct);
        var row = db.UserTranscriptions.Local.FirstOrDefault(t => t.Id == id);
        if (row != null)
        {
            await db.Entry(row).ReloadAsync(ct);
            if (db.Entry(row).State == EntityState.Detached) row = null;
        }
        else
        {
            row = await db.UserTranscriptions.FirstOrDefaultAsync(t => t.Id == id, ct);
        }

        return row == null || (userId != null && row.UserId != userId) ? null : row;
    }

    private Task<List<UserTranscriptionPart>> PartsAsync(Guid transcriptionId, CancellationToken ct) =>
        db.UserTranscriptionParts.Where(p => p.TranscriptionId == transcriptionId).OrderBy(p => p.Sequence).ThenBy(p => p.Id).ToListAsync(ct);

    /// <summary>Removes the parts from the list and the context; their files are deleted after the transaction commits.</summary>
    private void DropParts(List<UserTranscriptionPart> parts, Func<UserTranscriptionPart, bool> which)
    {
        var dropped = parts.Where(which).ToHashSet();
        if (dropped.Count == 0) return;

        _filesToDelete.AddRange(dropped.Select(p => p.StoragePath));
        db.UserTranscriptionParts.RemoveRange(dropped);
        parts.RemoveAll(dropped.Contains);
    }

    private UserTranscriptionPart AddPart(UserTranscription row, int sequence, TranscriptionPartRole role, string? streamId, string path, long bytes,
                                          double timestampOffset = 0)
    {
        var part = new UserTranscriptionPart
        {
            TranscriptionId = row.Id, Sequence = sequence, Role = role, StreamId = streamId, TimestampOffset = timestampOffset, Bytes = bytes,
            StoragePath = path
        };
        db.UserTranscriptionParts.Add(part);
        return part;
    }

    private async Task StorePartAsync(UserTranscription row, string name, byte[] bytes, int sequence, TranscriptionPartRole role, string? streamId)
    {
        var path = PartPath(row, name);
        await cdn.UploadFile(bytes, path, secure: true);
        AddPart(row, sequence, role, streamId, path, bytes.Length);
    }

    private static string PartPath(UserTranscription row, string name) => PartPath(row.UserId, row.Id, name);

    private static string PartPath(string userId, Guid id, string name) => $"transcribe/{userId}/{id:N}/{name}";

    /// <summary>Declared lengths of the user's waiting files: their count is the waiting guard, their sum is reserved against fair use.</summary>
    private Task<List<double>> WaitingFileSecondsAsync(string userId, Guid? exceptId, CancellationToken ct) =>
        db.UserTranscriptions.Where(IsWaitingFile).Where(t => t.UserId == userId && t.Id != exceptId).Select(t => t.DeclaredSeconds).ToListAsync(ct);

    private async Task<TranscriptionRefusal?> FairUseRefusalAsync(string userId, double reservedSeconds, double neededSeconds, CancellationToken ct)
    {
        var limit = _options.FairUseHoursPerDay * 3600;
        var now = Now;
        var cutoff = now.AddHours(-24);
        var buckets = await db.UserTranscriptionUsages.AsNoTracking()
                              .Where(u => u.UserId == userId && u.Hour > cutoff)
                              .GroupBy(u => u.Hour)
                              .Select(g => new { Hour = g.Key, Seconds = g.Sum(u => u.AudioSeconds) })
                              .ToListAsync(ct);
        var used = buckets.Sum(b => b.Seconds);

        var over = used + reservedSeconds + neededSeconds - limit;
        if (neededSeconds > 0 ? over <= 0 : used + reservedSeconds < limit) return null;

        var retryAt = now.AddHours(1);
        foreach (var bucket in buckets.OrderBy(b => b.Hour))
        {
            over -= bucket.Seconds;
            retryAt = bucket.Hour.AddHours(24);
            if (over <= 0) break;
        }

        var retryAfter = Math.Max(60, (int)Math.Ceiling((retryAt - now).TotalSeconds));
        return new TranscriptionRefusal(TranscriptionError.LimitReached, "fair-use",
                                        $"You have reached the fair use limit of {_options.FairUseHoursPerDay:0} hours of audio a day.", retryAfter);
    }

    /// <summary>The refusal is counted outside the rolled-back transaction.</summary>
    private async Task<TranscriptionRefusal> RefuseFairUseAsync(IDbContextTransaction transaction, string userId, TranscriptionChannel channel,
                                                                TranscriptionRefusal refusal, CancellationToken ct)
    {
        await transaction.RollbackAsync(ct);

        var dayStart = Now.Date;
        var first = !await db.UserTranscriptionUsages.AnyAsync(u => u.UserId == userId && u.Hour >= dayStart && u.Refusals > 0, ct);
        AddUsage(await UsageRowAsync(userId, channel, ct), 0, 0, 0, 1);
        await db.SaveChangesAsync(ct);

        if (first)
            await adminAlerts.SendAsync(userId, "Transcription fair use limit reached",
                                        $"An account reached {_options.FairUseHoursPerDay:0} hours of audio in 24 hours.", "Transcription", ct);
        return refusal;
    }

    private async Task<UserTranscriptionUsage> UsageRowAsync(string userId, TranscriptionChannel channel, CancellationToken ct)
    {
        var now = Now;
        var hour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        var usage = db.UserTranscriptionUsages.Local.FirstOrDefault(u => u.UserId == userId && u.Hour == hour && u.Channel == channel)
                    ?? await db.UserTranscriptionUsages.FirstOrDefaultAsync(u => u.UserId == userId && u.Hour == hour && u.Channel == channel, ct);
        if (usage != null) return usage;

        usage = new UserTranscriptionUsage { UserId = userId, Hour = hour, Channel = channel };
        db.UserTranscriptionUsages.Add(usage);
        return usage;
    }

    private static void AddUsage(UserTranscriptionUsage usage, double seconds, int transcriptions, int failures, int refusals)
    {
        usage.AudioSeconds += seconds;
        usage.Transcriptions += transcriptions;
        usage.Failures += failures;
        usage.Refusals += refusals;
    }

    private async Task NotifyReadyAsync(UserTranscription row)
    {
        try
        {
            await notifications.Notify(row.UserId, NotificationType.TranscriptionReady, "Transcription ready",
                                       $"The subtitles for \"{row.Title}\" are ready.", "/transcribe");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notifying about transcription {Id} failed", row.Id);
        }
    }

    private static bool TryExternalId(string? value, out string? externalId)
    {
        externalId = value?.Trim();
        return externalId != null && ExternalIdRegex().IsMatch(externalId);
    }

    private static TranscriptionRefusal Invalid(string code, string message) => new(TranscriptionError.Invalid, code, message);
    private static TranscriptionRefusal Limit(string code, string message) => new(TranscriptionError.LimitReached, code, message);
    private static TranscriptionRefusal NotFound() => new(TranscriptionError.NotFound, "not-found", "Transcription not found.");
    private static TranscriptionRefusal MissingExternalId() => Invalid("external-id", "A video ID is required.");
    private static TranscriptionRefusal OutOfOrder() => new(TranscriptionError.Conflict, "out-of-order", "Parts must arrive in order.");
    private TranscriptionRefusal TooLarge() => Invalid("too-large", $"The file is larger than {_options.MaxFileBytes / (1024 * 1024)} MB.");

    private static TranscriptionRefusal NotUploading() =>
        new(TranscriptionError.Conflict, "not-uploading", "This transcription is not waiting for audio.");

    public static string StatusName(TranscriptionStatus status) => WireName<TranscriptionStatus>.Of(status);

    private static string? CleanText(string? value, int maxLength)
    {
        var cleaned = UserTextSanitizer.Clean(value, multiline: false);
        if (cleaned == null || cleaned.Length <= maxLength) return cleaned;

        var cut = char.IsHighSurrogate(cleaned[maxLength - 1]) ? maxLength - 1 : maxLength;
        return cleaned[..cut].TrimEnd();
    }

    private string? CleanTerms(List<string>? terms)
    {
        if (terms == null) return null;
        var cleaned = terms.Select(t => CleanText(t, MaxTermChars)).OfType<string>().Distinct().Take(_options.MaxTerms).ToList();
        return cleaned.Count == 0 ? null : TranscriptionJson.Write(cleaned);
    }
}

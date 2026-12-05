using System.Text.Json;
using Jiten.Api.Services.Worker;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services.Transcription;

public sealed partial class TranscriptionService
{
    public static string JobId(Guid id, bool whole, int sequence) =>
        $"{WorkerJobKinds.TranscribeJobPrefix}{id:N}.{(whole ? 'w' : 's')}{sequence}";

    public static bool TryParseJobId(string jobId, out Guid id)
    {
        id = Guid.Empty;
        if (!jobId.StartsWith(WorkerJobKinds.TranscribeJobPrefix, StringComparison.Ordinal)) return false;
        var rest = jobId.AsSpan(WorkerJobKinds.TranscribeJobPrefix.Length);
        var dot = rest.IndexOf('.');
        return dot > 0 && Guid.TryParseExact(rest[..dot], "N", out id);
    }

    /// <summary>Null when the job is not this worker's; an empty array when the job is, but the input no longer exists.</summary>
    public async Task<byte[]?> ReadInputAsync(string jobId, string workerId, int index, CancellationToken ct)
    {
        if (!TryParseJobId(jobId, out var id) || !await queue.IsLeasedToAsync(jobId, workerId)) return null;

        var path = await db.UserTranscriptionParts.AsNoTracking()
                           .Where(p => p.TranscriptionId == id && p.JobIndex == index
                                       && db.UserTranscriptions.Any(t => t.Id == id && t.JobId == jobId))
                           .Select(p => p.StoragePath)
                           .FirstOrDefaultAsync(ct);
        return path == null ? [] : await cdn.DownloadFile(path, secure: true) ?? [];
    }

    /// <summary>The queue drops the job before the row is written; a result for a job the row no longer waits for is refused and failed.</summary>
    public async Task<(ResultAcceptance Acceptance, string? Error)> AcceptResultAsync(string jobId, string workerId, byte[] body,
                                                                                     string? recipeVersion, CancellationToken ct)
    {
        if (!TryParseJobId(jobId, out var id) || !await queue.IsLeasedToAsync(jobId, workerId)) return (ResultAcceptance.NotLeased, null);

        var (result, error) = ParseResult(body);
        if (result == null)
        {
            logger.LogWarning("Worker {WorkerId} posted an invalid transcript for {JobId} ({RecipeVersion}): {Error}", workerId, jobId,
                              recipeVersion, error);
            await queue.FailAsync(jobId, workerId, retryable: true);
            return (ResultAcceptance.Invalid, error);
        }

        UserTranscription? stored = null;
        await using (var transaction = await BeginAsync(ct))
        {
            var row = await LockRowAsync(id, null, ct);
            if (row != null && row.JobId == jobId)
            {
                if (!await ApplyResultAsync(row, jobId, workerId, result, ct)) return (ResultAcceptance.NotLeased, null);
                await CommitAsync(transaction, ct);
                stored = row;
            }
        }

        if (stored == null)
        {
            await queue.FailAsync(jobId, workerId, retryable: false);
            return (ResultAcceptance.NotLeased, null);
        }

        if (stored.Method == TranscriptionMethod.Whole) await NotifyReadyAsync(stored);
        return (ResultAcceptance.Accepted, null);
    }

    /// <summary>False when the queue no longer holds the job for this worker; nothing is then kept.</summary>
    private async Task<bool> ApplyResultAsync(UserTranscription row, string jobId, string workerId, WorkerTranscriptResult result, CancellationToken ct)
    {
        var whole = row.Method == TranscriptionMethod.Whole;
        List<UserTranscriptionPart>? parts = null;
        var settles = false;
        double newSeconds;
        if (whole)
        {
            newSeconds = await ApplyWholeAsync(row, result, ct);
        }
        else
        {
            parts = await PartsAsync(row.Id, ct);
            settles = row.Status == TranscriptionStatus.Finishing && !parts.Any(p => p is { Role: TranscriptionPartRole.Audio, Sent: false });
            newSeconds = ApplySegments(row, result, parts, settles);
        }

        if (await queue.CompleteAsync(jobId, workerId, []) == null) return false;

        ClearJob(row);
        AddUsage(await UsageRowAsync(row.UserId, row.UsageChannel, ct), newSeconds, whole || row.JobSequence == 1 ? 1 : 0, 0, 0);

        if (parts == null) return true;
        if (row.Status is TranscriptionStatus.Active or TranscriptionStatus.Uploading) await DispatchSegmentsAsync(row, parts, ct);
        else if (row.Status == TranscriptionStatus.Finishing) await CloseSessionAsync(row, ct, parts, linesSettled: settles);
        return true;
    }

    private async Task<double> ApplyWholeAsync(UserTranscription row, WorkerTranscriptResult result, CancellationToken ct)
    {
        var id = 1;
        var lines = result.Lines!.OrderBy(l => l.Start).Select(l => new TranscriptLine(id++, l.Start, l.End, l.Text!)).ToList();
        var ranges = new List<double[]>();
        foreach (var run in result.Runs ?? []) ranges = TranscriptRanges.Add(ranges, run.Start, run.End);
        if (ranges.Count == 0 && result.AudioSeconds > 0) ranges.Add([0, result.AudioSeconds]);

        var now = Now;
        row.Lines = TranscriptionJson.Write(lines);
        row.LineCount = lines.Count;
        row.NextLineId = id;
        row.CoveredRanges = TranscriptionJson.Write(ranges);
        row.AudioSeconds = result.AudioSeconds;
        RecordChange(row, 0, null);
        row.Status = TranscriptionStatus.Done;
        row.Complete = true;
        row.CompletedAt = now;
        row.UpdatedAt = now;
        DropParts(await PartsAsync(row.Id, ct), _ => true);
        return result.AudioSeconds;
    }

    /// <summary>New lines replace whatever started inside the stretches the job covered; audio that ends before the stable time is no longer needed. With <paramref name="settle"/> every line is final, so the session settles without writing the lines again.</summary>
    private double ApplySegments(UserTranscription row, WorkerTranscriptResult result, List<UserTranscriptionPart> parts, bool settle)
    {
        var runs = (result.Runs ?? []).Where(r => r.End > r.Start).OrderBy(r => r.Start).ToList();
        var jobParts = parts.Where(p => p.JobIndex != null).ToList();
        var stream = jobParts.Select(p => p.StreamId).FirstOrDefault(s => s != null);
        var stableUntil = result.StableUntil ?? (runs.Count > 0 ? runs[^1].End : row.StableUntil);
        var lastRunStart = runs.Count > 0 ? runs[^1].Start : double.MaxValue;

        var lines = TranscriptionJson.Lines(row.Lines);
        var ranges = TranscriptionJson.Ranges(row.CoveredRanges);
        var before = TranscriptRanges.Length(ranges);
        double? changedFrom = null;
        double? changedTo = null;
        if (runs.Count > 0)
        {
            lines.RemoveAll(l => runs.Any(r => l.Start >= r.Start - LineEdgeTolerance && l.Start < r.End));
            var nextId = row.NextLineId;
            lines.AddRange(result.Lines!.Select(l => new TranscriptLine(
                                                    nextId++, l.Start, l.End, l.Text!,
                                                    stableUntil != null && l.Start >= stableUntil - LineEdgeTolerance
                                                    && l.Start >= lastRunStart - LineEdgeTolerance)));
            lines.Sort((a, b) => a.Start.CompareTo(b.Start));
            if (lines.Count > _options.MaxLines) lines.RemoveRange(_options.MaxLines, lines.Count - _options.MaxLines);
            foreach (var run in runs) ranges = TranscriptRanges.Add(ranges, run.Start, run.End);

            row.NextLineId = nextId;
            row.CoveredRanges = TranscriptionJson.Write(ranges);
            row.AudioSeconds = TranscriptRanges.Length(ranges);
            changedFrom = runs[0].Start - LineEdgeTolerance;
            changedTo = runs[^1].End;
        }

        if (settle && lines.FirstOrDefault(l => l.Provisional) is { } provisional)
        {
            lines = lines.Select(l => l with { Provisional = false }).ToList();
            changedFrom = Math.Min(changedFrom ?? double.MaxValue, provisional.Start);
            changedTo = null;
        }

        if (changedFrom is { } from)
        {
            row.Lines = TranscriptionJson.Write(lines);
            row.LineCount = lines.Count;
            RecordChange(row, from, changedTo);
        }

        var spans = (result.Inputs ?? []).GroupBy(i => i.Index).ToDictionary(g => g.Key, g => g.Max(i => i.End));
        var done = jobParts.Where(p => p.Role == TranscriptionPartRole.Audio && !IsStillNeeded(p.JobIndex!.Value)).ToHashSet();
        DropParts(parts, done.Contains);
        foreach (var part in jobParts) part.JobIndex = null;

        row.StableUntil = stableUntil;
        row.StableStreamId = stream;
        row.UpdatedAt = Now;
        return Math.Max(0, TranscriptRanges.Length(ranges) - before);

        bool IsStillNeeded(int index) =>
            result.KeepFrom is { } keepFrom
                ? index >= keepFrom
                : spans.TryGetValue(index, out var end) && end > (stableUntil ?? double.MaxValue) + LineEdgeTolerance;
    }

    private (WorkerTranscriptResult? Result, string? Error) ParseResult(byte[] body)
    {
        if (body.Length == 0) return (null, "Empty body");
        if (body.Length > _options.MaxResultBytes) return (null, "Result too large");

        WorkerTranscriptResult? result;
        try
        {
            result = JsonSerializer.Deserialize<WorkerTranscriptResult>(body, TranscriptionJson.Web);
        }
        catch (JsonException)
        {
            return (null, "Not JSON");
        }

        if (result == null) return (null, "No result");
        result.Lines ??= [];
        if (result.Lines.Count > _options.MaxLines) return (null, "Too many lines");
        if (!IsTime(result.AudioSeconds) || result.AudioSeconds > _options.MaxFileSeconds + 60) return (null, "Invalid audio length");
        if (result.StableUntil is { } stable && !IsTime(stable)) return (null, "Invalid stable time");
        if ((result.Runs ?? []).Any(r => !IsTime(r.Start) || !IsTime(r.End))) return (null, "Invalid run");
        if ((result.Inputs ?? []).Any(i => !IsTime(i.Start) || !IsTime(i.End))) return (null, "Invalid input span");

        foreach (var line in result.Lines)
        {
            if (!IsTime(line.Start) || !IsTime(line.End) || line.End < line.Start) return (null, "Invalid line time");
            line.Text = CleanText(line.Text, _options.MaxLineChars);
            if (line.Text == null) return (null, "Empty line");
        }

        return (result, null);
    }

    private static bool IsTime(double seconds) => double.IsFinite(seconds) && seconds is >= 0 and <= 1_000_000;

    /// <summary>Reached through the queue's failure signal on every instance; only the instance that still finds the job on the row acts.</summary>
    public async Task OnJobFailedAsync(string jobId, CancellationToken ct)
    {
        if (!TryParseJobId(jobId, out var id)) return;

        await using var transaction = await BeginAsync(ct);
        var row = await LockRowAsync(id, null, ct);
        if (row == null || row.JobId != jobId) return;

        await FailJobAsync(row, await queue.WasRejectedAsync(jobId) ? UnreadableReason : FailedReason, ct);
        await CommitAsync(transaction, ct);
    }

    /// <summary>A passive session sends its waiting audio again; a stream ends there with the lines it has and is never taken for complete.</summary>
    private async Task FailJobAsync(UserTranscription row, string reason, CancellationToken ct)
    {
        var now = Now;
        ClearJob(row);
        row.UpdatedAt = now;
        AddUsage(await UsageRowAsync(row.UserId, row.UsageChannel, ct), 0, 0, 1, 0);

        var parts = await PartsAsync(row.Id, ct);
        if (row.Method == TranscriptionMethod.Passive)
        {
            DropParts(parts, p => p.JobIndex != null && p.Role == TranscriptionPartRole.Audio);
            foreach (var part in parts) part.JobIndex = null;
            if (row.Status == TranscriptionStatus.Active) await DispatchSegmentsAsync(row, parts, ct);
            else if (row.Status == TranscriptionStatus.Finishing) await CloseSessionAsync(row, ct, parts);
            return;
        }

        DropParts(parts, _ => true);
        row.CompletedAt = now;
        if (row.Method == TranscriptionMethod.Whole)
        {
            row.Status = TranscriptionStatus.Failed;
            row.FailureReason = reason;
            return;
        }

        SettleLines(row);
        ResetSegments(row);
        row.Status = row.LineCount > 0 ? TranscriptionStatus.Done : TranscriptionStatus.Failed;
        row.FailureReason = row.LineCount > 0 ? null : reason;
    }

    /// <summary>Ends idle sessions, removes uploads nobody finished, and fails jobs the queue lost while no instance heard their failure. A row is locked only once it is due.</summary>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var now = Now;
        var idle = now.AddSeconds(-_options.SessionIdleSeconds);
        var abandoned = now.AddSeconds(-_options.AbandonedUploadSeconds);
        var lost = now.AddSeconds(-_options.LostJobSeconds);

        var jobs = await db.UserTranscriptions.AsNoTracking()
                           .Where(t => t.JobId != null && t.JobQueuedAt < lost)
                           .Select(t => new { t.Id, t.JobId })
                           .ToListAsync(ct);
        var states = await queue.GetStatesAsync(jobs.Select(j => j.JobId!).ToList());
        var lostJobs = jobs.Where((_, i) => states[i] == WorkerJobState.None).ToList();

        var idleSessions = await db.UserTranscriptions.AsNoTracking()
                                   .Where(t => t.Status == TranscriptionStatus.Active && t.LastUploadAt < idle)
                                   .Select(t => t.Id)
                                   .ToListAsync(ct);
        var abandonedUploads = await db.UserTranscriptions.AsNoTracking()
                                       .Where(t => t.Status == TranscriptionStatus.Uploading && t.UpdatedAt < abandoned && t.JobId == null)
                                       .Select(t => t.Id)
                                       .ToListAsync(ct);

        var handled = 0;
        foreach (var job in lostJobs)
        {
            if (await SweepRowAsync(job.Id, r => r.JobId == job.JobId, r => FailJobAsync(r, FailedReason, ct), ct)) handled++;
        }

        foreach (var id in idleSessions)
        {
            if (await SweepRowAsync(id, r => r.Status == TranscriptionStatus.Active && r.LastUploadAt < idle, r => CloseSessionAsync(r, ct), ct))
                handled++;
        }

        foreach (var id in abandonedUploads)
        {
            if (await SweepRowAsync(id, r => r is { Status: TranscriptionStatus.Uploading, JobId: null } && r.UpdatedAt < abandoned,
                                    r => EndAbandonedUploadAsync(r, ct), ct))
                handled++;
        }

        return handled;
    }

    private async Task<bool> SweepRowAsync(Guid id, Func<UserTranscription, bool> stillDue, Func<UserTranscription, Task> act, CancellationToken ct)
    {
        await using var transaction = await BeginAsync(ct);
        var row = await LockRowAsync(id, null, ct);
        if (row == null || !stillDue(row)) return false;

        await act(row);
        await CommitAsync(transaction, ct);
        return true;
    }

    /// <summary>An upload with lines of its own (a stream cut short) keeps them; one without is removed.</summary>
    private async Task EndAbandonedUploadAsync(UserTranscription row, CancellationToken ct)
    {
        var parts = await PartsAsync(row.Id, ct);
        if (row.LineCount > 0)
        {
            SettleSession(row, parts);
            return;
        }

        DropParts(parts, _ => true);
        db.UserTranscriptions.Remove(row);
    }
}

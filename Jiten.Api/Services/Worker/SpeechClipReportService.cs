using System.Text.Json;
using Jiten.Api.Helpers;
using Jiten.Api.Services.UserVoices;
using Jiten.Core;
using Jiten.Core.Data.Speech;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services.Worker;

public enum SpeechClipReportStatus
{
    Reported,
    NoStoredClip,
    OverDailyLimit
}

public sealed record SpeechClipReportOutcome(SpeechClipReportStatus Status, byte[]? Audio = null);

public sealed class SpeechClipReportService(
    JitenDbContext db,
    ICdnService cdn,
    WorkerSpeechService workerSpeech,
    ITtsService ttsService,
    UserVoiceService userVoices,
    TimeProvider time,
    ILogger<SpeechClipReportService> logger)
{
    public const int MaxTextLength = 512;
    public const int DailyClipLimit = 50;
    public const int PlusDailyClipLimit = 150;
    public const int DailyReportsPerClip = 10;

    /// <summary>Serialises one reporter's reports, so parallel requests cannot each pass the daily cap.</summary>
    private const int ReporterLockClass = 0x534352;

    /// <summary>Counts distinct clips over the last 24 hours, so reporting a clip again after its retake costs nothing more until that one clip reaches its own cap.</summary>
    private async Task<bool> IsOverDailyLimitAsync(string userId, SpeechJobRequest clip, int limit, CancellationToken ct)
    {
        var since = time.GetUtcNow().UtcDateTime.AddDays(-1);
        var recent = db.SpeechClipReports.Where(r => r.UserId == userId && r.CreatedAt >= since);
        var ofThisClip = await recent.CountAsync(r => r.VoiceId == clip.Voice && r.Kind == clip.Kind && r.Hash == clip.Hash, ct);
        if (ofThisClip > 0) return ofThisClip >= DailyReportsPerClip;

        return await recent.Select(r => new { r.VoiceId, r.Kind, r.Hash }).Distinct().CountAsync(ct) >= limit;
    }

    /// <summary>A null daily limit exempts the reporter. A catalogue clip is copied aside, so the retake that replaces it can be compared and undone; a clip in the reporter's own voice is heard by nobody else and is not kept.</summary>
    public async Task<SpeechClipReportOutcome> ReportAsync(string userId, SpeechJobRequest clip, string text, int? dailyClipLimit, CancellationToken ct)
    {
        SpeechClipReport report;
        byte[] current;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.LockForTransactionAsync(ReporterLockClass, userId, ct);
            if (dailyClipLimit is { } limit && await IsOverDailyLimitAsync(userId, clip, limit, ct))
                return new SpeechClipReportOutcome(SpeechClipReportStatus.OverDailyLimit);

            var stored = await workerSpeech.ReadStoredClipAsync(clip, ct);
            if (stored == null) return new SpeechClipReportOutcome(SpeechClipReportStatus.NoStoredClip);
            current = stored;

            report = new SpeechClipReport
            {
                VoiceId = clip.Voice, Kind = clip.Kind, Hash = clip.Hash, UserId = userId,
                Text = text.Length <= MaxTextLength ? text : text[..MaxTextLength],
                PayloadJson = clip.PayloadJson, Take = await NextTakeAsync(clip.Voice, clip.Kind, clip.Hash, ct),
                BeforePath = clip.Reference == null ? $"tts/reports/{Guid.NewGuid():N}.opus" : "",
                CreatedAt = time.GetUtcNow().UtcDateTime
            };
            db.SpeechClipReports.Add(report);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        if (report.BeforePath.Length > 0)
        {
            try
            {
                await cdn.UploadFile(current, report.BeforePath);
            }
            catch
            {
                db.SpeechClipReports.Remove(report);
                await db.SaveChangesAsync(CancellationToken.None);
                throw;
            }
        }

        logger.LogInformation("Speech clip {Voice}/{Kind}/{Hash} reported by {UserId}, take {Take}", clip.Voice, clip.Kind, clip.Hash, userId,
                              report.Take);
        return new SpeechClipReportOutcome(SpeechClipReportStatus.Reported, await RetakeAsync(report, ct));
    }

    public async Task<byte[]?> RegenerateAsync(SpeechClipReport report, CancellationToken ct)
    {
        report.Take = await NextTakeAsync(report.VoiceId, report.Kind, report.Hash, ct);
        await db.SaveChangesAsync(ct);
        return await RetakeAsync(report, ct);
    }

    /// <summary>Puts the reported clip back at the clip's own path; false when the saved copy is gone.</summary>
    public async Task<bool> RestoreAsync(SpeechClipReport report)
    {
        var before = await cdn.DownloadFile(report.BeforePath);
        if (before == null) return false;

        var path = SpeechClipLocation.CatalogPath(report.VoiceId, report.Kind, report.Hash);
        await cdn.UploadFile(before, path);
        await cdn.PurgeUrl(cdn.GetCdnUrl(path));
        return true;
    }

    private async Task<byte[]?> RetakeAsync(SpeechClipReport report, CancellationToken ct)
    {
        string? reading = null;
        if (report.Kind == SpeechClipKind.Sentence)
        {
            using var payload = JsonDocument.Parse(report.PayloadJson);
            reading = await ttsService.GetSentenceReadingAsync(payload.RootElement.GetProperty("text").GetString() ?? "");
        }

        UserVoiceReference? own = null;
        if (UserVoiceIds.TryParse(report.VoiceId, out var key))
        {
            own = await userVoices.FindReferenceAsync(report.UserId, key, allowDraft: false, ct);
            if (own == null) return null;
        }

        return await workerSpeech.RetakeAsync(
            WorkerSpeechService.Retake(report.VoiceId, report.Kind, report.Hash, report.PayloadJson, report.Take, reading, own), ct);
    }

    private async Task<int> NextTakeAsync(string voice, SpeechClipKind kind, string hash, CancellationToken ct)
    {
        var last = await db.SpeechClipReports.Where(r => r.VoiceId == voice && r.Kind == kind && r.Hash == hash)
                           .Select(r => (int?)r.Take).MaxAsync(ct);
        return (last ?? 0) + 1;
    }
}

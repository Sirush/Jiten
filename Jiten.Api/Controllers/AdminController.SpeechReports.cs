using Jiten.Api.Dtos;
using Jiten.Api.Services;
using Jiten.Api.Services.UserVoices;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data.Speech;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Controllers;

public partial class AdminController
{
    private const int SpeechReportPageSize = 50;

    /// <summary>WordInput is the form the word is spoken from now, null when the report has no choice of form; WordInputForced tells a stored choice from the computed one.</summary>
    public sealed record SpeechReportDto(int Id, string Voice, string Kind, string Text, int Take, string Reporter, DateTime CreatedAt,
                                         DateTime? ReviewedAt, string BeforeUrl, string CurrentUrl, string? Reading, string? WordInput,
                                         bool WordInputForced);

    [HttpGet("speech-reports")]
    public async Task<IResult> GetSpeechReports([FromServices] ICdnService cdn, [FromServices] SpeechWordInputCatalog wordInputs,
                                                [FromQuery] bool reviewed = false, [FromQuery] int offset = 0)
    {
        var rows = await SharedVoiceReports().AsNoTracking()
                                  .Where(r => r.ReviewedAt != null == reviewed)
                                  .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
                                  .Skip(Math.Max(0, offset)).Take(SpeechReportPageSize + 1)
                                  .ToListAsync();
        var page = rows.Take(SpeechReportPageSize).ToList();
        var userIds = page.Select(r => r.UserId).Distinct().ToList();
        var names = await userContext.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                                     .Select(u => new { u.Id, u.UserName }).ToDictionaryAsync(u => u.Id, u => u.UserName ?? u.Id);

        var forced = await wordInputs.GetAsync();

        return Results.Ok(new
        {
            items = page.Select(r =>
            {
                var word = ReportedWord(r);
                var isForced = word != null && forced.ContainsKey(word.Key);
                var form = word == null ? (SpeechWordInputForm?)null : isForced ? forced[word.Key] : word.Computed;
                return new SpeechReportDto(
                    r.Id, r.VoiceId, r.Kind == SpeechClipKind.Word ? "word" : "sentence", r.Text, r.Take, names.GetValueOrDefault(r.UserId, r.UserId),
                    r.CreatedAt, r.ReviewedAt, cdn.GetCdnUrl(r.BeforePath),
                    cdn.GetCdnUrl(SpeechClipLocation.CatalogPath(r.VoiceId, r.Kind, r.Hash)),
                    word?.Key.Reading, form is { } known ? SpeechWordInputDto.FormName(known) : null, isForced);
            }),
            hasMore = rows.Count > SpeechReportPageSize
        });
    }

    public sealed record SpeechReportSummaryDto(bool WorkerLive, long RequestedClipsWaiting, long BulkClipsWaiting, int OpenReports,
                                                int ReportsLast24Hours, int ClipsLast24Hours);

    [HttpGet("speech-reports/summary")]
    public async Task<IResult> GetSpeechReportSummary([FromServices] IWorkerJobQueue queue, [FromServices] TimeProvider time)
    {
        var lanes = await dbContext.SpeechVoices.AsNoTracking().Select(v => v.Id).ToListAsync();
        lanes.Add(UserVoiceIds.QueueVoice);

        var live = await Task.WhenAll(lanes.Select(queue.IsLaneLiveAsync));

        async Task<long> QueuedAsync(params WorkerJobClass[] classes) =>
            (await Task.WhenAll(lanes.SelectMany(lane => classes.Select(c => queue.GetQueuedCountAsync(lane, c))))).Sum();

        var dayAgo = time.GetUtcNow().UtcDateTime.AddHours(-24);
        return Results.Ok(new SpeechReportSummaryDto(
                              live.Any(l => l),
                              await QueuedAsync(WorkerJobClass.Waiting, WorkerJobClass.Soon),
                              await QueuedAsync(WorkerJobClass.Bulk),
                              await SharedVoiceReports().CountAsync(r => r.ReviewedAt == null),
                              await SharedVoiceReports().CountAsync(r => r.CreatedAt > dayAgo),
                              await dbContext.SpeechClips.CountAsync(c => c.CreatedAt > dayAgo)));
    }

    /// <summary>Reports of an account's own voice stay out of every admin action: nobody else hears those clips, and they are that person's voice.</summary>
    private IQueryable<SpeechClipReport> SharedVoiceReports() => dbContext.SpeechClipReports.Where(r => r.BeforePath != "");

    [HttpPost("speech-reports/{id:int}/regenerate")]
    public async Task<IResult> RegenerateSpeechReport(int id, [FromServices] SpeechClipReportService reports, CancellationToken ct)
    {
        var report = await SharedVoiceReports().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (report == null) return Results.NotFound();

        var audio = await reports.RegenerateAsync(report, ct);
        logger.LogInformation("Admin regenerated speech clip of report {ReportId}, take {Take}", id, report.Take);
        Response.Headers.CacheControl = "no-store";
        return audio != null ? Results.File(audio, "audio/ogg") : Results.Accepted();
    }

    [HttpPost("speech-reports/{id:int}/restore")]
    public async Task<IResult> RestoreSpeechReport(int id, [FromServices] SpeechClipReportService reports)
    {
        var report = await SharedVoiceReports().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
        if (report == null) return Results.NotFound();
        if (!await reports.RestoreAsync(report)) return Results.Conflict(new { error = "The saved clip is gone" });

        logger.LogInformation("Admin restored the reported speech clip of report {ReportId}", id);
        return Results.NoContent();
    }

    [HttpPost("speech-reports/{id:int}/review")]
    public async Task<IResult> ReviewSpeechReport(int id, [FromServices] TimeProvider time)
    {
        var report = await SharedVoiceReports().FirstOrDefaultAsync(r => r.Id == id);
        if (report == null) return Results.NotFound();

        report.ReviewedAt ??= time.GetUtcNow().UtcDateTime;
        await dbContext.SaveChangesAsync();
        return Results.NoContent();
    }
}

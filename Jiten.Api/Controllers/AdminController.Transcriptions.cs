using Jiten.Api.Services.Transcription;
using Jiten.Api.Services.Worker;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Controllers;

public partial class AdminController
{
    private const int TranscriptionUsageMaxDays = 31;
    private const int TranscriptionTopUsers = 50;
    private const int TranscriptionUserDayRows = 500;
    private const int TranscriptionUserPageSize = 50;

    public sealed record TranscriptionUsageTotals(double AudioSeconds, int Transcriptions, int Failures, int Refusals);

    public sealed record TranscriptionDayDto(DateTime Day, TranscriptionUsageTotals Totals, int Users, Dictionary<string, double> SecondsByChannel);

    public sealed record TranscriptionTopUserDto(string UserId, string UserName, TranscriptionUsageTotals Totals, double Share);

    public sealed record TranscriptionUserDayDto(DateTime Day, string UserId, string UserName, TranscriptionUsageTotals Totals,
                                                 Dictionary<string, double> SecondsByChannel);

    public sealed record TranscriptionQueueDto(long WaitingSegments, long WaitingFiles, bool WorkerLive, double? MedianWaitSeconds,
                                               double FairUseHoursPerDay);

    /// <summary>Titles and sizes only: a transcript's text belongs to its owner and is never shown here.</summary>
    public sealed record TranscriptionAdminItemDto(Guid Id, string Title, string Source, string Method, string Status, double AudioSeconds,
                                                   int LineCount, DateTime CreatedAt, DateTime? CompletedAt);

    [HttpGet("transcriptions/usage")]
    public async Task<IResult> GetTranscriptionUsage([FromServices] IWorkerJobQueue queue,
                                                     [FromServices] Microsoft.Extensions.Options.IOptions<TranscriptionOptions> options,
                                                     [FromQuery] int days = 30)
    {
        days = Math.Clamp(days, 1, TranscriptionUsageMaxDays);
        var now = DateTime.UtcNow;
        var since = now.Date.AddDays(-(days - 1));
        var rows = await userContext.UserTranscriptionUsages.AsNoTracking()
                                    .Where(u => u.Hour >= since)
                                    .Select(u => new { u.UserId, u.Hour, u.Channel, u.AudioSeconds, u.Transcriptions, u.Failures, u.Refusals })
                                    .ToListAsync();

        var userIds = rows.Select(r => r.UserId).Distinct().ToList();
        var names = await userContext.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                                     .Select(u => new { u.Id, u.UserName }).ToDictionaryAsync(u => u.Id, u => u.UserName ?? u.Id);

        TranscriptionUsageTotals Totals<T>(IEnumerable<T> group, Func<T, double> seconds, Func<T, int> count, Func<T, int> failures,
                                           Func<T, int> refusals)
        {
            var list = group.ToList();
            return new TranscriptionUsageTotals(list.Sum(seconds), list.Sum(count), list.Sum(failures), list.Sum(refusals));
        }

        var dayRows = rows.GroupBy(r => r.Hour.Date).OrderByDescending(g => g.Key)
                          .Select(g => new TranscriptionDayDto(
                                      g.Key, Totals(g, r => r.AudioSeconds, r => r.Transcriptions, r => r.Failures, r => r.Refusals),
                                      g.Select(r => r.UserId).Distinct().Count(),
                                      g.GroupBy(r => r.Channel).ToDictionary(c => ChannelName(c.Key), c => c.Sum(r => r.AudioSeconds))))
                          .ToList();

        List<TranscriptionTopUserDto> Top(TimeSpan window)
        {
            var from = now - window;
            var inWindow = rows.Where(r => r.Hour > from).ToList();
            var total = inWindow.Sum(r => r.AudioSeconds);
            return inWindow.GroupBy(r => r.UserId)
                           .Select(g => new TranscriptionTopUserDto(
                                       g.Key, names.GetValueOrDefault(g.Key, g.Key),
                                       Totals(g, r => r.AudioSeconds, r => r.Transcriptions, r => r.Failures, r => r.Refusals),
                                       total > 0 ? g.Sum(r => r.AudioSeconds) / total : 0))
                           .OrderByDescending(u => u.Totals.AudioSeconds).ThenByDescending(u => u.Totals.Refusals)
                           .Take(TranscriptionTopUsers)
                           .ToList();
        }

        var userDays = rows.GroupBy(r => new { Day = r.Hour.Date, r.UserId })
                           .Select(g => new TranscriptionUserDayDto(
                                       g.Key.Day, g.Key.UserId, names.GetValueOrDefault(g.Key.UserId, g.Key.UserId),
                                       Totals(g, r => r.AudioSeconds, r => r.Transcriptions, r => r.Failures, r => r.Refusals),
                                       g.GroupBy(r => r.Channel).ToDictionary(c => ChannelName(c.Key), c => c.Sum(r => r.AudioSeconds))))
                           .OrderByDescending(d => d.Day).ThenByDescending(d => d.Totals.AudioSeconds)
                           .Take(TranscriptionUserDayRows)
                           .ToList();

        var dayAgo = now.AddHours(-24);
        var waits = (await userContext.UserTranscriptions.AsNoTracking()
                                      .Where(t => t.Method == TranscriptionMethod.Whole && t.Status == TranscriptionStatus.Done
                                                  && t.CompletedAt > dayAgo && t.QueuedAt != null)
                                      .Select(t => new { t.QueuedAt, t.CompletedAt })
                                      .ToListAsync())
                    .Select(t => (t.CompletedAt!.Value - t.QueuedAt!.Value).TotalSeconds).OrderBy(s => s).ToList();

        var queueState = new TranscriptionQueueDto(
            await queue.GetQueuedCountAsync(WorkerJobKinds.TranscribeLane, WorkerJobClass.Waiting),
            await queue.GetQueuedCountAsync(WorkerJobKinds.TranscribeLane, WorkerJobClass.Bulk),
            await queue.IsLaneLiveAsync(WorkerJobKinds.TranscribeLane),
            waits.Count == 0 ? null : waits[waits.Count / 2],
            options.Value.FairUseHoursPerDay);

        return Results.Ok(new
        {
            days = dayRows,
            top24Hours = Top(TimeSpan.FromHours(24)),
            top7Days = Top(TimeSpan.FromDays(7)),
            top30Days = Top(TimeSpan.FromDays(TranscriptionUsageMaxDays)),
            userDays,
            queue = queueState
        });
    }

    [HttpGet("transcriptions/users/{userId}")]
    public async Task<IResult> GetUserTranscriptions(string userId, [FromQuery] int offset = 0)
    {
        var rows = await userContext.UserTranscriptions.AsNoTracking()
                                    .Where(t => t.UserId == userId)
                                    .OrderByDescending(t => t.CreatedAt).ThenBy(t => t.Id)
                                    .Skip(Math.Max(0, offset)).Take(TranscriptionUserPageSize + 1)
                                    .Select(t => new { t.Id, t.Title, t.Source, t.Method, t.Status, t.AudioSeconds, t.LineCount, t.CreatedAt, t.CompletedAt })
                                    .ToListAsync();
        var userName = await userContext.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.UserName).FirstOrDefaultAsync();

        return Results.Ok(new
        {
            userName = userName ?? userId,
            items = rows.Take(TranscriptionUserPageSize).Select(t => new TranscriptionAdminItemDto(
                                                                    t.Id, t.Title, WireName<TranscriptionSource>.Of(t.Source),
                                                                    WireName<TranscriptionMethod>.Of(t.Method),
                                                                    WireName<TranscriptionStatus>.Of(t.Status), t.AudioSeconds, t.LineCount,
                                                                    t.CreatedAt, t.CompletedAt)),
            hasMore = rows.Count > TranscriptionUserPageSize
        });
    }

    private static string ChannelName(TranscriptionChannel channel) => channel switch
    {
        TranscriptionChannel.Web => "web",
        TranscriptionChannel.Mpv => "mpv",
        TranscriptionChannel.YouTubeWhole => "youtubeWhole",
        TranscriptionChannel.YouTubePassive => "youtubePassive",
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, null)
    };
}

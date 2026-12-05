using Jiten.Api.Services;
using Jiten.Core.Data.FSRS;

namespace Jiten.Api.Helpers;

public static class FsrsExportMapping
{
    public static FsrsReviewLogExportDto ToExport(FsrsReviewLog log)
        => new()
           {
               Rating = log.Rating, ReviewDateTime = ToUnix(log.ReviewDateTime), ReviewDuration = log.ReviewDuration, State = log.State
           };

    public static FsrsReviewLogExportDto ToExport(PackedReview review)
        => new()
           {
               Rating = review.Rating, ReviewDateTime = ToUnix(review.ReviewDateTime), ReviewDuration = review.ReviewDuration,
               State = review.State
           };

    public static T WithSchedule<T>(this T dto, FsrsCard card) where T : FsrsCardScheduleExportDto
    {
        dto.State = card.State;
        dto.Step = card.Step;
        dto.Stability = card.Stability.FiniteOrNull();
        dto.Difficulty = card.Difficulty.FiniteOrNull();
        dto.StabilityFast = card.StabilityFast.FiniteOrNull();
        dto.Due = ToUnix(card.Due);
        dto.LastReview = card.LastReview.HasValue ? ToUnix(card.LastReview.Value) : null;
        dto.CreatedAt = ToUnix(card.CreatedAt);
        dto.Source = card.Source;
        dto.SourceBatchId = card.SourceBatchId;
        dto.ReviewLogs = card.ReviewLogs.OrderBy(r => r.ReviewDateTime).Select(ToExport).ToList();
        return dto;
    }

    public static T WithSchedule<T>(this T dto, FsrsCardArchive archive) where T : FsrsArchiveScheduleExportDto
    {
        var (reviews, _) = CardArchiveService.ReadReviews(archive);
        dto.ArchivedAt = ToUnix(archive.ArchivedAt);
        dto.Reason = archive.Reason;
        dto.State = archive.State;
        dto.Step = archive.Step;
        dto.Stability = archive.Stability.FiniteOrNull();
        dto.Difficulty = archive.Difficulty.FiniteOrNull();
        dto.StabilityFast = archive.StabilityFast.FiniteOrNull();
        dto.Due = ToUnix(archive.Due);
        dto.LastReview = archive.LastReview.HasValue ? ToUnix(archive.LastReview.Value) : null;
        dto.Lapses = archive.Lapses;
        dto.CardCreatedAt = ToUnix(archive.CardCreatedAt);
        dto.Source = archive.Source;
        dto.ReviewCount = archive.ReviewCount;
        dto.HistoryMerged = archive.HistoryMerged;
        dto.ReviewLogs = reviews.Select(ToExport).ToList();
        return dto;
    }

    /// <summary>Copies the backup's schedule onto a card; a missing creation time keeps the card's own.</summary>
    public static void ApplySchedule(FsrsCard card, FsrsCardScheduleExportDto dto)
    {
        card.State = dto.State;
        card.Step = dto.Step;
        card.Stability = dto.Stability;
        card.Difficulty = dto.Difficulty;
        card.Due = FromUnix(dto.Due);
        card.LastReview = dto.LastReview.HasValue ? FromUnix(dto.LastReview.Value) : null;
        if (dto.CreatedAt > 0)
            card.CreatedAt = FromUnix(dto.CreatedAt);
    }

    /// <summary>The archive row a backup entry describes, without its identity columns, which the caller sets per card type.</summary>
    public static FsrsCardArchive ArchiveFromExport(string userId, FsrsArchiveScheduleExportDto dto)
    {
        var packed = ReviewLogPacker.Pack(dto.ReviewLogs.Select(l => new PackedReview(l.Rating, FromUnix(l.ReviewDateTime), l.ReviewDuration,
                                                                                      l.State)));
        return new FsrsCardArchive
               {
                   UserId = userId,
                   ArchivedAt = FromUnix(dto.ArchivedAt),
                   Reason = dto.Reason,
                   State = dto.State,
                   Step = dto.Step,
                   Stability = dto.Stability,
                   Difficulty = dto.Difficulty,
                   StabilityFast = dto.StabilityFast,
                   Due = FromUnix(dto.Due),
                   LastReview = dto.LastReview.HasValue ? FromUnix(dto.LastReview.Value) : null,
                   Lapses = dto.Lapses,
                   CardCreatedAt = FromUnix(dto.CardCreatedAt),
                   Source = Enum.IsDefined(dto.Source) ? dto.Source : CardSource.Unknown,
                   ReviewCount = Math.Max(dto.ReviewCount, packed.ReviewCount),
                   HistoryMerged = dto.HistoryMerged,
                   FirstReview = packed.FirstReview,
                   HistoryTruncated = packed.Truncated,
                   Logs = packed.Logs
               };
    }

    private static long ToUnix(DateTime utc) => new DateTimeOffset(utc).ToUnixTimeSeconds();

    private static DateTime FromUnix(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
}

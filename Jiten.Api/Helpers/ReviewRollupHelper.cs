using Hangfire;
using Jiten.Api.Jobs;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Helpers;

/// <summary>
/// Maintains <see cref="UserReviewDaily"/>, the derived per-day activity counters behind the heatmap,
/// streaks and activity totals.
/// </summary>
public static class ReviewRollupHelper
{
    /// <summary>
    /// The day a review belongs to, resolved at the offset in force at that instant rather than the one in
    /// force now. Writes and rebuilds must agree across a DST boundary, and a rebuild must land on the same
    /// days whatever time of year it runs.
    /// </summary>
    public static DateOnly LocalDateOf(DateTime reviewUtc, TimeZoneInfo? timezone)
        => timezone == null
            ? DateOnly.FromDateTime(reviewUtc)
            : DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(reviewUtc, DateTimeKind.Utc), timezone));

    /// <summary>A day with no review yet does not break the current streak: it then counts from yesterday.</summary>
    public static (int currentStreak, int longestStreak) ComputeStreaks(List<DateTime> sortedDatesDesc, DateTime today)
    {
        if (sortedDatesDesc.Count == 0)
            return (0, 0);

        var currentStreak = 0;
        var checkDate = today;

        if (sortedDatesDesc[0].Date != today)
        {
            if (sortedDatesDesc[0].Date == today.AddDays(-1))
                checkDate = today.AddDays(-1);
            else
                goto longestOnly;
        }

        foreach (var date in sortedDatesDesc)
        {
            if (date.Date == checkDate)
            {
                currentStreak++;
                checkDate = checkDate.AddDays(-1);
            }
            else if (date.Date < checkDate)
                break;
        }

        longestOnly:

        var longest = 0;
        var streak = 1;
        for (var i = 1; i < sortedDatesDesc.Count; i++)
        {
            if (sortedDatesDesc[i - 1].Date.AddDays(-1) == sortedDatesDesc[i].Date)
                streak++;
            else
            {
                longest = Math.Max(longest, streak);
                streak = 1;
            }
        }
        longest = Math.Max(longest, streak);

        return (currentStreak, Math.Max(longest, currentStreak));
    }

    /// <summary>
    /// Adds a signed delta to one day's counters, creating the row if needed. Negative deltas floor at zero,
    /// so a decrement can never leave a day reporting a negative count.
    /// </summary>
    /// <param name="cardType">The reviewed card's type: kanji reviews also move <see cref="UserReviewDaily.KanjiReviewCount"/>.</param>
    public static async Task ApplyDeltaAsync(
        UserDbContext ctx, string userId, DateOnly localDate, CardType cardType,
        int reviewDelta, int correctDelta, int newCardDelta, long durationDeltaMs)
    {
        if (reviewDelta == 0 && correctDelta == 0 && newCardDelta == 0 && durationDeltaMs == 0)
            return;

        var kanjiDelta = CardTypeRules.KanjiReviewDelta(cardType, reviewDelta);

        if (ctx.Database.ProviderName?.Contains("Npgsql") == true)
        {
            await ctx.Database.ExecuteSqlRawAsync("""
                INSERT INTO "user"."UserReviewDailies"
                    ("UserId","LocalDate","ReviewCount","CorrectCount","NewCardCount","TotalDurationMs","KanjiReviewCount")
                VALUES ({0}::uuid, {1}, GREATEST(0, {2}), GREATEST(0, {3}), GREATEST(0, {4}), GREATEST(0, {5}), GREATEST(0, {6}))
                ON CONFLICT ("UserId","LocalDate") DO UPDATE SET
                    "ReviewCount"     = GREATEST(0, "UserReviewDailies"."ReviewCount"     + {2}),
                    "CorrectCount"    = GREATEST(0, "UserReviewDailies"."CorrectCount"    + {3}),
                    "NewCardCount"    = GREATEST(0, "UserReviewDailies"."NewCardCount"    + {4}),
                    "TotalDurationMs" = GREATEST(0, "UserReviewDailies"."TotalDurationMs" + {5}),
                    "KanjiReviewCount" = GREATEST(0, "UserReviewDailies"."KanjiReviewCount" + {6})
                """,
                Guid.Parse(userId), localDate, reviewDelta, correctDelta, newCardDelta, durationDeltaMs, kanjiDelta);
            return;
        }

        var row = await ctx.UserReviewDailies.FirstOrDefaultAsync(d => d.UserId == userId && d.LocalDate == localDate);
        if (row == null)
        {
            row = new UserReviewDaily { UserId = userId, LocalDate = localDate };
            ctx.UserReviewDailies.Add(row);
        }

        row.ReviewCount = Math.Max(0, row.ReviewCount + reviewDelta);
        row.KanjiReviewCount = Math.Max(0, row.KanjiReviewCount + kanjiDelta);
        row.CorrectCount = Math.Max(0, row.CorrectCount + correctDelta);
        row.NewCardCount = Math.Max(0, row.NewCardCount + newCardDelta);
        row.TotalDurationMs = Math.Max(0, row.TotalDurationMs + durationDeltaMs);
        await ctx.SaveChangesAsync();
    }

    public static async Task MarkDirty(UserDbContext ctx, string userId)
    {
        if (ctx.Database.ProviderName?.Contains("Npgsql") == true)
        {
            var userGuid = Guid.Parse(userId);
            var rows = await ctx.Database.ExecuteSqlRawAsync("""
                UPDATE "user"."UserMetadatas" SET "ReviewRollupDirty" = TRUE WHERE "UserId" = {0}::uuid
                """, userGuid);

            if (rows == 0)
            {
                await ctx.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "user"."UserMetadatas" ("UserId", "CoverageDirty", "ReviewRollupDirty")
                    VALUES ({0}::uuid, FALSE, TRUE)
                    ON CONFLICT DO NOTHING
                    """, userGuid);
            }

            return;
        }

        var metadata = await ctx.UserMetadatas.FirstOrDefaultAsync(m => m.UserId == userId);
        if (metadata != null)
            metadata.ReviewRollupDirty = true;
        else
            ctx.UserMetadatas.Add(new UserMetadata { UserId = userId, ReviewRollupDirty = true });

        await ctx.SaveChangesAsync();
    }

    public static async Task MarkDirtyAndQueue(UserDbContext ctx, IBackgroundJobClient backgroundJobs, string userId)
    {
        await MarkDirty(ctx, userId);
        backgroundJobs.Enqueue<ReviewRollupJob>(job => job.RebuildForUser(userId));
    }

    /// <summary>
    /// Clears the dirty flag ahead of a rebuild and reports whether one is owed. Clearing first means a write
    /// that lands mid-rebuild re-dirties the user instead of being wiped by the finishing stamp.
    /// </summary>
    public static async Task<bool> TryClaimDirty(UserDbContext ctx, string userId)
    {
        if (ctx.Database.ProviderName?.Contains("Npgsql") == true)
        {
            var rows = await ctx.Database.ExecuteSqlRawAsync("""
                UPDATE "user"."UserMetadatas" SET "ReviewRollupDirty" = FALSE
                WHERE "UserId" = {0}::uuid AND ("ReviewRollupDirty" OR "ReviewRollupRebuiltAt" IS NULL)
                """, Guid.Parse(userId));

            return rows > 0 || !await ctx.UserMetadatas.AsNoTracking().AnyAsync(m => m.UserId == userId);
        }

        var metadata = await ctx.UserMetadatas.FirstOrDefaultAsync(m => m.UserId == userId);
        if (metadata == null)
            return true;
        if (!metadata.ReviewRollupDirty && metadata.ReviewRollupRebuiltAt != null)
            return false;

        metadata.ReviewRollupDirty = false;
        await ctx.SaveChangesAsync();
        return true;
    }

    /// <summary>Stamps the rebuild time without touching the dirty flag; see <see cref="TryClaimDirty"/>.</summary>
    public static async Task StampRebuilt(UserDbContext ctx, string userId)
    {
        var now = DateTime.UtcNow;

        if (ctx.Database.ProviderName?.Contains("Npgsql") == true)
        {
            var userGuid = Guid.Parse(userId);
            var rows = await ctx.Database.ExecuteSqlRawAsync("""
                UPDATE "user"."UserMetadatas" SET "ReviewRollupRebuiltAt" = {1} WHERE "UserId" = {0}::uuid
                """, userGuid, now);

            if (rows == 0)
            {
                await ctx.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "user"."UserMetadatas" ("UserId", "CoverageDirty", "ReviewRollupDirty", "ReviewRollupRebuiltAt")
                    VALUES ({0}::uuid, FALSE, FALSE, {1})
                    ON CONFLICT DO NOTHING
                    """, userGuid, now);
            }

            return;
        }

        var metadata = await ctx.UserMetadatas.FirstOrDefaultAsync(m => m.UserId == userId);
        if (metadata == null)
        {
            metadata = new UserMetadata { UserId = userId };
            ctx.UserMetadatas.Add(metadata);
        }

        metadata.ReviewRollupRebuiltAt = now;
        await ctx.SaveChangesAsync();
    }

    /// <summary>
    /// Clears the dirty flag and stamps the rebuild time. Touches only those two columns, so it cannot
    /// clobber a concurrent write to the rest of the row (activity bumps, coverage flags).
    /// </summary>
    public static async Task MarkRebuilt(UserDbContext ctx, string userId)
    {
        var now = DateTime.UtcNow;

        if (ctx.Database.ProviderName?.Contains("Npgsql") == true)
        {
            var userGuid = Guid.Parse(userId);
            var rows = await ctx.Database.ExecuteSqlRawAsync("""
                UPDATE "user"."UserMetadatas"
                SET "ReviewRollupDirty" = FALSE, "ReviewRollupRebuiltAt" = {1}
                WHERE "UserId" = {0}::uuid
                """, userGuid, now);

            if (rows == 0)
            {
                await ctx.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "user"."UserMetadatas" ("UserId", "CoverageDirty", "ReviewRollupDirty", "ReviewRollupRebuiltAt")
                    VALUES ({0}::uuid, FALSE, FALSE, {1})
                    ON CONFLICT DO NOTHING
                    """, userGuid, now);
            }

            return;
        }

        var metadata = await ctx.UserMetadatas.FirstOrDefaultAsync(m => m.UserId == userId);
        if (metadata == null)
        {
            metadata = new UserMetadata { UserId = userId };
            ctx.UserMetadatas.Add(metadata);
        }

        metadata.ReviewRollupDirty = false;
        metadata.ReviewRollupRebuiltAt = now;
        await ctx.SaveChangesAsync();
    }

    /// <summary>
    /// Every day the user has studied, or null when no rebuild has run for them yet. Callers fall back to the
    /// log-join query on null, so stats stay correct for users the backfill has not reached.
    /// </summary>
    public static async Task<List<UserReviewDaily>?> TryLoadAsync(UserDbContext ctx, string userId)
    {
        var metadata = await ctx.UserMetadatas
                                .AsNoTracking()
                                .FirstOrDefaultAsync(m => m.UserId == userId);

        if (metadata is not { ReviewRollupRebuiltAt: not null, ReviewRollupDirty: false })
            return null;

        return await ctx.UserReviewDailies
                        .AsNoTracking()
                        .Where(d => d.UserId == userId && d.ReviewCount > 0)
                        .OrderBy(d => d.LocalDate)
                        .ToListAsync();
    }
}

using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

/// <summary>An archived review. PseudoCardId is negative, so it never collides with a live FsrsCard.CardId.</summary>
public readonly record struct ArchivedReview(long PseudoCardId, DateTime ReviewUtc, FsrsRating Rating, int? DurationMs, FsrsState? State = null);

/// <summary>A review from either source. CardId is negative for one that came out of the archive.</summary>
public readonly record struct UserReview(long CardId, DateTime ReviewUtc, FsrsRating Rating, int? DurationMs, FsrsState? State = null);

/// <summary>
/// Writes removed cards to <see cref="FsrsCardArchive"/>
/// </summary>
public static class CardArchiveService
{
    private const int BulkChunkSize = 2000;

    public static async Task<int> ArchiveCardsAsync(
        UserDbContext ctx, string userId, IReadOnlyList<FsrsCard> cards,
        CardArchiveReason reason, Func<FsrsCard, byte?>? coveringIndex = null)
    {
        if (cards.Count == 0)
            return 0;

        var cardIds = cards.Where(c => c.CardId > 0).Select(c => c.CardId).ToList();

        var logsByCard = cardIds.Count == 0
            ? new Dictionary<long, List<FsrsReviewLog>>()
            : (await ctx.FsrsReviewLogs
                        .AsNoTracking()
                        .Where(l => cardIds.Contains(l.CardId))
                        .ToListAsync())
              .GroupBy(l => l.CardId)
              .ToDictionary(g => g.Key, g => g.ToList());

        var entries = cards.Select(c => (Card: c, Reviews: (IReadOnlyList<PackedReview>)
                                            (logsByCard.GetValueOrDefault(c.CardId) ?? [])
                                            .Select(l => new PackedReview(l.Rating, l.ReviewDateTime, l.ReviewDuration, l.State))
                                            .ToList()))
                           .ToList();

        return await WriteAsync(ctx, userId, entries, reason, coveringIndex);
    }

    /// <summary>
    /// Archives cards an importer resolved not to insert
    /// Entries with no reviews are ignored
    /// </summary>
    public static Task<int> ArchiveUninsertedCardsAsync(
        UserDbContext ctx, string userId,
        IReadOnlyList<(FsrsCard Card, IReadOnlyList<PackedReview> Reviews)> entries,
        CardArchiveReason reason, Func<FsrsCard, byte?>? coveringIndex = null)
    {
        var withHistory = entries.Where(e => e.Reviews.Count > 0).ToList();
        return withHistory.Count == 0
            ? Task.FromResult(0)
            : WriteAsync(ctx, userId, withHistory, reason, coveringIndex);
    }

    private static async Task<int> WriteAsync(
        UserDbContext ctx, string userId, IReadOnlyList<(FsrsCard Card, IReadOnlyList<PackedReview> Reviews)> entries,
        CardArchiveReason reason, Func<FsrsCard, byte?>? coveringIndex)
    {
        var archivedAt = DateTime.UtcNow;
        var existing = await LoadExistingAsync(ctx, userId, entries.Select(e => CardKey.Of(e.Card)));

        foreach (var (card, logs) in entries)
        {
            var key = CardKey.Of(card);

            // The unique key permits only one row per form, so a re-archived form unions its history into the
            // row already there rather than starting a second one.
            if (existing.TryGetValue(key, out var row))
                MergeInto(row, logs, 0);
            else
            {
                var packed = ReviewLogPacker.Pack(logs);
                row = new FsrsCardArchive
                      {
                          UserId = userId,
                          CardType = card.CardType,
                          WordId = card.WordId,
                          ReadingIndex = card.ReadingIndex,
                          KanjiCharacter = card.KanjiCharacter,
                          ReviewCount = packed.ReviewCount,
                          FirstReview = packed.FirstReview,
                          HistoryTruncated = packed.Truncated,
                          Logs = packed.Logs
                      };
                await ctx.FsrsCardArchives.AddAsync(row);
                existing[key] = row;
            }

            row.ArchivedAt = archivedAt;
            row.Reason = reason;
            row.CoveringReadingIndex = coveringIndex?.Invoke(card);
            row.State = card.State;
            row.Step = card.Step;
            row.Stability = card.Stability;
            row.Difficulty = card.Difficulty;
            row.StabilityFast = card.StabilityFast;
            row.Due = card.Due;
            row.LastReview = card.LastReview;
            row.Lapses = card.Lapses;
            row.CardCreatedAt = card.CreatedAt;
            row.Source = card.Source;
        }

        return entries.Count;
    }

    /// <summary>
    /// Archives everything the query matches, in chunks, saving each chunk. Call before an
    /// <c>ExecuteDeleteAsync</c> on the same query, inside a transaction, since the delete bypasses the
    /// change tracker and the per-chunk saves are only atomic with it under one.
    /// </summary>
    public static async Task<int> ArchiveByQueryAsync(
        UserDbContext ctx, string userId, IQueryable<FsrsCard> query, CardArchiveReason reason)
    {
        var archived = 0;
        var cursor = 0L;

        while (true)
        {
            var cards = await query.AsNoTracking()
                                   .Where(c => c.CardId > cursor)
                                   .OrderBy(c => c.CardId)
                                   .Take(BulkChunkSize)
                                   .ToListAsync();

            if (cards.Count == 0)
                break;

            archived += await ArchiveCardsAsync(ctx, userId, cards, reason);
            // Flushed per chunk, or every chunk's archive rows and unpacked histories pile up in the change
            // tracker at once. The caller's transaction still makes the whole run atomic.
            await ctx.SaveChangesAsync();

            cursor = cards[^1].CardId;
        }

        return archived;
    }

    /// <summary>
    /// Folds <paramref name="source"/> into <paramref name="target"/> so a word merge that lands two archive
    /// rows on the same form leaves one. The caller deletes <paramref name="source"/>.
    /// </summary>
    public static void MergeArchiveRows(FsrsCardArchive target, FsrsCardArchive source)
    {
        var (reviews, corrupt) = ReadReviews(source);
        MergeInto(target, reviews, Math.Max(0, source.ReviewCount - reviews.Count), corrupt);

        if (source.ArchivedAt <= target.ArchivedAt)
            return;

        target.ArchivedAt = source.ArchivedAt;
        target.Reason = source.Reason;
        target.CoveringReadingIndex = source.CoveringReadingIndex;
        target.State = source.State;
        target.Step = source.Step;
        target.Stability = source.Stability;
        target.Difficulty = source.Difficulty;
        target.StabilityFast = source.StabilityFast;
        target.Due = source.Due;
        target.LastReview = source.LastReview;
        target.Lapses = source.Lapses;
        target.CardCreatedAt = source.CardCreatedAt;
        target.Source = source.Source;
    }

    private static void MergeInto(FsrsCardArchive row, IEnumerable<PackedReview> incoming, int incomingMissing,
                                  bool incomingCorrupt = false)
    {
        var incomingList = incoming as IReadOnlyCollection<PackedReview> ?? incoming.ToList();
        var (existingReviews, corrupt) = ReadReviews(row);

        var missing = Math.Max(0, row.ReviewCount - existingReviews.Count) + incomingMissing;
        var union = DistinctBySecond(existingReviews.Concat(incomingList)).ToList();

        if (union.Count > DistinctBySecond(incomingList).Count() || missing > 0)
            row.HistoryMerged = true;

        var packed = ReviewLogPacker.Pack(union, markTruncated: missing > 0 || corrupt || incomingCorrupt);

        row.Logs = packed.Logs;
        row.FirstReview = packed.FirstReview;
        row.HistoryTruncated = packed.Truncated;
        row.ReviewCount = packed.ReviewCount + missing;
    }

    /// <summary>
    /// Every archived review for a user, each carrying a negative pseudo-card id derived from its archive row.
    /// </summary>
    /// <param name="cardType">Null reads every card type.</param>
    public static async Task<List<ArchivedReview>> LoadArchivedReviewsAsync(UserDbContext ctx, string userId, CardType? cardType)
    {
        var archives = ctx.FsrsCardArchives.AsNoTracking().Where(a => a.UserId == userId);
        if (cardType is { } type)
            archives = archives.Where(a => a.CardType == type);

        var rows = await archives
                            .Where(a => a.ReviewCount > 0 && a.Logs != null && a.FirstReview != null)
                            .Select(a => new { a.ArchiveId, a.FirstReview, a.Logs })
                            .ToListAsync();

        var result = new List<ArchivedReview>();

        foreach (var row in rows)
        {
            var (reviews, _) = ReadReviews(row.Logs, row.FirstReview);
            foreach (var review in reviews)
                result.Add(new ArchivedReview(-row.ArchiveId, review.ReviewDateTime, review.Rating, review.ReviewDuration, review.State));
        }

        return result;
    }

    /// <summary>
    /// A user's whole grading history
    /// </summary>
    /// <param name="cardType">Null reads every card type, as streaks and the heatmap do; parameter fits and per-type figures pass their type.</param>
    public static async Task<List<UserReview>> LoadAllReviewsAsync(UserDbContext ctx, string userId, CardType? cardType)
    {
        var logs = ctx.FsrsReviewLogs.AsNoTracking().Where(l => l.Card.UserId == userId);
        if (cardType is { } type)
            logs = logs.Where(l => l.Card.CardType == type);

        var live = await logs
                            .Where(l => l.Rating >= FsrsRating.Again && l.Rating <= FsrsRating.Easy)
                            .Select(l => new { l.CardId, l.ReviewDateTime, l.Rating, l.ReviewDuration, l.State })
                            .ToListAsync();

        var archived = await LoadArchivedReviewsAsync(ctx, userId, cardType);

        var all = new List<UserReview>(live.Count + archived.Count);
        foreach (var l in live)
            all.Add(new UserReview(l.CardId, l.ReviewDateTime, l.Rating, l.ReviewDuration, l.State));
        foreach (var a in archived)
            all.Add(new UserReview(a.PseudoCardId, a.ReviewUtc, a.Rating, a.DurationMs, a.State));

        all.Sort(static (x, y) => x.CardId != y.CardId
                     ? x.CardId.CompareTo(y.CardId)
                     : x.ReviewUtc.CompareTo(y.ReviewUtc));

        return all;
    }

    /// <summary>
    /// Every local date the user has reviewed on, live and archived
    /// </summary>
    public static async Task<HashSet<DateOnly>> LoadAllReviewDatesAsync(UserDbContext ctx, string userId, TimeZoneInfo? timezone)
    {
        var dates = await ctx.FsrsReviewLogs
                             .AsNoTracking()
                             .Where(l => l.Card.UserId == userId)
                             .Select(l => l.ReviewDateTime)
                             .ToListAsync();

        var result = new HashSet<DateOnly>();
        foreach (var utc in dates)
            result.Add(ReviewRollupHelper.LocalDateOf(utc, timezone));

        foreach (var review in await LoadArchivedReviewsAsync(ctx, userId, null))
            result.Add(ReviewRollupHelper.LocalDateOf(review.ReviewUtc, timezone));

        return result;
    }

    /// <summary>
    /// Drops from archive rows the reviews now held live on the given cards, matched by second-truncated
    /// timestamp
    /// </summary>
    public static async Task<int> DropReviewsHeldLiveAsync(
        UserDbContext ctx, string userId, IReadOnlyList<FsrsCard> cards,
        Func<FsrsCard, IEnumerable<DateTime>> liveReviewTimes)
    {
        if (cards.Count == 0)
            return 0;

        var byKey = new Dictionary<CardKey, FsrsCard>();
        foreach (var card in cards)
            byKey.TryAdd(CardKey.Of(card), card);
        var rows = await LoadExistingAsync(ctx, userId, byKey.Keys);

        var changed = 0;

        foreach (var (key, row) in rows)
        {
            if (ctx.Entry(row).State == EntityState.Deleted)
                continue;

            var (reviews, corrupt) = ReadReviews(row);
            if (corrupt || reviews.Count == 0)
                continue;

            var live = byKey[key];
            var liveTimes = liveReviewTimes(live).Select(TruncateToSecond).ToHashSet();
            if (liveTimes.Count == 0)
                continue;

            var kept = reviews.Where(r => !liveTimes.Contains(TruncateToSecond(r.ReviewDateTime))).ToList();
            if (kept.Count == reviews.Count)
                continue;

            var missing = Math.Max(0, row.ReviewCount - reviews.Count);
            var packed = ReviewLogPacker.Pack(kept, markTruncated: missing > 0 || row.HistoryTruncated);

            row.Logs = packed.Logs;
            row.FirstReview = packed.FirstReview;
            row.HistoryTruncated = packed.Truncated;
            row.ReviewCount = packed.ReviewCount + missing;
            changed++;
        }

        return changed;
    }

    /// <summary>Unpacks a row's history, reporting corruption rather than passing it off as an empty history.</summary>
    public static (List<PackedReview> Reviews, bool Corrupt) ReadReviews(FsrsCardArchive row)
        => ReadReviews(row.Logs, row.FirstReview);

    private static (List<PackedReview> Reviews, bool Corrupt) ReadReviews(byte[]? logs, DateTime? firstReview)
    {
        if (logs is not { Length: > 0 } || !firstReview.HasValue)
            return ([], false);

        try
        {
            return (ReviewLogPacker.Unpack(logs, firstReview.Value), false);
        }
        catch (InvalidDataException)
        {
            return ([], true);
        }
    }

    /// <summary>Tracked archive rows for the keys, including rows added earlier in this unit of work and not saved yet.</summary>
    public static async Task<Dictionary<CardKey, FsrsCardArchive>> LoadExistingAsync(
        UserDbContext ctx, string userId, IEnumerable<CardKey> keys)
    {
        var keySet = keys.ToHashSet();
        var result = new Dictionary<CardKey, FsrsCardArchive>();
        if (keySet.Count == 0)
            return result;

        var wordIds = keySet.Where(k => k.Type == CardType.Word).Select(k => k.WordId).Distinct().ToList();
        if (wordIds.Count > 0)
        {
            var rows = await ctx.WordCardArchives
                                .Where(a => a.UserId == userId && wordIds.Contains(a.WordId!.Value))
                                .ToListAsync();

            foreach (var row in rows.Where(a => keySet.Contains(CardKey.Of(a))))
                result[CardKey.Of(row)] = row;
        }

        var characters = keySet.Where(k => k.Type == CardType.Kanji).Select(k => k.KanjiCharacter).Distinct().ToList();
        if (characters.Count > 0)
        {
            var rows = await ctx.KanjiCardArchives
                                .Where(a => a.UserId == userId && characters.Contains(a.KanjiCharacter!))
                                .ToListAsync();

            foreach (var row in rows)
                result[CardKey.Of(row)] = row;
        }

        // Rows added earlier in the same unit of work are not in the database yet; missing them here would
        // produce a second row for the form and violate the unique index at save time.
        foreach (var local in ctx.FsrsCardArchives.Local)
            if (local.UserId == userId && ctx.Entry(local).State == EntityState.Added
                && (local.CardType == CardType.Kanji || local.WordId != null) && keySet.Contains(CardKey.Of(local)))
                result.TryAdd(CardKey.Of(local), local);

        return result;
    }

    /// <summary>Second precision is the resolution shared by Anki exports, the packed blob and Jiten's own logs.</summary>
    public static DateTime TruncateToSecond(DateTime value)
        => new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, value.Kind);

    /// <summary>
    /// Drops reviews that collapse onto a timestamp already seen
    /// </summary>
    public static IEnumerable<PackedReview> DistinctBySecond(IEnumerable<PackedReview> reviews, HashSet<DateTime>? seen = null)
    {
        seen ??= [];
        foreach (var review in reviews)
            if (seen.Add(TruncateToSecond(review.ReviewDateTime)))
                yield return review;
    }
}

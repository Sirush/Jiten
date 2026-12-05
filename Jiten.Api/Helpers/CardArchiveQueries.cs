using System.Linq.Expressions;
using Jiten.Core.Data.FSRS;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Helpers;

public static class CardArchiveQueries
{
    public static IQueryable<FsrsCardArchive> WithReason(this IQueryable<FsrsCardArchive> query, CardArchiveReason? reason)
        => reason is { } value ? query.Where(a => a.Reason == value) : query;

    /// <summary>Newest removal first.</summary>
    public static async Task<(int Total, List<T> Rows)> PageAsync<T>(this IQueryable<FsrsCardArchive> query, int offset, int limit,
                                                                    Expression<Func<FsrsCardArchive, T>> selector)
    {
        var total = await query.CountAsync();
        var rows = await query.OrderByDescending(a => a.ArchivedAt)
                              .ThenBy(a => a.ArchiveId)
                              .Skip(offset)
                              .Take(limit)
                              .Select(selector)
                              .ToListAsync();
        return (total, rows);
    }

    /// <summary>The oldest <paramref name="max"/> rows' keys, and how many rows that leaves for a later call.</summary>
    public static async Task<(List<T> Keys, int Remaining)> TakeForRestoreAsync<T>(this IQueryable<FsrsCardArchive> query, int max,
                                                                                  Expression<Func<FsrsCardArchive, T>> key)
    {
        var total = await query.CountAsync();
        var keys = await query.OrderBy(a => a.ArchiveId).Take(max).Select(key).ToListAsync();
        return (keys, Math.Max(0, total - keys.Count));
    }
}

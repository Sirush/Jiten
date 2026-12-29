using Hangfire;
using Jiten.Core;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Jobs;

/// <summary>Deletes refresh tokens that can no longer be redeemed.</summary>
public class RefreshTokenCleanupJob(IDbContextFactory<UserDbContext> contextFactory, ILogger<RefreshTokenCleanupJob> logger)
{
    /// <summary>Must stay longer than the reuse grace window of the refresh endpoint.</summary>
    private static readonly TimeSpan UsedTokenRetention = TimeSpan.FromDays(1);

    [Queue("default")]
    public async Task Run()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        context.Database.SetCommandTimeout(TimeSpan.FromMinutes(15));

        var now = DateTime.UtcNow;
        var usedBefore = now - UsedTokenRetention;
        var removed = await context.RefreshTokens
                                   .Where(t => t.ExpiryDate < now
                                               || t.IsRevoked
                                               || (t.IsUsed && (t.UsedAt == null || t.UsedAt < usedBefore)))
                                   .ExecuteDeleteAsync();
        if (removed > 0) logger.LogInformation("Removed {Removed} spent refresh tokens", removed);
    }
}

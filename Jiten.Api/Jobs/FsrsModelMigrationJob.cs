using Hangfire;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Jobs;

/// <summary>Recomputes each user's card type that follows <see cref="FsrsVersions.Unoptimised"/> but holds states from the other model; idempotent.</summary>
public class FsrsModelMigrationJob(
    IDbContextFactory<UserDbContext> userContextFactory,
    SrsRecomputeJob recomputeJob,
    ILogger<FsrsModelMigrationJob> logger)
{
    [Queue("default")]
    [DisableConcurrentExecution(timeoutInSeconds: 3600)]
    public async Task Run()
    {
        var target = FsrsVersions.Unoptimised;
        await using var userContext = await userContextFactory.CreateDbContextAsync();

        // Under FSRS-7 a reviewed card without a fast trace was last written by FSRS-6; under FSRS-6 any fast trace is stale.
        var candidates = target == FsrsVersion.V7
            ? await userContext.FsrsCards.Where(c => c.Stability != null && c.StabilityFast == null)
                               .Select(c => new { c.UserId, c.CardType }).Distinct().ToListAsync()
            : await userContext.FsrsCards.Where(c => c.StabilityFast != null)
                               .Select(c => new { c.UserId, c.CardType }).Distinct().ToListAsync();

        var blocksByType = new Dictionary<CardType, Dictionary<string, FsrsParameterBlock>>();
        foreach (var group in candidates.GroupBy(c => c.CardType))
        {
            var userIds = group.Select(c => c.UserId).ToList();
            blocksByType[group.Key] = await userContext.ParameterBlocks(group.Key).AsNoTracking()
                                                       .Where(s => userIds.Contains(s.UserId))
                                                       .ToDictionaryAsync(s => s.UserId);
        }

        var migrated = 0;
        var failed = 0;
        foreach (var (userId, cardType) in candidates.Select(c => (c.UserId, c.CardType)))
        {
            var (_, version) = FsrsSettingsHelper.ResolveParameters(blocksByType[cardType].GetValueOrDefault(userId));
            if (version != target)
                continue;

            try
            {
                await recomputeJob.RecomputeMemoryStates(userId, cardType);
                migrated++;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogError(ex, "FSRS model migration failed for user {UserId} ({CardType} cards)", userId, cardType);
            }
        }

        logger.LogInformation("FSRS model migration to FSRS-{Version}: recomputed {Migrated} of {Candidates} candidate user card types, {Failed} failed",
                              (int)target, migrated, candidates.Count, failed);

        // Surfaces the failures in Hangfire; the retry only revisits users still holding the other model's states.
        if (failed > 0)
            throw new InvalidOperationException($"FSRS model migration failed for {failed} user(s)");
    }
}

using Hangfire;
using Jiten.Core;
using Jiten.Parser.NameDiscovery;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Jobs;

public class RebuildFranchiseDfJob(
    IDbContextFactory<JitenDbContext> contextFactory,
    IConfiguration configuration,
    ILogger<RebuildFranchiseDfJob> logger)
{
    [Queue("stats")]
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task RebuildAsync(CancellationToken ct = default)
    {
        var outPath = FranchiseSpanDfCache.ResolveWritePath(configuration);
        if (string.IsNullOrWhiteSpace(outPath))
        {
            logger.LogWarning("RebuildFranchiseDfJob: neither Parser:FranchiseDfCachePath nor StaticFilesPath is configured; skipping.");
            return;
        }

        var cache = await FranchiseSpanDfCache.BuildAndSaveAsync(
            contextFactory,
            outPath,
            log: msg => logger.LogInformation("{Msg}", msg),
            ct: ct);

        logger.LogInformation("RebuildFranchiseDfJob ready: {Entries:N0} entries across {Franchises:N0} franchises.",
            cache.EntryCount, cache.TotalFranchises);
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Jiten.Api.Helpers;

public static class AdvisoryLock
{
    /// <summary>Held until the surrounding transaction ends; a no-op outside Postgres, where tests run one request at a time.</summary>
    public static Task LockForTransactionAsync(this DatabaseFacade database, int lockClass, string key, CancellationToken ct) =>
        database.IsNpgsql()
            ? database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0}, hashtext({1}))", [lockClass, key], ct)
            : Task.CompletedTask;
}

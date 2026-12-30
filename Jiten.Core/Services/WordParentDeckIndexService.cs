using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jiten.Core.Services;

/// <summary>Maintains the parent-only word index that the full coverage recompute reads instead of DeckWords.</summary>
public static class WordParentDeckIndexService
{
    /// <summary>A parse stamps LastUpdate before its DeckWords COPY lands, so parents touched this close to a build are treated as not covered by it.</summary>
    public static readonly TimeSpan BuildSafetyMargin = TimeSpan.FromHours(1);

    /// <summary>Above this many stale parents the per-deck fallback is skipped for reparsed parents; it also keeps that fallback too small for a bad plan.</summary>
    public const int StaleParentRebuildThreshold = 1000;

    public static readonly TimeSpan RebuildCooldown = TimeSpan.FromMinutes(15);

    private static readonly DateTime NeverStale = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);

    private const long RebuildLockKey = 7_212_026_001;

    /// <summary>Parents the index does not describe: updated after its snapshot ({0}) or absent from the built set ({1}). Yields "DeckId".</summary>
    public const string StaleParentsQuery = """
        SELECT d."DeckId"
        FROM "jiten"."Decks" d
        LEFT JOIN unnest({1}::int[]) AS built(id) ON built.id = d."DeckId"
        WHERE d."ParentDeckId" IS NULL
          AND (built.id IS NULL OR d."LastUpdate" > {0}::timestamptz)
        """;

    public sealed record BuildState(DateTime BuiltAt, int[] DeckIds)
    {
        public DateTime CoveredUntil => BuiltAt - BuildSafetyMargin;
    }

    /// <summary>StaleBounded: only parents absent from the build go through the DeckWords fallback, reparsed ones keep their indexed values. RebuildWanted: the caller should queue a rebuild off the user's path.</summary>
    public sealed record Freshness(BuildState Build, bool StaleBounded, bool RebuildWanted)
    {
        public DateTime StaleCutoff => StaleBounded ? NeverStale : Build.CoveredUntil;
    }

    private sealed class BuildRow
    {
        public DateTime BuiltAt { get; set; }
        public int[] DeckIds { get; set; } = [];
    }

    public static async Task<BuildState?> GetBuildAsync(DbContext db)
    {
        var row = await db.Database
                          .SqlQueryRaw<BuildRow>("""SELECT "BuiltAt", "DeckIds" FROM "jiten"."WordParentDeckIndexBuild" WHERE "Id" = 1""")
                          .FirstOrDefaultAsync();
        return row == null ? null : new BuildState(row.BuiltAt, row.DeckIds);
    }

    public static Task<int> CountStaleParentsAsync(DbContext db, BuildState build)
        => db.Database
             .SqlQueryRaw<int>($"""SELECT COUNT(*)::int AS "Value" FROM ({StaleParentsQuery}) s""",
                               build.CoveredUntil, build.DeckIds)
             .SingleAsync();

    /// <summary>Rebuilds inline only when the index is missing or empty; an over-stale index is used as-is so a user's recompute never waits on a full DeckWords scan.</summary>
    public static async Task<Freshness> EnsureFreshAsync(DbContext db, ILogger logger)
    {
        var requestedAt = DateTime.UtcNow;
        var build = await GetBuildAsync(db);
        if (build != null)
        {
            var hasRows = await db.Database
                                  .SqlQueryRaw<bool>("""SELECT EXISTS (SELECT 1 FROM "jiten"."WordParentDeckIndex") AS "Value" """)
                                  .SingleAsync();
            if (hasRows)
            {
                var stale = await CountStaleParentsAsync(db, build);
                if (stale <= StaleParentRebuildThreshold)
                    return new Freshness(build, StaleBounded: false, RebuildWanted: false);

                var rebuildWanted = build.BuiltAt <= requestedAt - RebuildCooldown;
                logger.LogInformation("WordParentDeckIndex: {Stale} stale parents exceed {Threshold}, using indexed values (rebuild wanted: {RebuildWanted})",
                                      stale, StaleParentRebuildThreshold, rebuildWanted);
                return new Freshness(build, StaleBounded: true, RebuildWanted: rebuildWanted);
            }
        }

        await RebuildAsync(db, logger, skipIfBuiltAfter: requestedAt);
        var fresh = await GetBuildAsync(db) ?? throw new InvalidOperationException("WordParentDeckIndex has no build row after a rebuild");
        return new Freshness(fresh, StaleBounded: false, RebuildWanted: false);
    }

    private sealed class DeckWeightRow
    {
        public int DeckId { get; set; }
        public long Weight { get; set; }
    }

    /// <summary>Sums, per parent deck, the weight of each given form the deck uses at least <paramref name="minOccurrences"/> times. Forms must be distinct.</summary>
    public static async Task<Dictionary<int, long>> SumWeightsByParentAsync(
        DbContext db, IReadOnlyCollection<(int WordId, byte ReadingIndex, int Weight)> forms, int minOccurrences, ILogger logger,
        CancellationToken ct = default)
    {
        if (forms.Count == 0)
            return new Dictionary<int, long>();

        var wordIds = forms.Select(f => f.WordId).ToArray();
        var readingIndexes = forms.Select(f => (short)f.ReadingIndex).ToArray();
        var weights = forms.Select(f => f.Weight).ToArray();

        var freshness = await EnsureFreshAsync(db, logger);
        var staleIds = await db.Database
                               .SqlQueryRaw<int>($"""SELECT s."DeckId" AS "Value" FROM ({StaleParentsQuery}) s""",
                                                 freshness.StaleCutoff, freshness.Build.DeckIds)
                               .ToArrayAsync(ct);

        var indexed = await db.Database.SqlQueryRaw<DeckWeightRow>("""
            SELECT u.deck_id AS "DeckId", SUM(f.weight)::bigint AS "Weight"
            FROM unnest({0}::int[], {1}::smallint[], {2}::int[]) AS f(word_id, reading_index, weight)
            JOIN "jiten"."WordParentDeckIndex" w ON w."WordId" = f.word_id AND w."ReadingIndex" = f.reading_index
            CROSS JOIN LATERAL unnest(w."DeckIds", w."Occurrences") AS u(deck_id, occ)
            WHERE u.occ >= {3}
            GROUP BY u.deck_id
            """, wordIds, readingIndexes, weights, minOccurrences).ToListAsync(ct);

        var totals = indexed.ToDictionary(r => r.DeckId, r => r.Weight);
        if (staleIds.Length == 0)
            return totals;

        foreach (var deckId in staleIds)
            totals.Remove(deckId);

        foreach (var row in await SumWeightsFromDeckWordsAsync(db, staleIds, wordIds, readingIndexes, weights, minOccurrences, ct))
            totals[row.DeckId] = row.Weight;

        return totals;
    }

    /// <summary>MATERIALIZED keeps the read deck-first; the planner could otherwise start from the forms and walk every deck that uses them.</summary>
    private static Task<List<DeckWeightRow>> SumWeightsFromDeckWordsAsync(DbContext db, int[] deckIds, int[] wordIds, short[] readingIndexes,
                                                                          int[] weights, int minOccurrences, CancellationToken ct)
        => db.Database.SqlQueryRaw<DeckWeightRow>("""
            WITH deck_words AS MATERIALIZED (
                SELECT dw."DeckId", dw."WordId", dw."ReadingIndex"
                FROM "jiten"."DeckWords" dw
                WHERE dw."DeckId" = ANY({0}) AND dw."Occurrences" >= {4}
            )
            SELECT dw."DeckId", SUM(f.weight)::bigint AS "Weight"
            FROM deck_words dw
            JOIN unnest({1}::int[], {2}::smallint[], {3}::int[]) AS f(word_id, reading_index, weight)
              ON f.word_id = dw."WordId" AND f.reading_index = dw."ReadingIndex"
            GROUP BY dw."DeckId"
            """, deckIds, wordIds, readingIndexes, weights, minOccurrences).ToListAsync(ct);

    private const string RemoveMissingFormsQuery = """
        DELETE FROM "jiten"."WordParentDeckIndex" w
        WHERE NOT EXISTS (SELECT 1 FROM _wpdi_new n WHERE n."WordId" = w."WordId" AND n."ReadingIndex" = w."ReadingIndex");
        """;

    /// <summary>Writes only the forms that differ: word pages read this table during a rebuild, so it must never be truncated or locked.</summary>
    private const string WriteChangedFormsQuery = """
        INSERT INTO "jiten"."WordParentDeckIndex" ("WordId", "ReadingIndex", "DeckIds", "Occurrences")
        SELECT n."WordId", n."ReadingIndex", n."DeckIds", n."Occurrences"
        FROM _wpdi_new n
        LEFT JOIN "jiten"."WordParentDeckIndex" w ON w."WordId" = n."WordId" AND w."ReadingIndex" = n."ReadingIndex"
        WHERE w."DeckIds" IS DISTINCT FROM n."DeckIds" OR w."Occurrences" IS DISTINCT FROM n."Occurrences"
        ON CONFLICT ("WordId", "ReadingIndex") DO UPDATE
        SET "DeckIds" = EXCLUDED."DeckIds", "Occurrences" = EXCLUDED."Occurrences";
        """;

    /// <summary>Rebuilds the index from DeckWords in one transaction, serialised on an advisory lock; a rebuild that landed after <paramref name="skipIfBuiltAfter"/> makes this one a no-op.</summary>
    public static async Task RebuildAsync(DbContext db, ILogger logger, DateTime? skipIfBuiltAfter = null)
    {
        var sw = Stopwatch.StartNew();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0});", RebuildLockKey);

        if (skipIfBuiltAfter != null)
        {
            var current = await GetBuildAsync(db);
            if (current != null && current.BuiltAt > skipIfBuiltAfter)
            {
                await tx.RollbackAsync();
                logger.LogInformation("WordParentDeckIndex: rebuilt concurrently at {BuiltAt:O}, skipping", current.BuiltAt);
                return;
            }
        }

        await db.Database.ExecuteSqlRawAsync("SET LOCAL work_mem = '1GB';");
        await db.Database.ExecuteSqlRawAsync("SET LOCAL max_parallel_workers_per_gather = 4;");
        // CTAS may use parallel workers for the scan and aggregate; INSERT ... SELECT may not.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE _wpdi_new ON COMMIT DROP AS
            SELECT dw."WordId", dw."ReadingIndex",
                   array_agg(dw."DeckId" ORDER BY dw."DeckId") AS "DeckIds",
                   array_agg(dw."Occurrences" ORDER BY dw."DeckId") AS "Occurrences"
            FROM "jiten"."DeckWords" dw
            JOIN "jiten"."Decks" d ON d."DeckId" = dw."DeckId"
            WHERE d."ParentDeckId" IS NULL
            GROUP BY dw."WordId", dw."ReadingIndex";
            """);
        await db.Database.ExecuteSqlRawAsync("ANALYZE _wpdi_new;");
        await db.Database.ExecuteSqlRawAsync(RemoveMissingFormsQuery);
        await db.Database.ExecuteSqlRawAsync(WriteChangedFormsQuery);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "jiten"."WordParentDeckIndexBuild" ("Id", "BuiltAt", "DeckIds")
            SELECT 1, now(), COALESCE(array_agg("DeckId"), ARRAY[]::int[])
            FROM "jiten"."Decks" WHERE "ParentDeckId" IS NULL
            ON CONFLICT ("Id") DO UPDATE SET "BuiltAt" = EXCLUDED."BuiltAt", "DeckIds" = EXCLUDED."DeckIds";
            """);
        await db.Database.ExecuteSqlRawAsync("""ANALYZE "jiten"."WordParentDeckIndex";""");
        await tx.CommitAsync();
        logger.LogInformation("WordParentDeckIndex rebuilt in {Elapsed}ms", sw.ElapsedMilliseconds);
    }
}

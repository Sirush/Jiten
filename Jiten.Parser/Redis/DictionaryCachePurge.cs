using StackExchange.Redis;

namespace Jiten.Parser.Data.Redis;

public static class DictionaryCachePurge
{
    /// <summary>Only caches derived from dictionary or parser output; every other key is state or expires by itself and must survive a purge.</summary>
    public static readonly string[] Prefixes =
    [
        "deckword:",
        "jmdict:word:",
        "jmdict:lookup:",
        "jiten:dict-search:",
        "jiten:watch:tokens:",
    ];

    private const int BatchSize = 1000;

    public static async Task<long> PurgeAsync(IConnectionMultiplexer connection)
    {
        var db = connection.GetDatabase();

        // The prefill marker goes first: an interrupted purge then reruns the prefill instead of leaving word keys missing for good.
        long deleted = await db.KeyDeleteAsync(RedisJmDictCache.InitializedKey) ? 1 : 0;

        foreach (var endpoint in connection.GetEndPoints())
        {
            var server = connection.GetServer(endpoint);
            if (!server.IsConnected || server.IsReplica) continue;

            foreach (var prefix in Prefixes)
            {
                var batch = new List<RedisKey>(BatchSize);
                await foreach (var key in server.KeysAsync(db.Database, prefix + "*", BatchSize))
                {
                    batch.Add(key);
                    if (batch.Count < BatchSize) continue;
                    deleted += await db.KeyDeleteAsync(batch.ToArray());
                    batch.Clear();
                }

                if (batch.Count > 0) deleted += await db.KeyDeleteAsync(batch.ToArray());
            }
        }

        return deleted;
    }
}

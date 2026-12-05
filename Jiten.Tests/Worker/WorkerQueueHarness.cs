using Jiten.Api.Services.UserVoices;
using Jiten.Api.Services.Worker;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using StackExchange.Redis;

namespace Jiten.Tests.Worker;

/// <summary>Runs the same queue scenario against the in-memory queue and, when a local Redis answers, the Redis queue under a throwaway key prefix.</summary>
public sealed class WorkerQueueHarness : IAsyncDisposable
{
    public const string Memory = "memory";
    public const string Redis = "redis";

    private static readonly Lazy<IConnectionMultiplexer?> SharedRedis = new(ConnectRedis);

    private readonly string? _prefix;

    private WorkerQueueHarness(IWorkerJobQueue queue, FakeTimeProvider time, string? prefix)
    {
        Queue = queue;
        Time = time;
        _prefix = prefix;
    }

    public IWorkerJobQueue Queue { get; }
    public FakeTimeProvider Time { get; }

    public static IEnumerable<object[]> Implementations()
    {
        yield return [Memory];
        if (SharedRedis.Value != null) yield return [Redis];
    }

    public static WorkerQueueHarness Create(string implementation, WorkerOptions? options = null)
    {
        options ??= new WorkerOptions();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

        if (implementation == Memory)
            return new WorkerQueueHarness(new InMemoryWorkerJobQueue(Options.Create(options), time), time, null);

        options.KeyPrefix = $"gpu:test:{Guid.NewGuid():N}:";
        var queue = new RedisWorkerJobQueue(SharedRedis.Value!, Options.Create(options), time, NullLogger<RedisWorkerJobQueue>.Instance);
        return new WorkerQueueHarness(queue, time, options.KeyPrefix);
    }

    public async ValueTask DisposeAsync()
    {
        if (_prefix == null) return;

        var redis = SharedRedis.Value!;
        await redis.GetSubscriber().UnsubscribeAsync(RedisChannel.Literal(_prefix + "signal"));
        var db = redis.GetDatabase();
        foreach (var endpoint in redis.GetEndPoints())
        {
            var server = redis.GetServer(endpoint);
            var keys = server.Keys(pattern: _prefix + "*").ToArray();
            if (keys.Length > 0) await db.KeyDeleteAsync(keys);
        }
    }

    private static IConnectionMultiplexer? ConnectRedis()
    {
        var connection = Environment.GetEnvironmentVariable("JITEN_TEST_REDIS") ?? "127.0.0.1:6379";
        try
        {
            var mux = ConnectionMultiplexer.Connect($"{connection},abortConnect=false,connectTimeout=1000,asyncTimeout=20000,syncTimeout=20000");
            if (mux.IsConnected) return mux;
            mux.Dispose();
        }
        catch (RedisConnectionException)
        {
        }
        return null;
    }
}

public static class WorkerTestServices
{
    public static WorkerSpeechService CreateSpeechService(WorkerOptions options, IWorkerJobQueue? queue = null)
    {
        var time = new FakeTimeProvider();
        return new WorkerSpeechService(queue ?? new InMemoryWorkerJobQueue(Options.Create(options), time), Options.Create(options),
                                       Mock.Of<IServiceScopeFactory>(), Mock.Of<IHttpClientFactory>(),
                                       new UserVoiceService(Mock.Of<IServiceScopeFactory>(), Mock.Of<Hangfire.IBackgroundJobClient>(), time, NullLogger<UserVoiceService>.Instance),
                                       time, NullLogger<WorkerSpeechService>.Instance);
    }
}

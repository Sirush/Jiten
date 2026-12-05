using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Jiten.Api.Services.Worker;

/// <summary>Queue state lives only in Redis so jobs survive deploys and two API instances can share one queue; every mutation is a single Lua script.</summary>
public sealed class RedisWorkerJobQueue : IWorkerJobQueue
{
    private const string PruneSoonLua = """
        local function prune_soon(p, v, cutoff)
          local qk = p .. 'q:1:' .. v
          local stale = redis.call('ZRANGEBYSCORE', qk, '-inf', cutoff)
          for _, sid in ipairs(stale) do
            redis.call('ZREM', qk, sid)
            redis.call('DEL', p .. 'job:' .. sid)
          end
        end
        """;

    private const string EnqueueScript = PruneSoonLua + "\n" + """
        local p = ARGV[1]
        local id = ARGV[2]
        local lane = ARGV[4]
        local cls = tonumber(ARGV[6])
        local now = tonumber(ARGV[7])
        local requester = ARGV[8]
        local window = tonumber(ARGV[12])
        local jk = p .. 'job:' .. id

        prune_soon(p, lane, ARGV[13])

        if redis.call('EXISTS', p .. 'failed:' .. id) == 1 then return 3 end

        local recent = 0
        local rk = p .. 'recent:' .. requester
        if requester ~= '' then
          redis.call('ZREMRANGEBYSCORE', rk, '-inf', now - window)
          recent = redis.call('ZCARD', rk)
        end

        local score = now + tonumber(ARGV[14])
        if requester ~= '' then score = score + tonumber(ARGV[9]) + tonumber(ARGV[10]) * recent end

        local result
        if redis.call('EXISTS', jk) == 1 then
          local j = redis.call('HMGET', jk, 'cls', 'state')
          local old = tonumber(j[1])
          if cls > old then
            redis.call('HSET', jk, 'cls', cls, 'score', score)
            if j[2] == 'q' then
              redis.call('ZREM', p .. 'q:' .. old .. ':' .. lane, id)
              redis.call('ZADD', p .. 'q:' .. cls .. ':' .. lane, score, id)
              redis.call('PUBLISH', p .. 'signal', 'jobs')
            end
          end
          result = 1
        else
          local cap = tonumber(ARGV[11])
          if requester ~= '' and cap > 0 then
            local ok = p .. 'req:' .. requester
            local members = redis.call('ZRANGE', ok, 0, -1)
            for _, m in ipairs(members) do
              if redis.call('EXISTS', p .. 'job:' .. m) == 0 then redis.call('ZREM', ok, m) end
            end
            if redis.call('ZCARD', ok) >= cap then return 2 end
            redis.call('ZADD', ok, now, id)
            redis.call('PEXPIRE', ok, 3600000)
          end
          redis.call('HSET', jk, 'kind', ARGV[3], 'lane', lane, 'payload', ARGV[5], 'target', ARGV[15], 'cls', cls, 'score', score,
                     'attempts', 0, 'state', 'q', 'worker', '')
          redis.call('ZADD', p .. 'q:' .. cls .. ':' .. lane, score, id)
          redis.call('PUBLISH', p .. 'signal', 'jobs')
          result = 0
        end

        if requester ~= '' then
          redis.call('ZADD', rk, now, id .. '@' .. now)
          redis.call('PEXPIRE', rk, window * 2)
        end
        return result
        """;

    private const string LeaseScript = PruneSoonLua + "\n" + """
        local p = ARGV[1]
        local now = tonumber(ARGV[2])
        local lk = p .. 'leases'

        local expired = redis.call('ZRANGEBYSCORE', lk, '-inf', now)
        for _, id in ipairs(expired) do
          redis.call('ZREM', lk, id)
          local jk = p .. 'job:' .. id
          local j = redis.call('HMGET', jk, 'attempts', 'cls', 'lane', 'score')
          if j[1] then
            if tonumber(j[1]) >= tonumber(ARGV[6]) then
              redis.call('DEL', jk)
              redis.call('SET', p .. 'failed:' .. id, '1', 'PX', ARGV[7])
              redis.call('PUBLISH', p .. 'signal', 'fail:' .. id)
            else
              redis.call('HSET', jk, 'state', 'q', 'worker', '')
              redis.call('ZADD', p .. 'q:' .. j[2] .. ':' .. j[3], j[4], id)
            end
          end
        end

        local lanes = {}
        for i = 11, #ARGV do
          lanes[#lanes + 1] = ARGV[i]
          prune_soon(p, ARGV[i], ARGV[8])
        end

        local out = {}
        local taken = 0
        for cls = 2, 0, -1 do
          local take = 1
          if cls == 1 then take = tonumber(ARGV[9]) end
          if cls == 0 then take = tonumber(ARGV[10]) end
          while taken < take do
            local bestId, bestScore, bestKey = nil, nil, nil
            for _, v in ipairs(lanes) do
              local qk = p .. 'q:' .. cls .. ':' .. v
              local top = redis.call('ZRANGE', qk, 0, 0, 'WITHSCORES')
              if top[1] then
                local s = tonumber(top[2])
                if bestScore == nil or s < bestScore or (s == bestScore and top[1] < bestId) then
                  bestId, bestScore, bestKey = top[1], s, qk
                end
              end
            end
            if bestId == nil then break end
            local jk = p .. 'job:' .. bestId
            if redis.call('EXISTS', jk) == 0 then
              redis.call('ZREM', bestKey, bestId)
            else
              local j = redis.call('HMGET', jk, 'kind', 'payload')
              redis.call('ZREM', bestKey, bestId)
              redis.call('HINCRBY', jk, 'attempts', 1)
              redis.call('HSET', jk, 'state', 'l', 'worker', ARGV[3])
              redis.call('ZADD', lk, now + tonumber(ARGV[4]), bestId)
              out[#out + 1] = bestId
              out[#out + 1] = j[1]
              out[#out + 1] = j[2]
              taken = taken + 1
            end
          end
          if taken > 0 then break end
        end
        return out
        """;

    private const string CompleteScript = """
        local p = ARGV[1]
        local id = ARGV[2]
        local jk = p .. 'job:' .. id
        local j = redis.call('HMGET', jk, 'state', 'worker', 'target')
        if j[1] ~= 'l' or j[2] ~= ARGV[3] then return false end
        redis.call('DEL', jk)
        redis.call('ZREM', p .. 'leases', id)
        redis.call('SET', p .. 'result:' .. id, ARGV[5], 'PX', ARGV[4])
        redis.call('PUBLISH', p .. 'signal', 'done:' .. id)
        return j[3] or ''
        """;

    private const string FailScript = """
        local p = ARGV[1]
        local id = ARGV[2]
        local jk = p .. 'job:' .. id
        local j = redis.call('HMGET', jk, 'state', 'worker', 'attempts', 'cls', 'lane', 'score')
        if j[1] ~= 'l' or j[2] ~= ARGV[3] then return 0 end
        redis.call('ZREM', p .. 'leases', id)
        if ARGV[4] == '1' and tonumber(j[3]) < tonumber(ARGV[5]) then
          redis.call('HSET', jk, 'state', 'q', 'worker', '')
          redis.call('ZADD', p .. 'q:' .. j[4] .. ':' .. j[5], j[6], id)
          redis.call('PUBLISH', p .. 'signal', 'jobs')
        else
          redis.call('DEL', jk)
          local why = '1'
          if ARGV[4] ~= '1' then why = 'r' end
          redis.call('SET', p .. 'failed:' .. id, why, 'PX', ARGV[6])
          redis.call('PUBLISH', p .. 'signal', 'fail:' .. id)
        end
        return 1
        """;

    private const string ReleaseScript = """
        local p = ARGV[1]
        local id = ARGV[2]
        local jk = p .. 'job:' .. id
        local j = redis.call('HMGET', jk, 'state', 'worker', 'cls', 'lane', 'score')
        if j[1] ~= 'l' or j[2] ~= ARGV[3] then return 0 end
        redis.call('ZREM', p .. 'leases', id)
        redis.call('HINCRBY', jk, 'attempts', -1)
        redis.call('HSET', jk, 'state', 'q', 'worker', '')
        redis.call('ZADD', p .. 'q:' .. j[3] .. ':' .. j[4], j[5], id)
        redis.call('PUBLISH', p .. 'signal', 'jobs')
        return 1
        """;

    private const string ExtendScript = """
        local p = ARGV[1]
        local id = ARGV[2]
        local j = redis.call('HMGET', p .. 'job:' .. id, 'state', 'worker')
        if j[1] ~= 'l' or j[2] ~= ARGV[3] then return 0 end
        redis.call('ZADD', p .. 'leases', 'XX', tonumber(ARGV[4]), id)
        return 1
        """;

    private const string DemoteScript = """
        local p = ARGV[1]
        local id = ARGV[2]
        local jk = p .. 'job:' .. id
        local j = redis.call('HMGET', jk, 'cls', 'state', 'lane', 'score')
        if j[1] ~= '2' then return 0 end
        redis.call('HSET', jk, 'cls', 1)
        if j[2] == 'q' then
          redis.call('ZREM', p .. 'q:2:' .. j[3], id)
          redis.call('ZADD', p .. 'q:1:' .. j[3], j[4], id)
        end
        return 1
        """;

    private readonly IConnectionMultiplexer _redis;
    private readonly WorkerOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<RedisWorkerJobQueue> _logger;
    private readonly string _prefix;
    private readonly SemaphoreSlim _subscribeLock = new(1, 1);
    private volatile bool _subscribed;

    public RedisWorkerJobQueue(IConnectionMultiplexer redis, IOptions<WorkerOptions> options, TimeProvider time,
                               ILogger<RedisWorkerJobQueue> logger)
    {
        _redis = redis;
        _options = options.Value;
        _time = time;
        _logger = logger;
        _prefix = _options.KeyPrefix;
    }

    public WorkerSignals Signals { get; } = new();

    private IDatabase Db => _redis.GetDatabase();
    private long Now => _time.GetUtcNow().ToUnixTimeMilliseconds();
    private long SoonCutoff(long now) => now - _options.SoonMaxAgeSeconds * 1000L;

    public async Task<EnqueueOutcome> EnqueueAsync(WorkerJobSpec job, WorkerJobClass jobClass, WorkerRequester? requester,
                                                   bool bypassCap = false, long scoreOffsetMs = 0)
    {
        await EnsureSubscribedAsync();
        var now = Now;
        var cap = requester == null || bypassCap ? 0 : WorkerJobScoring.OutstandingCap(requester, _options);
        var handicap = requester == null ? 0 : WorkerJobScoring.HandicapMs(requester.Tier, _options);

        var result = await Db.ScriptEvaluateAsync(EnqueueScript, values:
        [
            _prefix, job.Id, job.Kind, job.Lane, job.PayloadJson, (int)jobClass, now, requester?.Id ?? "",
            handicap, WorkerJobScoring.PenaltyMs(_options), cap, _options.SpamWindowSeconds * 1000L, SoonCutoff(now), scoreOffsetMs, job.Target
        ]);

        return (int)result switch
        {
            0 => EnqueueOutcome.Created,
            1 => EnqueueOutcome.Joined,
            2 => EnqueueOutcome.CapExceeded,
            _ => EnqueueOutcome.RecentlyFailed
        };
    }

    public async Task<IReadOnlyList<LeasedWorkerJob>> LeaseAsync(string workerId, IReadOnlyCollection<string> lanes, int max)
    {
        await EnsureSubscribedAsync();
        if (lanes.Count == 0) return [];

        var now = Now;
        var args = new List<RedisValue>
        {
            _prefix, now, workerId, _options.LeaseSeconds * 1000L, max, _options.MaxAttempts,
            _options.FailedCooldownSeconds * 1000L, SoonCutoff(now),
            WorkerJobScoring.LeaseBatch(WorkerJobClass.Soon, max, _options),
            WorkerJobScoring.LeaseBatch(WorkerJobClass.Bulk, max, _options)
        };
        args.AddRange(lanes.Select(v => (RedisValue)v));

        var result = (RedisResult[])(await Db.ScriptEvaluateAsync(LeaseScript, values: args.ToArray()))!;
        var jobs = new List<LeasedWorkerJob>(result.Length / 3);
        for (var i = 0; i + 2 < result.Length; i += 3)
            jobs.Add(new LeasedWorkerJob((string)result[i]!, (string)result[i + 1]!, (string)result[i + 2]!, _options.LeaseSeconds));
        return jobs;
    }

    public async Task<WorkerJobState> GetStateAsync(string jobId) => ToState(await Db.HashGetAsync(JobKey(jobId), "state"));

    public async Task<IReadOnlyList<WorkerJobState>> GetStatesAsync(IReadOnlyList<string> jobIds)
    {
        if (jobIds.Count == 0) return [];
        var db = Db;
        var states = await Task.WhenAll(jobIds.Select(id => db.HashGetAsync(JobKey(id), "state")));
        return states.Select(ToState).ToList();
    }

    private static WorkerJobState ToState(RedisValue state) =>
        state.IsNull ? WorkerJobState.None : state == "l" ? WorkerJobState.Leased : WorkerJobState.Queued;

    public async Task<bool> WasRejectedAsync(string jobId) => await Db.StringGetAsync(_prefix + "failed:" + jobId) == "r";

    public async Task<bool> IsLeasedToAsync(string jobId, string workerId)
    {
        var values = await Db.HashGetAsync(JobKey(jobId), ["state", "worker"]);
        return values[0] == "l" && values[1] == workerId;
    }

    public async Task<string?> CompleteAsync(string jobId, string workerId, byte[] result)
    {
        var reply = await Db.ScriptEvaluateAsync(CompleteScript, values:
        [
            _prefix, jobId, workerId, _options.ResultParkSeconds * 1000L, result
        ]);
        return reply.IsNull ? null : (string?)reply;
    }

    public async Task<bool> FailAsync(string jobId, string workerId, bool retryable)
    {
        var reply = await Db.ScriptEvaluateAsync(FailScript, values:
        [
            _prefix, jobId, workerId, retryable ? "1" : "0", _options.MaxAttempts, _options.FailedCooldownSeconds * 1000L
        ]);
        return (int)reply == 1;
    }

    public async Task<bool> ReleaseAsync(string jobId, string workerId)
    {
        var reply = await Db.ScriptEvaluateAsync(ReleaseScript, values: [_prefix, jobId, workerId]);
        return (int)reply == 1;
    }

    public async Task<bool> ExtendAsync(string jobId, string workerId, int leaseSeconds)
    {
        var reply = await Db.ScriptEvaluateAsync(ExtendScript, values:
        [
            _prefix, jobId, workerId, Now + leaseSeconds * 1000L
        ]);
        return (int)reply == 1;
    }

    public Task DemoteToSoonAsync(string jobId) =>
        Db.ScriptEvaluateAsync(DemoteScript, values: [_prefix, jobId]);

    public async Task<byte[]?> GetParkedResultAsync(string jobId)
    {
        var value = await Db.StringGetAsync(_prefix + "result:" + jobId);
        return value.IsNull ? null : (byte[])value!;
    }

    public Task<bool> IsParkedAsync(string jobId) => Db.KeyExistsAsync(_prefix + "result:" + jobId);

    public Task<long> GetQueuedCountAsync(string lane, WorkerJobClass jobClass) =>
        Db.SortedSetLengthAsync($"{_prefix}q:{(int)jobClass}:{lane}");

    public async Task RecordPollAsync(IReadOnlyCollection<string> lanes)
    {
        var db = Db;
        var live = TimeSpan.FromSeconds(_options.LiveWindowSeconds);
        await Task.WhenAll(lanes.Select(v => db.StringSetAsync(_prefix + "live:" + v, "1", live)));
    }

    public Task<bool> IsLaneLiveAsync(string lane) => Db.KeyExistsAsync(_prefix + "live:" + lane);

    private string JobKey(string jobId) => _prefix + "job:" + jobId;

    public Task SubscribeAsync() => EnsureSubscribedAsync();

    private async Task EnsureSubscribedAsync()
    {
        if (_subscribed) return;
        await _subscribeLock.WaitAsync();
        try
        {
            if (_subscribed) return;
            await _redis.GetSubscriber().SubscribeAsync(RedisChannel.Literal(_prefix + "signal"), (_, message) => OnSignal(message!));
            _subscribed = true;
        }
        finally
        {
            _subscribeLock.Release();
        }
    }

    private void OnSignal(string message)
    {
        try
        {
            if (message == "jobs") Signals.SignalJobs();
            else if (message.StartsWith("done:", StringComparison.Ordinal)) Signals.SignalOutcome(message[5..], WorkerJobSignal.Done);
            else if (message.StartsWith("fail:", StringComparison.Ordinal)) _ = RelayFailureAsync(message[5..]);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Worker signal handling failed for {Message}", message);
        }
    }

    private async Task RelayFailureAsync(string jobId)
    {
        try
        {
            await Task.Run(() => Signals.SignalFailedAsync(jobId));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Handling the failure of job {JobId} failed", jobId);
        }
    }
}

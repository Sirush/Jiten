using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using Jiten.Api.Helpers;
using Jiten.Api.Telemetry;
using StackExchange.Redis;

namespace Jiten.Api.Services;

/// <summary>Same SSR and trusted-IP checks as the rate-limit policies, which only Program.cs can evaluate.</summary>
public sealed record DeckQuotaExemption(Func<HttpContext, bool> IsExempt);

public sealed class DeckAccessOptions
{
    public const string SectionName = "DeckAccess";

    public bool EnforceRowBudget { get; set; }

    public bool GuestCheck { get; set; } = true;
}

public sealed record DeckAccessRefusal(string Message, TimeSpan RetryAfter)
{
    public bool NeedsGuestCheck { get; init; }
}

public interface IDeckAccessBudget
{
    Task<DeckAccessRefusal?> ChargeDeckAsync(string entry, bool download);

    Task<DeckAccessRefusal?> ChargeKanjiListAsync(int deckId);

    Task<DeckAccessRefusal?> CheckRowsAsync();

    /// <summary><paramref name="entry"/> has to be the one passed to <see cref="ChargeDeckAsync"/> for the same list.</summary>
    Task RecordRowsAsync(int rows, string entry);

    Task GrantGuestPassAsync();
}

public sealed record DeckLimits(int DecksPerDay, int DecksPerWindow, int DownloadsPerDay, int DownloadsPerWindow);

public sealed class DeckAccessBudget(
    IConnectionMultiplexer redis,
    IHttpContextAccessor httpContextAccessor,
    DeckQuotaExemption exemption,
    Microsoft.Extensions.Options.IOptions<DeckAccessOptions> options,
    ILogger<DeckAccessBudget> logger) : IDeckAccessBudget
{
    public static readonly DeckLimits GuestLimits = new(DecksPerDay: 30, DecksPerWindow: 100, DownloadsPerDay: 5, DownloadsPerWindow: 15);
    public static readonly DeckLimits ApiKeyLimits = new(DecksPerDay: 100, DecksPerWindow: 200, DownloadsPerDay: 40, DownloadsPerWindow: 100);
    public static readonly DeckLimits SessionLimits = new(DecksPerDay: 100, DecksPerWindow: 1_000, DownloadsPerDay: 40, DownloadsPerWindow: 100);

    public const int GuestDailyKanjiLists = 50;
    public const int SignedInDailyKanjiLists = 100;

    public const int GuestDecksBeforeCheck = 3;

    public static readonly TimeSpan GuestPassLifetime = TimeSpan.FromHours(24);

    public const int AnonymousDailyRows = 5_000;
    public const int ApiKeyDailyRows = 20_000;
    public const int SessionDailyRows = 60_000;

    public const int ExportRows = 1_000;

    private static readonly TimeSpan DailyKeyLifetime = TimeSpan.FromHours(48);
    public static readonly TimeSpan Window = TimeSpan.FromDays(28);

    private const string ChargeScript = """
        local entry, now, midnight, window = ARGV[1], tonumber(ARGV[2]), tonumber(ARGV[3]), tonumber(ARGV[4])

        local function check(key, perDay, perWindow)
            redis.call('ZREMRANGEBYSCORE', key, '-inf', now - window)
            if redis.call('ZSCORE', key, entry) then return false, 0 end
            local count = redis.call('ZCARD', key)
            if perWindow > 0 and count >= perWindow then
                local blocking = redis.call('ZRANGE', key, count - perWindow, count - perWindow, 'WITHSCORES')
                return true, tonumber(blocking[2]) + window
            end
            if redis.call('ZCOUNT', key, midnight, '+inf') >= perDay then return true, midnight + 86400 end
            return true, 0
        end

        local opens, retryAt = check(KEYS[1], tonumber(ARGV[5]), tonumber(ARGV[6]))
        if retryAt > 0 then return {1, retryAt} end

        local downloads = false
        if ARGV[9] == '1' or tonumber(redis.call('GET', KEYS[3]) or '0') >= tonumber(ARGV[10]) then
            downloads, retryAt = check(KEYS[2], tonumber(ARGV[7]), tonumber(ARGV[8]))
            if retryAt > 0 then return {2, retryAt} end
        end

        local unchecked = tonumber(ARGV[11])
        if opens and unchecked > 0 and redis.call('ZCOUNT', KEYS[1], midnight, '+inf') >= unchecked
            and redis.call('EXISTS', KEYS[4]) == 0 then return {3, 0} end

        if opens then
            redis.call('ZADD', KEYS[1], now, entry)
            redis.call('EXPIRE', KEYS[1], window)
        end
        if downloads then
            redis.call('ZADD', KEYS[2], now, entry)
            redis.call('EXPIRE', KEYS[2], window)
        end
        return {0, 0}
        """;

    private sealed record Caller(string Subject, string Kind, DeckLimits Limits, int DailyRows);

    public static string EntryFor(int deckId) => deckId.ToString(CultureInfo.InvariantCulture);

    public static string EntryFor(IReadOnlyCollection<int> deckIds, string mergedEntry) =>
        deckIds.Count == 1 ? EntryFor(deckIds.First()) : mergedEntry;

    public async Task<DeckAccessRefusal?> ChargeDeckAsync(string entry, bool download)
    {
        if (ResolveCaller() is not { } caller)
            return null;

        Activity.Current?.SetTag("deck.entries", entry);
        var uncheckedDecks = caller.Kind == "ip" && options.Value.GuestCheck ? GuestDecksBeforeCheck : 0;
        return await ChargeAsync(caller, "deck", entry, caller.Limits, download, uncheckedDecks);
    }

    public async Task<DeckAccessRefusal?> ChargeKanjiListAsync(int deckId)
    {
        if (ResolveCaller() is not { } caller)
            return null;

        var perDay = caller.Kind == "ip" ? GuestDailyKanjiLists : SignedInDailyKanjiLists;
        return await ChargeAsync(caller, "kanji", EntryFor(deckId), new DeckLimits(perDay, 0, 0, 0), download: false, uncheckedDecks: 0);
    }

    private async Task<DeckAccessRefusal?> ChargeAsync(Caller caller, string list, string entry, DeckLimits limits, bool download, int uncheckedDecks)
    {
        var now = DateTimeOffset.UtcNow;
        long outcome, retryAt;
        try
        {
            RedisKey[] keys = [$"{list}opens:{caller.Subject}", $"{list}downloads:{caller.Subject}", RowsKey(caller, list, entry), GuestPassKey(caller)];
            RedisValue[] arguments =
            [
                entry, now.ToUnixTimeSeconds(), new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).ToUnixTimeSeconds(), (long)Window.TotalSeconds,
                limits.DecksPerDay, limits.DecksPerWindow, limits.DownloadsPerDay, limits.DownloadsPerWindow,
                download ? 1 : 0, ExportRows, uncheckedDecks
            ];
            var result = (RedisValue[])(await redis.GetDatabase().ScriptEvaluateAsync(ChargeScript, keys, arguments))!;
            outcome = (long)result[0];
            retryAt = result.Length > 1 ? (long)result[1] : 0;
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Deck quota check skipped");
            return null;
        }

        if (outcome == 0)
            return null;

        if (outcome == 3)
        {
            Activity.Current?.SetTag("deck.guest_check", "required");
            CountRejection("guest-check", caller);
            return new DeckAccessRefusal("Human check required. Complete it on jiten.moe, sign in, or send an API key.",
                                         TimeSpan.Zero) { NeedsGuestCheck = true };
        }

        var wait = DateTimeOffset.FromUnixTimeSeconds(retryAt) - now;
        CountRejection(outcome == 2 ? "download-quota" : $"{list}-quota", caller);
        return new DeckAccessRefusal(LimitMessage(download ? "download" : "deck", caller, retryAt, wait), wait);
    }

    private static string LimitMessage(string subject, Caller caller, long retryAt, TimeSpan wait)
    {
        var until = wait <= TimeSpan.FromDays(1)
            ? "again tomorrow"
            : string.Create(CultureInfo.InvariantCulture, $"again on {DateTimeOffset.FromUnixTimeSeconds(retryAt).AddDays(1):MMMM d}");
        return caller.Kind == "ip"
            ? $"Guest {subject} limit reached. Log in for a higher limit, or try {until}."
            : $"{char.ToUpperInvariant(subject[0])}{subject[1..]} limit reached. Try {until}.";
    }

    public async Task<DeckAccessRefusal?> CheckRowsAsync()
    {
        if (ResolveCaller() is not { } caller)
            return null;

        var now = DateTime.UtcNow;
        long served;
        try
        {
            var value = await redis.GetDatabase().StringGetAsync(DailyRowsKey(caller, now));
            served = value.HasValue ? (long)value : 0;
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Deck row budget check skipped");
            return null;
        }

        if (served < caller.DailyRows)
            return null;

        Activity.Current?.SetTag("deck.rows.over", true);
        if (!options.Value.EnforceRowBudget)
            return null;

        CountRejection("deck-rows", caller);
        return new DeckAccessRefusal(caller.Kind == "ip"
                                         ? string.Create(CultureInfo.InvariantCulture, $"Daily limit of {caller.DailyRows:N0} list words reached. Sign in to raise it, or try again after midnight UTC.")
                                         : string.Create(CultureInfo.InvariantCulture, $"Daily limit of {caller.DailyRows:N0} list words reached. Try again after midnight UTC."),
                                     UntilMidnight(now));
    }

    public async Task RecordRowsAsync(int rows, string entry)
    {
        if (rows <= 0 || ResolveCaller() is not { } caller)
            return;

        Activity.Current?.SetTag("deck.rows", rows);
        try
        {
            var db = redis.GetDatabase();
            var dayRows = await AddAsync(db, DailyRowsKey(caller, DateTime.UtcNow), rows, DailyKeyLifetime);
            Activity.Current?.SetTag("deck.rows.day", dayRows);

            var deckRows = await AddAsync(db, RowsKey(caller, "deck", entry), rows, Window);
            if (deckRows >= ExportRows && deckRows - rows < ExportRows)
                Activity.Current?.SetTag("deck.export", "paged");
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Deck rows not counted");
        }
    }

    public async Task GrantGuestPassAsync()
    {
        if (ResolveCaller() is not { Kind: "ip" } caller)
            return;

        Activity.Current?.SetTag("deck.guest_check", "passed");
        try
        {
            await redis.GetDatabase().StringSetAsync(GuestPassKey(caller), 1, GuestPassLifetime);
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Guest pass not saved");
        }
    }

    /// <summary>The expiry is set on the first write only, so the window has a fixed end.</summary>
    private static async Task<long> AddAsync(IDatabase db, RedisKey key, int rows, TimeSpan lifetime)
    {
        var total = await db.StringIncrementAsync(key, rows);
        if (total == rows)
            await db.KeyExpireAsync(key, lifetime);
        return total;
    }

    private Caller? ResolveCaller()
    {
        if (httpContextAccessor.HttpContext is not { } http)
            return null;
        if (http.User.FindFirst("rate_limit_tier")?.Value is "Researcher" or "Unlimited" || exemption.IsExempt(http))
            return null;

        if (http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value is not { } userId)
            return new Caller($"ip:{VisitorKeyHelper.For(http)}", "ip", GuestLimits, AnonymousDailyRows);

        return http.User.HasClaim("auth_scheme", "ApiKey")
            ? new Caller($"user:{userId}", "key", ApiKeyLimits, ApiKeyDailyRows)
            : new Caller($"user:{userId}", "user", SessionLimits, SessionDailyRows);
    }

    private static RedisKey RowsKey(Caller caller, string list, string entry) => $"{list}rows:{caller.Subject}:{entry}";

    private static string DailyRowsKey(Caller caller, DateTime now) => $"deckrowsday:{now:yyyyMMdd}:{caller.Kind}:{caller.Subject}";

    private static RedisKey GuestPassKey(Caller caller) => $"deckpass:{caller.Subject}";

    private static void CountRejection(string policy, Caller caller) =>
        RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", policy),
                                        new KeyValuePair<string, object?>("partition", caller.Kind));

    private static TimeSpan UntilMidnight(DateTime now) => now.Date.AddDays(1) - now;
}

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
    Task<DeckAccessRefusal?> ChargeDecksAsync(IReadOnlyCollection<string> entries);

    Task<DeckAccessRefusal?> ChargeKanjiListAsync(int deckId);

    Task<DeckAccessRefusal?> CheckRowsAsync();

    /// <summary><paramref name="exportDeckId"/> is the deck whose word list the rows belong to, null for merged lists.</summary>
    Task RecordRowsAsync(int rows, int? exportDeckId = null);

    Task GrantGuestPassAsync();
}

public sealed class DeckAccessBudget(
    IConnectionMultiplexer redis,
    IHttpContextAccessor httpContextAccessor,
    DeckQuotaExemption exemption,
    Microsoft.Extensions.Options.IOptions<DeckAccessOptions> options,
    ILogger<DeckAccessBudget> logger) : IDeckAccessBudget
{
    public const int AnonymousDailyDecks = 50;
    public const int SignedInDailyDecks = 100;

    public const int GuestDecksBeforeCheck = 3;

    public static readonly TimeSpan GuestPassLifetime = TimeSpan.FromHours(24);

    public const int AnonymousDailyRows = 5_000;
    public const int ApiKeyDailyRows = 20_000;
    public const int SessionDailyRows = 60_000;

    public const int ExportRows = 1_000;

    private static readonly TimeSpan DailyKeyLifetime = TimeSpan.FromHours(48);
    private static readonly TimeSpan ExportWindow = TimeSpan.FromDays(28);

    private const string CountDecksScript = """
        local added = 0
        for i = 4, #ARGV do
            if redis.call('SISMEMBER', KEYS[1], ARGV[i]) == 0 then added = added + 1 end
        end
        if added == 0 then return 0 end
        local total = redis.call('SCARD', KEYS[1]) + added
        if total > tonumber(ARGV[1]) then return 1 end
        local unchecked = tonumber(ARGV[3])
        if unchecked > 0 and total > unchecked and redis.call('EXISTS', KEYS[2]) == 0 then return 2 end
        for i = 4, #ARGV do redis.call('SADD', KEYS[1], ARGV[i]) end
        redis.call('EXPIRE', KEYS[1], ARGV[2])
        return 0
        """;

    private sealed record Caller(string Subject, string Kind, int DailyDecks, int DailyRows);

    public static IReadOnlyCollection<string> EntriesFor(IReadOnlyCollection<int> deckIds, string mergedEntry) =>
        deckIds.Count == 1 ? [deckIds.First().ToString(CultureInfo.InvariantCulture)] : [mergedEntry];

    public async Task<DeckAccessRefusal?> ChargeDecksAsync(IReadOnlyCollection<string> entries)
    {
        if (entries.Count == 0 || ResolveCaller() is not { } caller)
            return null;

        Activity.Current?.SetTag("deck.entries", string.Join(',', entries));
        var uncheckedDecks = caller.Kind == "ip" && options.Value.GuestCheck ? GuestDecksBeforeCheck : 0;
        return await ChargeAsync(caller, "deckquota", entries, uncheckedDecks);
    }

    public async Task<DeckAccessRefusal?> ChargeKanjiListAsync(int deckId) =>
        ResolveCaller() is { } caller
            ? await ChargeAsync(caller, "kanjiquota", [deckId.ToString(CultureInfo.InvariantCulture)], uncheckedDecks: 0)
            : null;

    private async Task<DeckAccessRefusal?> ChargeAsync(Caller caller, string quota, IReadOnlyCollection<string> entries, int uncheckedDecks)
    {
        var now = DateTime.UtcNow;
        int result;
        try
        {
            RedisValue[] arguments = [caller.DailyDecks, (long)DailyKeyLifetime.TotalSeconds, uncheckedDecks, .. entries.Distinct().Select(e => (RedisValue)e)];
            result = (int)await redis.GetDatabase().ScriptEvaluateAsync(CountDecksScript, [$"{quota}:{now:yyyyMMdd}:{caller.Subject}", GuestPassKey(caller)], arguments);
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Deck quota check skipped");
            return null;
        }

        if (result == 0)
            return null;

        if (result == 2)
        {
            Activity.Current?.SetTag("deck.guest_check", "required");
            CountRejection("guest-check", caller);
            return new DeckAccessRefusal("Human check required. Complete it on jiten.moe, sign in, or send an API key.",
                                         TimeSpan.Zero) { NeedsGuestCheck = true };
        }

        CountRejection(quota == "deckquota" ? "deck-quota" : "kanji-quota", caller);
        return new DeckAccessRefusal(caller.Kind == "ip"
                                         ? $"You've reached today's limit of {AnonymousDailyDecks} decks. Sign in to raise it to {SignedInDailyDecks}, or try again after midnight UTC."
                                         : $"You've reached today's limit of {SignedInDailyDecks} decks. Try again after midnight UTC.",
                                     UntilMidnight(now));
    }

    public async Task<DeckAccessRefusal?> CheckRowsAsync()
    {
        if (ResolveCaller() is not { } caller)
            return null;

        var now = DateTime.UtcNow;
        long served;
        try
        {
            var value = await redis.GetDatabase().StringGetAsync(RowsKey(caller, now));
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

    public async Task RecordRowsAsync(int rows, int? exportDeckId = null)
    {
        if (rows <= 0 || ResolveCaller() is not { } caller)
            return;

        Activity.Current?.SetTag("deck.rows", rows);
        try
        {
            var db = redis.GetDatabase();
            var dayRows = await AddAsync(db, RowsKey(caller, DateTime.UtcNow), rows, DailyKeyLifetime);
            Activity.Current?.SetTag("deck.rows.day", dayRows);

            if (exportDeckId is not { } deckId)
                return;

            var deckRows = await AddAsync(db, $"deckrows:{caller.Subject}:{deckId}", rows, ExportWindow);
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
            return new Caller($"ip:{VisitorKeyHelper.For(http)}", "ip", AnonymousDailyDecks, AnonymousDailyRows);

        return http.User.HasClaim("auth_scheme", "ApiKey")
            ? new Caller($"user:{userId}", "key", SignedInDailyDecks, ApiKeyDailyRows)
            : new Caller($"user:{userId}", "user", SignedInDailyDecks, SessionDailyRows);
    }

    private static string RowsKey(Caller caller, DateTime now) => $"deckrowsday:{now:yyyyMMdd}:{caller.Kind}:{caller.Subject}";

    private static RedisKey GuestPassKey(Caller caller) => $"deckpass:{caller.Subject}";

    private static void CountRejection(string policy, Caller caller) =>
        RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", policy),
                                        new KeyValuePair<string, object?>("partition", caller.Kind));

    private static TimeSpan UntilMidnight(DateTime now) => now.Date.AddDays(1) - now;
}

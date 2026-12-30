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

    /// <summary>When off, a caller past the row budget is still served and the request's trace is tagged instead.</summary>
    public bool EnforceRowBudget { get; set; }
}

public sealed record DeckAccessRefusal(string Message, TimeSpan RetryAfter);

public interface IDeckAccessBudget
{
    /// <summary>Counts the entries against the caller's daily distinct-deck quota; a refused call counts none of them.</summary>
    Task<DeckAccessRefusal?> ChargeDecksAsync(IReadOnlyCollection<string> entries);

    Task<DeckAccessRefusal?> CheckRowsAsync();

    /// <summary><paramref name="exportDeckId"/> is the deck whose word list the rows belong to, null for merged lists and kanji.</summary>
    Task RecordRowsAsync(int rows, int? exportDeckId = null);
}

/// <summary>Daily limits on the deck lists one caller can read, kept in Redis per account or IP and reset at midnight UTC.</summary>
public sealed class DeckAccessBudget(
    IConnectionMultiplexer redis,
    IHttpContextAccessor httpContextAccessor,
    DeckQuotaExemption exemption,
    Microsoft.Extensions.Options.IOptions<DeckAccessOptions> options,
    ILogger<DeckAccessBudget> logger) : IDeckAccessBudget
{
    public const int AnonymousDailyDecks = 50;
    public const int SignedInDailyDecks = 100;

    public const int AnonymousDailyRows = 5_000;
    public const int ApiKeyDailyRows = 20_000;
    public const int SessionDailyRows = 60_000;

    /// <summary>Rows of one deck after which reading it page by page counts as exporting it.</summary>
    public const int ExportRows = 1_000;

    /// <summary>A merged list of up to this many decks counts each of them; a larger one counts once, since single decks can't be told apart in it.</summary>
    public const int MaxDecksChargedIndividually = 5;

    private static readonly TimeSpan DailyKeyLifetime = TimeSpan.FromHours(48);
    private static readonly TimeSpan ExportWindow = TimeSpan.FromDays(28);

    private const string CountDecksScript = """
        local added = 0
        for i = 3, #ARGV do
            if redis.call('SISMEMBER', KEYS[1], ARGV[i]) == 0 then added = added + 1 end
        end
        if added == 0 then return 0 end
        if redis.call('SCARD', KEYS[1]) + added > tonumber(ARGV[1]) then return 1 end
        for i = 3, #ARGV do redis.call('SADD', KEYS[1], ARGV[i]) end
        redis.call('EXPIRE', KEYS[1], ARGV[2])
        return 0
        """;

    private sealed record Caller(string Subject, string Kind, int DailyDecks, int DailyRows);

    public static IReadOnlyCollection<string> EntriesFor(IReadOnlyCollection<int> deckIds, string mergedEntry) =>
        deckIds.Count <= MaxDecksChargedIndividually ? deckIds.Select(id => id.ToString()).ToList() : [mergedEntry];

    public async Task<DeckAccessRefusal?> ChargeDecksAsync(IReadOnlyCollection<string> entries)
    {
        if (entries.Count == 0 || ResolveCaller() is not { } caller)
            return null;

        Activity.Current?.SetTag("deck.entries", string.Join(',', entries));
        var now = DateTime.UtcNow;
        try
        {
            RedisValue[] arguments = [caller.DailyDecks, (long)DailyKeyLifetime.TotalSeconds, .. entries.Distinct().Select(e => (RedisValue)e)];
            var result = await redis.GetDatabase().ScriptEvaluateAsync(CountDecksScript, [$"deckquota:{now:yyyyMMdd}:{caller.Subject}"], arguments);
            if ((int)result != 1)
                return null;
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Deck quota check skipped");
            return null;
        }

        CountRejection("deck-quota", caller);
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

    /// <summary>A key and the site count separately, so a tool that uses up its budget leaves the owner's own browsing alone.</summary>
    private static string RowsKey(Caller caller, DateTime now) => $"deckrowsday:{now:yyyyMMdd}:{caller.Kind}:{caller.Subject}";

    private static void CountRejection(string policy, Caller caller) =>
        RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", policy),
                                        new KeyValuePair<string, object?>("partition", caller.Kind));

    private static TimeSpan UntilMidnight(DateTime now) => now.Date.AddDays(1) - now;
}

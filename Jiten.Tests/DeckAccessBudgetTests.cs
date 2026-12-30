using System.Diagnostics;
using System.Security.Claims;
using FluentAssertions;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Moq;
using StackExchange.Redis;

namespace Jiten.Tests;

public class DeckAccessBudgetTests
{
    private readonly IConnectionMultiplexer _redis = InMemoryRedis.Create();

    private DeckAccessBudget Budget(ClaimsPrincipal? user = null, bool enforce = true, IConnectionMultiplexer? redis = null, bool exempt = false, bool guestCheck = true)
    {
        var http = new DefaultHttpContext { User = user ?? new ClaimsPrincipal(new ClaimsIdentity()) };
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("203.0.113.7");
        return new DeckAccessBudget(redis ?? _redis, new HttpContextAccessor { HttpContext = http }, new DeckQuotaExemption(_ => exempt),
                                    Options.Create(new DeckAccessOptions { EnforceRowBudget = enforce, GuestCheck = guestCheck }), NullLogger<DeckAccessBudget>.Instance);
    }

    private static ClaimsPrincipal User(string id = "u1", bool apiKey = false, string? tier = null)
    {
        List<Claim> claims = [new(ClaimTypes.NameIdentifier, id)];
        if (apiKey) claims.Add(new Claim("auth_scheme", "ApiKey"));
        if (tier != null) claims.Add(new Claim("rate_limit_tier", tier));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    [Theory]
    [InlineData("guest", DeckAccessBudget.AnonymousDailyRows)]
    [InlineData("key", DeckAccessBudget.ApiKeyDailyRows)]
    [InlineData("session", DeckAccessBudget.SessionDailyRows)]
    public async Task EachKindOfCaller_IsRefusedAtItsOwnLimit(string kind, int limit)
    {
        var budget = Budget(kind switch { "guest" => null, "key" => User(apiKey: true), _ => User() });

        await budget.RecordRowsAsync(limit - 1, "1");
        (await budget.CheckRowsAsync()).Should().BeNull();

        await budget.RecordRowsAsync(1, "1");
        var refusal = await budget.CheckRowsAsync();
        refusal!.Message.Should().Contain(limit.ToString("N0", System.Globalization.CultureInfo.InvariantCulture));
        refusal.RetryAfter.Should().BeGreaterThan(TimeSpan.Zero).And.BeLessThanOrEqualTo(TimeSpan.FromDays(1));
    }

    [Fact]
    public async Task AnApiKeyThatUsesUpItsRows_LeavesTheOwnersSessionAlone()
    {
        await Budget(User(apiKey: true)).RecordRowsAsync(DeckAccessBudget.ApiKeyDailyRows, "1");

        (await Budget(User(apiKey: true)).CheckRowsAsync()).Should().NotBeNull();
        (await Budget(User()).CheckRowsAsync()).Should().BeNull();
        (await Budget(User("u2", apiKey: true)).CheckRowsAsync()).Should().BeNull();
    }

    [Fact]
    public async Task WithoutEnforcement_TheCallerIsServedAndTheTraceTagged()
    {
        await Budget().RecordRowsAsync(DeckAccessBudget.AnonymousDailyRows, "1");
        using var activity = new Activity("request").Start();

        (await Budget(enforce: false).CheckRowsAsync()).Should().BeNull();

        activity.GetTagItem("deck.rows.over").Should().Be(true);
    }

    [Theory]
    [InlineData("Researcher")]
    [InlineData("Unlimited")]
    public async Task ApprovedTiers_AreNotCounted(string tier)
    {
        var budget = Budget(User(tier: tier));

        await budget.RecordRowsAsync(1_000_000, "1");

        (await budget.CheckRowsAsync()).Should().BeNull();
    }

    [Fact]
    public async Task PagingThroughADeck_IsMarkedAsAnExportOnce()
    {
        var budget = Budget(User());
        var marks = new List<object?>();
        for (var page = 0; page < 12; page++)
        {
            using var activity = new Activity("request").Start();
            await budget.RecordRowsAsync(100, "42");
            marks.Add(activity.GetTagItem("deck.export"));
        }

        marks.Select((mark, page) => (mark, page)).Where(m => m.mark != null).Should().Equal(("paged", 9));
    }

    [Fact]
    public async Task ReadingTheFirstPageOfManyDecks_IsNotAnExport()
    {
        var budget = Budget(User());
        using var activity = new Activity("request").Start();

        for (var deck = 1; deck <= 20; deck++)
            await budget.RecordRowsAsync(100, DeckAccessBudget.EntryFor(deck));

        activity.GetTagItem("deck.export").Should().BeNull();
    }

    [Fact]
    public async Task RedisOutage_ServesTheRequest()
    {
        var db = new Mock<IDatabase>();
        var down = new RedisConnectionException(ConnectionFailureType.SocketFailure, "down");
        db.Setup(d => d.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>())).ThrowsAsync(down);
        db.Setup(d => d.StringIncrementAsync(It.IsAny<RedisKey>(), It.IsAny<long>(), It.IsAny<CommandFlags>())).ThrowsAsync(down);
        db.Setup(d => d.ScriptEvaluateAsync(It.IsAny<string>(), It.IsAny<RedisKey[]>(), It.IsAny<RedisValue[]>(), It.IsAny<CommandFlags>())).ThrowsAsync(down);
        var mux = new Mock<IConnectionMultiplexer>();
        mux.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(db.Object);
        var budget = Budget(redis: mux.Object);

        (await budget.CheckRowsAsync()).Should().BeNull();
        (await budget.ChargeDeckAsync("1", download: true)).Should().BeNull();
        await budget.Invoking(b => b.RecordRowsAsync(10, "1")).Should().NotThrowAsync();
    }

    [Theory]
    [InlineData("guest", true, DeckAccessBudget.GuestDecksBeforeCheck)]
    [InlineData("guest", false, 0)]
    [InlineData("session", true, 0)]
    [InlineData("key", true, 0)]
    public async Task OnlyGuests_AreHeldToTheFreeDecks_AndOnlyWhileTheCheckIsOn(string kind, bool guestCheck, int expected)
    {
        var budget = Budget(kind switch { "guest" => null, "key" => User(apiKey: true), _ => User() }, guestCheck: guestCheck);

        await budget.ChargeDeckAsync("1", download: false);

        Mock.Get(_redis.GetDatabase()).Verify(db => db.ScriptEvaluateAsync(It.IsAny<string>(), It.IsAny<RedisKey[]>(),
                                                                          It.Is<RedisValue[]>(a => a[10] == expected), It.IsAny<CommandFlags>()));
    }

    [Theory]
    [InlineData("guest", 1, 3600, false, "Guest deck limit reached. Log in for a higher limit, or try again tomorrow.")]
    [InlineData("guest", 2, 864_000, true, "Guest download limit reached. Log in for a higher limit, or try again on ")]
    [InlineData("session", 1, 864_000, false, "Deck limit reached. Try again on ")]
    [InlineData("key", 2, 3600, true, "Download limit reached. Try again tomorrow.")]
    [InlineData("session", 2, 864_000, false, "Deck limit reached. Try again on ")]
    public async Task ARefusal_SaysWhenToComeBack(string kind, int outcome, int seconds, bool download, string message)
    {
        var retryAt = DateTimeOffset.UtcNow.AddSeconds(seconds).ToUnixTimeSeconds();
        Mock.Get(_redis.GetDatabase()).Setup(db => db.ScriptEvaluateAsync(It.IsAny<string>(), It.IsAny<RedisKey[]>(), It.IsAny<RedisValue[]>(), It.IsAny<CommandFlags>()))
            .ReturnsAsync(RedisResult.Create(new RedisValue[] { outcome, retryAt }));

        var refusal = await Budget(kind switch { "guest" => null, "key" => User(apiKey: true), _ => User() }).ChargeDeckAsync("1", download);

        refusal!.Message.Should().StartWith(message);
        refusal.NeedsGuestCheck.Should().BeFalse();
        refusal.RetryAfter.Should().BeCloseTo(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(null, "anything.example", true)]
    [InlineData("jiten.moe", "jiten.moe", true)]
    [InlineData("jiten.moe, localhost", "beta.jiten.moe", true)]
    [InlineData("jiten.moe", "notjiten.moe", false)]
    [InlineData("jiten.moe", null, false)]
    public void ACaptchaSolvedOnAnotherSite_IsRefused(string? allowed, string? hostname, bool accepted) =>
        RecaptchaValidator.IsAllowedHostname(allowed, hostname).Should().Be(accepted);

    [Fact]
    public void AMergedList_CountsAsOneDeck()
    {
        DeckAccessBudget.EntryFor([7], "group:1:9").Should().Be("7");
        DeckAccessBudget.EntryFor([1, 2], "group:1:9").Should().Be("group:1:9");
    }

    private static IActionResult? Authorise(Action<HttpRequest> credential, Exception? failure, bool authenticated = false)
    {
        var http = new DefaultHttpContext { User = authenticated ? User() : new ClaimsPrincipal(new ClaimsIdentity()) };
        credential(http.Request);
        if (failure != null)
            http.Features.Set<IAuthenticateResultFeature>(new AuthFeature { AuthenticateResult = AuthenticateResult.Fail(failure) });
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);
        new RejectInvalidCredentialsAttribute().OnAuthorization(context);
        return context.Result;
    }

    private sealed class AuthFeature : IAuthenticateResultFeature
    {
        public AuthenticateResult? AuthenticateResult { get; set; }
    }

    [Fact]
    public void InvalidCredentials_AreRefused_WhileGuestsAndEndedSessionsPass()
    {
        Authorise(r => r.Headers["X-Api-Key"] = "ak_fake", new Exception("Invalid API key")).Should().BeOfType<ChallengeResult>();
        Authorise(r => r.Headers["X-Api-Key"] = " ", null).Should().BeOfType<ChallengeResult>();
        Authorise(r => r.Headers.Authorization = "Bearer junk", new SecurityTokenMalformedException()).Should().BeOfType<ChallengeResult>();
        Authorise(r => r.Headers.Authorization = "Basic eA==", null).Should().BeOfType<ChallengeResult>();

        Authorise(_ => { }, null).Should().BeNull();
        Authorise(r => r.Headers.Authorization = "Bearer old", new SecurityTokenExpiredException()).Should().BeNull();
        Authorise(r => r.Headers["X-Api-Key"] = "ak_real", null, authenticated: true).Should().BeNull();
    }
}

using FluentAssertions;
using Jiten.Api.Jobs;
using Jiten.Api.Services;
using Jiten.Api.Services.Stripe;
using Jiten.Core;
using Jiten.Core.Data.Authentication;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Jiten.Tests;

public class StripeReconcileJobTests : IDisposable
{
    private const string UserId = "user-1";
    private const string CustomerId = "cus_1";
    private const string SubscriptionId = "sub_1";

    private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(1);

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<UserDbContext> _dbOptions;
    private readonly StubStripeGateway _gateway = new();
    private readonly RecordingBillingAlertService _alerts = new();
    private readonly StripeReconcileJob _job;

    public StripeReconcileJobTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _dbOptions = new DbContextOptionsBuilder<UserDbContext>().UseSqlite(_connection).Options;

        using (var context = new UserDbContext(_dbOptions))
        {
            context.Database.EnsureCreated();
            context.Users.Add(new User
            {
                Id = UserId,
                UserName = "tester",
                Email = "tester@example.com",
                StripeCustomerId = CustomerId,
                StripeSubscriptionId = SubscriptionId,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            context.SaveChanges();
        }

        var factory = new ContextFactory(_dbOptions);
        var jitenPlus = new JitenPlusService(new UserDbContext(_dbOptions), new MemoryCache(new MemoryCacheOptions()));
        var stripeOptions = Options.Create(new StripeOptions { MonthlyPriceId = "price_monthly", YearlyPriceId = "price_yearly" });

        _job = new StripeReconcileJob(factory, _gateway, jitenPlus, _alerts, stripeOptions, NullLogger<StripeReconcileJob>.Instance);
    }

    public void Dispose() => _connection.Dispose();

    private sealed class ContextFactory(DbContextOptions<UserDbContext> options) : IDbContextFactory<UserDbContext>
    {
        public UserDbContext CreateDbContext() => new(options);
    }

    private User Reload()
    {
        using var context = new UserDbContext(_dbOptions);
        return context.Users.AsNoTracking().First(u => u.Id == UserId);
    }

    private async Task SetUser(Action<User> mutate)
    {
        await using var context = new UserDbContext(_dbOptions);
        mutate(context.Users.First(u => u.Id == UserId));
        await context.SaveChangesAsync();
    }

    private static StripeSubscriptionSnapshot Subscription(string status, DateTime periodEnd, DateTime? endedAt = null) =>
        new(SubscriptionId, CustomerId, status, "price_yearly", periodEnd, false, endedAt);

    [Fact]
    public async Task LifetimeUser_WithLiveSubscription_GetsItCancelled()
    {
        var periodEnd = DateTime.UtcNow.AddDays(300);
        var endedAt = DateTime.UtcNow;
        await SetUser(u =>
        {
            u.IsLifetime = true;
            u.StripeSubscriptionActive = true;
            u.SubscriptionPeriodEnd = periodEnd;
        });
        _gateway.ListSubscriptionsFor = _ => _gateway.ImmediatelyCanceledSubscriptions.Contains(SubscriptionId)
            ? [Subscription("canceled", periodEnd, endedAt)]
            : [Subscription("active", periodEnd)];

        await _job.Reconcile();

        _gateway.ImmediatelyCanceledSubscriptions.Should().ContainSingle().Which.Should().Be(SubscriptionId);
        var user = Reload();
        user.StripeSubscriptionActive.Should().BeFalse();
        user.SubscriptionPeriodEnd.Should().BeCloseTo(endedAt, Tolerance);
        _alerts.Raised.Should().ContainSingle(a => a.Key == "reconcile-drift");
    }

    [Fact]
    public async Task NonLifetimeUser_WithLiveSubscription_KeepsIt()
    {
        var periodEnd = DateTime.UtcNow.AddDays(300);
        await SetUser(u =>
        {
            u.StripeSubscriptionActive = true;
            u.SubscriptionPeriodEnd = periodEnd;
            u.SubscriptionPlan = Jiten.Core.Data.Billing.SubscriptionPlan.Yearly;
        });
        _gateway.ListSubscriptionsFor = _ => [Subscription("active", periodEnd)];

        await _job.Reconcile();

        _gateway.ImmediatelyCanceledSubscriptions.Should().BeEmpty();
        Reload().StripeSubscriptionActive.Should().BeTrue();
    }

    [Fact]
    public async Task SubscriptionEndedEarly_KeepsPeriodEndAtWhenItEnded()
    {
        var endedAt = DateTime.UtcNow.AddDays(-1);
        await SetUser(u =>
        {
            u.SubscriptionPeriodEnd = endedAt;
            u.SubscriptionPlan = Jiten.Core.Data.Billing.SubscriptionPlan.Yearly;
        });
        _gateway.ListSubscriptionsFor = _ => [Subscription("canceled", DateTime.UtcNow.AddDays(300), endedAt)];

        await _job.Reconcile();

        Reload().SubscriptionPeriodEnd.Should().BeCloseTo(endedAt, Tolerance);
    }

    [Fact]
    public async Task SubscriptionEndedEarly_WithStaleOriginalPeriodEnd_IsPulledBackToWhenItEnded()
    {
        var originalPeriodEnd = DateTime.UtcNow.AddDays(300);
        var endedAt = DateTime.UtcNow.AddDays(-1);
        await SetUser(u => u.SubscriptionPeriodEnd = originalPeriodEnd);
        _gateway.ListSubscriptionsFor = _ => [Subscription("canceled", originalPeriodEnd, endedAt)];

        await _job.Reconcile();

        Reload().SubscriptionPeriodEnd.Should().BeCloseTo(endedAt, Tolerance);
    }

    [Fact]
    public async Task SubscriptionEndedAtPeriodEnd_KeepsThePeriodEnd()
    {
        var periodEnd = DateTime.UtcNow.AddDays(-2);
        await SetUser(u => u.SubscriptionPeriodEnd = periodEnd.AddDays(-30));
        _gateway.ListSubscriptionsFor = _ => [Subscription("canceled", periodEnd, periodEnd.AddMinutes(5))];

        await _job.Reconcile();

        Reload().SubscriptionPeriodEnd.Should().BeCloseTo(periodEnd, Tolerance);
    }
}

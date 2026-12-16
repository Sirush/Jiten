using FluentAssertions;
using Jiten.Core.Data.Billing;
using Jiten.Core.Services;
using Xunit;

namespace Jiten.Tests;

public class JitenPlusTierResolverTests
{
    private static readonly DateTime Now = new(2026, 7, 14, 12, 0, 0, DateTimeKind.Utc);

    private static JitenPlusTierResolver.PromoCreditSnapshot Credit(int remainingDays, bool grantsFull) =>
        new(remainingDays, grantsFull);

    private static JitenPlusTierResolver.Input Input(
        bool subscriptionActive = false,
        DateTime? periodEnd = null,
        bool isLifetime = false,
        bool adminOverride = false,
        params JitenPlusTierResolver.PromoCreditSnapshot[] credits) =>
        new(subscriptionActive, periodEnd, isLifetime, adminOverride, credits);

    private static JitenPlusTier Resolve(JitenPlusTierResolver.Input input) =>
        JitenPlusTierResolver.Resolve(input, Now);

    // --- Direct entitlements ---

    [Theory]
    [InlineData(false, false, false, JitenPlusTier.None)]
    [InlineData(true, false, false, JitenPlusTier.Full)]
    [InlineData(false, true, false, JitenPlusTier.Full)]
    [InlineData(false, false, true, JitenPlusTier.Full)]
    public void DirectEntitlements_ResolveExpectedTier(
        bool subscriptionActive, bool isLifetime, bool adminOverride, JitenPlusTier expected)
    {
        Resolve(Input(subscriptionActive: subscriptionActive, isLifetime: isLifetime, adminOverride: adminOverride))
            .Should().Be(expected);
    }

    // --- Grace window boundary on the subscription period end ---

    [Theory]
    [InlineData(-3 * 86400 + 1, JitenPlusTier.Full)] // now < periodEnd + 3d, by one second
    [InlineData(-3 * 86400, JitenPlusTier.None)]     // now == periodEnd + 3d exactly → expired
    public void InactiveFlag_GraceWindowBoundary_ResolvesExpectedTier(int periodEndOffsetSeconds, JitenPlusTier expected)
    {
        Resolve(Input(subscriptionActive: false, periodEnd: Now.AddSeconds(periodEndOffsetSeconds)))
            .Should().Be(expected);
    }

    // --- Promo credits (single & mixed) ---

    [Theory]
    [InlineData(5, true, JitenPlusTier.Full)]
    [InlineData(6, false, JitenPlusTier.Trial)]
    [InlineData(0, true, JitenPlusTier.None)]
    [InlineData(0, false, JitenPlusTier.None)]
    public void SingleCredit_ResolvesExpectedTier(int remainingDays, bool grantsFull, JitenPlusTier expected)
    {
        Resolve(Input(credits: Credit(remainingDays, grantsFull))).Should().Be(expected);
    }

    [Theory]
    [InlineData(3, false, 1, true, JitenPlusTier.Full)]  // Full credit alongside Trial keeps user Full
    [InlineData(0, true, 4, false, JitenPlusTier.Trial)] // Full credit exhausted; Trial remains
    public void MixedCredits_ResolveExpectedTier(
        int daysA, bool fullA, int daysB, bool fullB, JitenPlusTier expected)
    {
        Resolve(Input(credits: new[] { Credit(daysA, fullA), Credit(daysB, fullB) })).Should().Be(expected);
    }

    // --- Combinations: a Full source always wins over trial credits ---

    [Theory]
    [InlineData(true, null, JitenPlusTier.Full)]   // Active subscription overrides trial credit
    [InlineData(false, -1, JitenPlusTier.Full)]    // In-grace subscription outranks trial credit
    [InlineData(false, -10, JitenPlusTier.Trial)]  // Expired past grace falls back to trial credit
    public void SubscriptionAndTrialCredit_ResolvesExpectedTier(
        bool subscriptionActive, int? periodEndOffsetDays, JitenPlusTier expected)
    {
        var periodEnd = periodEndOffsetDays.HasValue ? Now.AddDays(periodEndOffsetDays.Value) : (DateTime?)null;
        Resolve(Input(subscriptionActive: subscriptionActive, periodEnd: periodEnd, credits: Credit(3, grantsFull: false)))
            .Should().Be(expected);
    }
}

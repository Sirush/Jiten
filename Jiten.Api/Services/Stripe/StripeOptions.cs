using System.Globalization;
using Jiten.Core.Data.Billing;

namespace Jiten.Api.Services.Stripe;

/// <summary>Bound from the <c>Stripe</c> config section. Keys live in sharedsettings.example.json.</summary>
public class StripeOptions
{
    public string SecretKey { get; set; } = "";
    public string WebhookSecret { get; set; } = "";
    public string MonthlyPriceId { get; set; } = "";
    public string YearlyPriceId { get; set; } = "";
    public string LifetimePriceId { get; set; } = "";

    /// <summary>Last day the lifetime option is purchasable. Rejected with 400 after this instant.</summary>
    public DateTime LifetimeWindowEnd { get; set; }

    /// <summary>Lifetime sticker price in whole cents (tax-inclusive) — the ceiling on any upgrade credit.</summary>
    public long LifetimePriceCents { get; set; } = 15000;

    /// <summary>Like every price here, shown on the pricing and CGV pages and in emails; must match the Stripe Dashboard, which sets the actual charge.</summary>
    public long MonthlyPriceCents { get; set; } = 500;
    public long YearlyPriceCents { get; set; } = 5000;

    public long PriceCentsForPlan(SubscriptionPlan? plan) =>
        plan == SubscriptionPlan.Yearly ? YearlyPriceCents : MonthlyPriceCents;

    public string RenewalTermsFor(SubscriptionPlan plan)
    {
        var cents = PriceCentsForPlan(plan);
        var price = cents % 100 == 0 ? $"€{cents / 100}" : string.Create(CultureInfo.InvariantCulture, $"€{cents / 100m:0.00}");
        var period = plan == SubscriptionPlan.Yearly ? "year" : "month";
        return $"{price} today, then {price} every {period}. Renews automatically until cancelled. " +
               "Cancel anytime in Settings > Subscription.";
    }

    /// <summary>Maps a Stripe price id to the local plan, or null if it matches neither subscription price.</summary>
    public SubscriptionPlan? PlanForPriceId(string? priceId)
    {
        if (string.IsNullOrEmpty(priceId)) return null;
        if (priceId == MonthlyPriceId) return SubscriptionPlan.Monthly;
        if (priceId == YearlyPriceId) return SubscriptionPlan.Yearly;
        return null;
    }

    /// <summary>A Stripe subscription status that grants access.</summary>
    public static bool IsActiveStatus(string? status) => status is "active" or "trialing";
}

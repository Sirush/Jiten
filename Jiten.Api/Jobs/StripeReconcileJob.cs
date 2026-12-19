using Hangfire;
using Jiten.Api.Services;
using Jiten.Api.Services.Stripe;
using Jiten.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Jobs;

/// <summary>
/// Daily safety net for missed or out-of-order webhooks: re-reads every customer's subscriptions from Stripe
/// and corrects any drift in the local subscription flags. Corrections are logged at Warning and the tier
/// cache is dropped so the fix is visible immediately.
/// </summary>
public class StripeReconcileJob(
    IDbContextFactory<UserDbContext> contextFactory,
    IStripeGateway gateway,
    IJitenPlusService jitenPlus,
    IBillingAlertService alerts,
    IOptions<StripeOptions> options,
    ILogger<StripeReconcileJob> logger)
{
    private readonly StripeOptions _options = options.Value;

    [Queue("default")]
    public async Task Reconcile()
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        var userIds = await context.Users
                                   .Where(u => u.StripeCustomerId != null && u.StripeCustomerId != "")
                                   .Select(u => u.Id)
                                   .ToListAsync();

        var corrected = 0;
        var failed = 0;

        foreach (var userId in userIds)
        {
            try
            {
                if (await ReconcileUserAsync(context, userId))
                {
                    corrected++;
                    BillingTelemetry.ReconcileCorrected.Add(1);
                    jitenPlus.InvalidateTier(userId);
                }
            }
            catch (Exception ex)
            {
                failed++;
                BillingTelemetry.ReconcileFailed.Add(1);
                logger.LogError(ex, "StripeReconcile: failed for user {UserId}", userId);
            }

            // Small throttle
            await Task.Delay(250);
        }

        logger.LogInformation("StripeReconcile: checked {Count} customers, corrected {Corrected}, failed {Failed}",
                              userIds.Count, corrected, failed);

        // Steady state is zero of both: a correction means a webhook was missed, a failure means Stripe could
        // not be read, and either way the safety net is reporting that the primary path is not working.
        if (corrected > 0 || failed > 0)
            await alerts.RaiseAsync("reconcile-drift",
                                    "Stripe reconciliation found drift",
                                    $"Checked {userIds.Count} customers: corrected {corrected}, failed {failed}. " +
                                    "Corrections mean webhook events were missed — check the endpoint's delivery log in Stripe.");
    }

    private async Task<bool> ReconcileUserAsync(UserDbContext context, string userId)
    {
        var user = await context.Users.FirstAsync(u => u.Id == userId);

        var subs = await gateway.ListSubscriptionsAsync(user.StripeCustomerId!);

        var changed = false;

        if (user.IsLifetime)
        {
            var redundant = subs.Where(s => StripeOptions.IsActiveStatus(s.Status)).ToList();
            foreach (var subscription in redundant)
            {
                logger.LogWarning("StripeReconcile: lifetime user {UserId} still has live subscription {SubscriptionId}, cancelling", userId,
                                  subscription.Id);
                await gateway.CancelSubscriptionImmediatelyAsync(subscription.Id);
            }

            if (redundant.Count > 0)
            {
                subs = await gateway.ListSubscriptionsAsync(user.StripeCustomerId!);
                changed = true;
            }
        }

        // The canonical subscription: an active/trialing one if present, otherwise the one we already track.
        var canonical = subs.FirstOrDefault(s => StripeOptions.IsActiveStatus(s.Status))
                        ?? subs.FirstOrDefault(s => s.Id == user.StripeSubscriptionId);

        if (canonical is null)
        {
            // Stripe knows of no live subscription: if we still think one is active, that's drift.
            if (user.StripeSubscriptionActive)
            {
                logger.LogWarning("StripeReconcile: user {UserId} marked active but Stripe has no live subscription", userId);
                user.StripeSubscriptionActive = false;
                changed = true;
            }

            if (user.StripeCancelAtPeriodEnd)
            {
                user.StripeCancelAtPeriodEnd = false;
                changed = true;
            }

            if (changed) await context.SaveChangesAsync();
            return changed;
        }

        var active = StripeOptions.IsActiveStatus(canonical.Status);
        if (user.StripeSubscriptionActive != active)
        {
            logger.LogWarning("StripeReconcile: user {UserId} active flag {Old} -> {New}", userId, user.StripeSubscriptionActive, active);
            user.StripeSubscriptionActive = active;
            changed = true;
        }

        if (user.StripeSubscriptionId != canonical.Id)
        {
            logger.LogWarning("StripeReconcile: user {UserId} subscription id {Old} -> {New}", userId, user.StripeSubscriptionId, canonical.Id);
            user.StripeSubscriptionId = canonical.Id;
            changed = true;
        }

        if (user.StripeCancelAtPeriodEnd != canonical.CancelAtPeriodEnd)
        {
            logger.LogWarning("StripeReconcile: user {UserId} cancel-at-period-end {Old} -> {New}", userId, user.StripeCancelAtPeriodEnd,
                              canonical.CancelAtPeriodEnd);
            user.StripeCancelAtPeriodEnd = canonical.CancelAtPeriodEnd;
            changed = true;
        }

        var periodEnd = EffectivePeriodEnd(canonical);
        if (periodEnd.HasValue && user.SubscriptionPeriodEnd != periodEnd)
        {
            logger.LogWarning("StripeReconcile: user {UserId} period end {Old} -> {New}", userId, user.SubscriptionPeriodEnd, periodEnd);
            user.SubscriptionPeriodEnd = periodEnd;
            changed = true;
        }

        var plan = _options.PlanForPriceId(canonical.PriceId);
        if (plan.HasValue && user.SubscriptionPlan != plan)
        {
            logger.LogWarning("StripeReconcile: user {UserId} plan {Old} -> {New}", userId, user.SubscriptionPlan, plan);
            user.SubscriptionPlan = plan;
            changed = true;
        }

        if (changed) await context.SaveChangesAsync();
        return changed;
    }

    /// <summary>A subscription that ended before its period end stops counting from when it ended, so the grace window is not measured from a renewal date that will never come.</summary>
    private static DateTime? EffectivePeriodEnd(StripeSubscriptionSnapshot subscription)
    {
        var periodEnd = subscription.CurrentPeriodEnd;
        var endedAt = subscription.EndedAt;
        return endedAt.HasValue && (!periodEnd.HasValue || endedAt < periodEnd) ? endedAt : periodEnd;
    }
}

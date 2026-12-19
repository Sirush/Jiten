using Jiten.Api.Services;
using Jiten.Api.Services.Stripe;
using Jiten.Core;
using Jiten.Core.Data.Billing;
using Jiten.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Controllers;

[ApiController]
[Route("api/jiten-plus")]
[Produces("application/json")]
[Authorize]
[EnableRateLimiting("fixed")]
public class JitenPlusController(
    IJitenPlusService jitenPlusService,
    ICurrentUserService currentUserService,
    UserDbContext userContext,
    IEmailService emailService,
    ICardMediaQuotaService cardMediaQuotaService,
    IUserLimitsService userLimitsService,
    IOptions<CardMediaStorageOptions> cardMediaStorageOptions,
    IOptions<JitenPlusLimitsOptions> limitsOptions,
    IOptions<StripeOptions> stripeOptions,
    ILogger<JitenPlusController> logger) : ControllerBase
{
    public record RedeemRequest(string? Code);

    private static object Pair(TieredLimit limit) => new { free = limit.Free, plus = limit.Plus };

    private static object Pair(FullTierLimit limit) => new { free = limit.Free, plus = limit.Full };

    /// <summary>
    /// Public pricing/window info for the marketing page. Anonymous-readable so /jiten-plus renders
    /// server-side for logged-out visitors.
    /// </summary>
    [HttpGet("pricing")]
    [AllowAnonymous]
    public IResult GetPricing()
    {
        var stripe = stripeOptions.Value;
        var windowEnd = stripe.LifetimeWindowEnd;
        var storage = cardMediaStorageOptions.Value;
        var limits = limitsOptions.Value;
        return Results.Ok(new
        {
            lifetimeWindowEnd = windowEnd,
            lifetimeAvailable = DateTime.UtcNow <= windowEnd,
            prices = new
            {
                monthlyCents = stripe.MonthlyPriceCents,
                yearlyCents = stripe.YearlyPriceCents,
                lifetimeCents = stripe.LifetimePriceCents
            },
            renewalTerms = new
            {
                monthly = stripe.RenewalTermsFor(SubscriptionPlan.Monthly),
                yearly = stripe.RenewalTermsFor(SubscriptionPlan.Yearly)
            },
            cardMediaStorage = new { trialBytes = storage.TrialBytes, fullBytes = storage.FullBytes },
            limits = new
            {
                studyDecks = Pair(limits.StudyDecks),
                studyDeckWords = Pair(limits.StudyDeckWords),
                importWords = Pair(limits.ImportWords),
                activeMediaRequests = Pair(limits.ActiveMediaRequests),
                customSentencesPerWord = Pair(limits.CustomSentencesPerWord),
                communityLists = Pair(limits.CommunityLists),
                communityListItems = Pair(limits.CommunityListItems)
            }
        });
    }

    [HttpGet("status")]
    public async Task<IResult> GetStatus()
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var status = await jitenPlusService.GetStatusAsync(userId);

        var usedBytes = await userContext.UserCardMedia
                                         .Where(m => m.UserId == userId)
                                         .SumAsync(m => m.FileSizeBytes);
        var quota = await cardMediaQuotaService.GetQuotaAsync(userId);
        var storage = cardMediaStorageOptions.Value;
        var limits = await userLimitsService.GetLimitsAsync(userId);

        return Results.Ok(new
        {
            tier = status.Tier.ToString().ToLowerInvariant(),
            sources = new
            {
                subscriptionActive = status.SubscriptionActive,
                subscriptionLive = status.SubscriptionLive,
                cancelAtPeriodEnd = status.CancelAtPeriodEnd,
                plan = status.Plan?.ToString(),
                periodEnd = status.PeriodEnd,
                isLifetime = status.IsLifetime,
                lifetimeSource = status.LifetimeSource?.ToString(),
                promoCreditDays = status.PromoCreditDays,
                credits = status.Credits.Select(c => new
                {
                    c.UserPromoCreditId,
                    c.RemainingDays,
                    c.GrantsFullTier,
                    c.GrantedAt,
                    c.ThankYouMessage
                }),
                adminOverride = status.AdminOverride
            },
            quota = new
            {
                usedBytes,
                maxBytes = quota.MaxBytes,
                allowances = new { trialBytes = storage.TrialBytes, fullBytes = storage.FullBytes }
            },
            limits = new
            {
                studyDecks = limits.StudyDecks,
                studyDeckWords = limits.StudyDeckWords,
                importWords = limits.ImportWords,
                activeMediaRequests = limits.ActiveMediaRequests,
                customSentencesPerWord = limits.CustomSentencesPerWord,
                communityLists = limits.CommunityLists,
                communityListItems = limits.CommunityListItems,
                plus = new
                {
                    studyDecks = limits.Allowances.StudyDecks.Plus,
                    studyDeckWords = limits.Allowances.StudyDeckWords.Plus,
                    importWords = limits.Allowances.ImportWords.Plus,
                    activeMediaRequests = limits.Allowances.ActiveMediaRequests.Plus,
                    customSentencesPerWord = limits.Allowances.CustomSentencesPerWord.Plus,
                    communityLists = limits.Allowances.CommunityLists.Full,
                    communityListItems = limits.Allowances.CommunityListItems.Full
                }
            }
        });
    }

    /// <summary>
    /// Redeem a promo code for Jiten+ days. IP-rate-limited (auth policy) to blunt sweeps of guessable codes.
    /// </summary>
    [HttpPost("redeem")]
    [EnableRateLimiting("auth")]
    public async Task<IResult> Redeem([FromBody] RedeemRequest request)
    {
        var userId = currentUserService.UserId;
        if (string.IsNullOrEmpty(userId))
            return Results.Unauthorized();

        var code = request.Code?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(code))
            return Results.BadRequest(new { error = "Please enter a code." });

        var promo = await userContext.PromoCodes.FirstOrDefaultAsync(p => p.Code == code);
        if (promo is null || !promo.IsActive)
            return Results.BadRequest(new { error = "This code is not valid." });

        if (promo.ExpiresAt.HasValue && promo.ExpiresAt.Value < DateTime.UtcNow)
            return Results.BadRequest(new { error = "This code has expired." });

        if (promo.MaxUses.HasValue && promo.CurrentUses >= promo.MaxUses.Value)
            return Results.BadRequest(new { error = "This code has already been fully redeemed." });

        var alreadyRedeemed = await userContext.UserPromoCredits
                                               .AnyAsync(c => c.UserId == userId && c.PromoCodeId == promo.CodeId);
        if (alreadyRedeemed)
            return Results.BadRequest(new { error = "You have already redeemed this code." });

        // Atomically claim a use so concurrent redemptions can't exceed MaxUses.
        var claimed = await userContext.PromoCodes
                                       .Where(p => p.CodeId == promo.CodeId && (p.MaxUses == null || p.CurrentUses < p.MaxUses))
                                       .ExecuteUpdateAsync(s => s.SetProperty(p => p.CurrentUses, p => p.CurrentUses + 1));
        if (claimed == 0)
            return Results.BadRequest(new { error = "This code has already been fully redeemed." });

        var credit = new UserPromoCredit
        {
            UserId = userId,
            PromoCodeId = promo.CodeId,
            Source = PromoCreditSource.Redemption,
            GrantsFullTier = promo.GrantsFullTier,
            RemainingDays = promo.DurationDays,
            GrantedAt = DateTime.UtcNow
        };
        userContext.UserPromoCredits.Add(credit);

        try
        {
            await userContext.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Lost a race on the one-redemption-per-code unique index: give back the use we claimed.
            await userContext.PromoCodes
                             .Where(p => p.CodeId == promo.CodeId && p.CurrentUses > 0)
                             .ExecuteUpdateAsync(s => s.SetProperty(p => p.CurrentUses, p => p.CurrentUses - 1));
            return Results.BadRequest(new { error = "You have already redeemed this code." });
        }

        jitenPlusService.InvalidateTier(userId);

        var email = await userContext.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync();
        var grantsFull = promo.GrantsFullTier;
        await emailService.SendPromoRedeemedAsync(email, promo.DurationDays, grantsFull);

        logger.LogInformation("User {UserId} redeemed promo code {Code} ({Days} days, full={Full})",
            userId, promo.Code, promo.DurationDays, grantsFull);

        return Results.Ok(new
        {
            tier = (grantsFull ? JitenPlusTier.Full : JitenPlusTier.Trial).ToString().ToLowerInvariant(),
            days = promo.DurationDays,
            grantsFullTier = grantsFull
        });
    }
}

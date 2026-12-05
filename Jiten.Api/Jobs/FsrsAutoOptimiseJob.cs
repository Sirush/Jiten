using System.Text.Json.Serialization;
using Hangfire;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Jobs;

public class FsrsAutoOptimiseThresholds
{
    public int FirstFitMinimum { get; set; } = 400;
    public double GrowthRatio { get; set; } = 0.25;
    public int GrowthFloor { get; set; } = 500;
    public int GrowthCap { get; set; } = 5000;
}

/// <summary>The inherited thresholds are the word ones; kanji decks are small, so theirs are lower.</summary>
public class FsrsAutoOptimiseOptions : FsrsAutoOptimiseThresholds
{
    public FsrsAutoOptimiseThresholds Kanji { get; set; } = new() { FirstFitMinimum = 200, GrowthFloor = 200, GrowthCap = 1000 };
    public int ActiveWithinDays { get; set; } = 14;

    public FsrsAutoOptimiseThresholds For(CardType cardType) => cardType switch
    {
        CardType.Word => this,
        CardType.Kanji => Kanji,
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
    };
}

public record FsrsAutoOptimiseDecision(
    string UserId,
    CardType CardType,
    [property: JsonConverter(typeof(CamelCaseEnumConverter<FsrsAutoOptimiseOutcome>))] FsrsAutoOptimiseOutcome Outcome,
    int ReviewTotal,
    double? CurrentLoss = null,
    double? NewLoss = null,
    bool Saved = false)
{
    public double? RelativeGain => CurrentLoss is > 0 && NewLoss is { } next ? (CurrentLoss.Value - next) / CurrentLoss.Value : null;
}

/// <summary>Refits each card type on its own history and thresholds, keeping a fit unless it scores worse than the set in force; due dates never move.</summary>
public class FsrsAutoOptimiseJob(
    IDbContextFactory<UserDbContext> userContextFactory,
    SrsRecomputeJob recomputeJob,
    IStudySessionService sessionService,
    IOptions<FsrsAutoOptimiseOptions> options,
    ILogger<FsrsAutoOptimiseJob> logger)
{
    public readonly record struct Candidate(string UserId, CardType CardType, int ReviewTotal, int BaselineReviewCount);

    [Queue("default")]
    [DisableConcurrentExecution(timeoutInSeconds: 7200)]
    public Task Run() => Sweep();

    public async Task<List<FsrsAutoOptimiseDecision>> Sweep(string? onlyUserId = null)
    {
        var candidates = await SelectCandidates(DateTime.UtcNow, onlyUserId);
        var decisions = new List<FsrsAutoOptimiseDecision>(candidates.Count);

        foreach (var candidate in candidates)
        {
            FsrsAutoOptimiseDecision decision;
            try
            {
                decision = await OptimiseUser(candidate);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "FSRS auto-optimise failed for user {UserId} ({CardType} cards)", candidate.UserId, candidate.CardType);
                decision = new FsrsAutoOptimiseDecision(candidate.UserId, candidate.CardType, FsrsAutoOptimiseOutcome.Failed, candidate.ReviewTotal);
                await RecordAttempt(candidate.UserId, candidate.CardType, FsrsAutoOptimiseOutcome.Failed, candidate.ReviewTotal);
            }

            logger.LogInformation(
                "FSRS auto-optimise {UserId} {CardType}: {Outcome}, reviews {ReviewTotal}, loss {CurrentLoss} -> {NewLoss}",
                decision.UserId, decision.CardType, decision.Outcome, decision.ReviewTotal, decision.CurrentLoss, decision.NewLoss);
            decisions.Add(decision);
        }

        var gains = decisions.Where(d => d.Outcome == FsrsAutoOptimiseOutcome.Accepted && d.RelativeGain != null)
                             .Select(d => d.RelativeGain!.Value).Order().ToList();
        var byOutcome = decisions.GroupBy(d => d.Outcome).ToDictionary(g => g.Key.ToString(), g => g.Count());
        logger.LogInformation(
            "FSRS auto-optimise run: {Candidates} candidates, {Accepted} accepted, outcomes {Outcomes}, median relative loss gain {MedianGain}",
            candidates.Count, byOutcome.GetValueOrDefault(nameof(FsrsAutoOptimiseOutcome.Accepted)), byOutcome,
            gains.Count > 0 ? gains[gains.Count / 2] : null);

        return decisions;
    }

    private sealed record BlockState(string UserId, FsrsParametersSource ParametersSource, bool AutoOptimise, int AutoOptimiseAttemptedReviewCount);

    /// <summary>Active (user, card type) pairs due a refit, from the daily rollup and settings rows only; first fits first, then by growth.</summary>
    public async Task<List<Candidate>> SelectCandidates(DateTime utcNow, string? onlyUserId = null)
    {
        var o = options.Value;
        await using var userContext = await userContextFactory.CreateDbContextAsync();

        var activeSince = DateOnly.FromDateTime(utcNow.AddDays(-o.ActiveWithinDays));
        var recent = userContext.UserReviewDailies.Where(d => d.LocalDate >= activeSince);
        if (onlyUserId != null)
            recent = recent.Where(d => d.UserId == onlyUserId);
        var due = new List<Candidate>();
        foreach (var cardType in Enum.GetValues<CardType>())
        {
            var activeUsers = await recent.Where(CardTypeRules.HasReviewsOf(cardType)).Select(d => d.UserId).Distinct().ToListAsync();
            if (activeUsers.Count == 0)
                continue;

            var totals = await userContext.UserReviewDailies
                                          .Where(d => activeUsers.Contains(d.UserId))
                                          .GroupBy(d => d.UserId, CardTypeRules.ReviewCountOf(cardType))
                                          .Select(g => new { UserId = g.Key, Total = g.Sum() })
                                          .ToDictionaryAsync(t => t.UserId, t => t.Total);
            var blocks = await userContext.ParameterBlocks(cardType)
                                          .AsNoTracking()
                                          .Where(s => activeUsers.Contains(s.UserId))
                                          .Select(s => new BlockState(s.UserId, s.ParametersSource, s.AutoOptimise, s.AutoOptimiseAttemptedReviewCount))
                                          .ToDictionaryAsync(s => s.UserId);

            foreach (var userId in activeUsers)
            {
                var row = blocks.GetValueOrDefault(userId);
                var total = totals.GetValueOrDefault(userId);
                var source = row?.ParametersSource ?? FsrsParametersSource.Default;
                var baseline = row?.AutoOptimiseAttemptedReviewCount ?? 0;
                if (IsDue(o.For(cardType), source, row?.AutoOptimise ?? true, baseline, total))
                    due.Add(new Candidate(userId, cardType, total, baseline));
            }
        }

        return due.OrderBy(c => c.BaselineReviewCount > 0)
                  .ThenByDescending(c => c.BaselineReviewCount > 0 ? (double)(c.ReviewTotal - c.BaselineReviewCount) / c.BaselineReviewCount : c.ReviewTotal)
                  .ThenBy(c => c.UserId, StringComparer.Ordinal)
                  .ThenBy(c => c.CardType)
                  .ToList();
    }

    /// <param name="baselineReviewCount">Lifetime total of this card type at the last attempt or manual change; 0 when there was none.</param>
    public static bool IsDue(FsrsAutoOptimiseThresholds o, FsrsParametersSource source, bool autoOptimise, int baselineReviewCount, int reviewTotal)
    {
        if (!autoOptimise || source == FsrsParametersSource.Edited || reviewTotal < o.FirstFitMinimum)
            return false;
        if (baselineReviewCount <= 0)
            return true;

        var growthNeeded = Math.Max(o.GrowthFloor, Math.Min((int)Math.Ceiling(baselineReviewCount * o.GrowthRatio), o.GrowthCap));
        return reviewTotal - baselineReviewCount >= growthNeeded;
    }

    private readonly record struct Evaluation(
        FsrsAutoOptimiseOutcome Outcome,
        double? CurrentLoss = null,
        double? NewLoss = null,
        double[]? Fitted = null);

    private async Task<FsrsAutoOptimiseDecision> OptimiseUser(Candidate candidate)
    {
        var (userId, cardType) = (candidate.UserId, candidate.CardType);
        var (snapshot, e) = await Evaluate(userId, cardType);
        var decision = new FsrsAutoOptimiseDecision(userId, cardType, e.Outcome, candidate.ReviewTotal, e.CurrentLoss, e.NewLoss);

        if (e.Fitted == null)
        {
            await RecordAttempt(userId, cardType, e.Outcome, candidate.ReviewTotal);
            return decision;
        }

        if (!await SaveFit(userId, cardType, snapshot, e.Fitted, candidate.ReviewTotal, e.CurrentLoss, e.NewLoss))
            return decision with { Outcome = FsrsAutoOptimiseOutcome.Conflict };

        await recomputeJob.RecomputeMemoryStates(userId, cardType);
        await sessionService.BumpStudyOverviewVersion(userId);
        return decision with { Saved = true };
    }

    /// <summary>Fits on the card type's whole history and scores both sets on it; <see cref="Evaluation.Fitted"/> is set unless the fit scores worse.</summary>
    private async Task<(FsrsParameterProvenance.Snapshot Snapshot, Evaluation Result)> Evaluate(string userId, CardType cardType)
    {
        await using var userContext = await userContextFactory.CreateDbContextAsync();
        var settings = await FsrsSettingsHelper.LoadParameterBlockAsync(userContext, userId, cardType);
        var snapshot = FsrsParameterProvenance.Capture(settings);
        var (currentParameters, version) = FsrsSettingsHelper.ResolveParameters(settings);

        var reviews = await CardArchiveService.LoadAllReviewsAsync(userContext, userId, cardType);
        if (FsrsOptimisationService.ComputeHealth(reviews).LikelyHardAsFail)
            return (snapshot, new Evaluation(FsrsAutoOptimiseOutcome.HardAsFail));

        var items = FsrsOptimisationService.BuildTrainingItems(reviews);
        if (reviews.Count < FsrsOptimizer.MinimumReviews || items.Count == 0)
            return (snapshot, new Evaluation(FsrsAutoOptimiseOutcome.NotEnoughData));

        var fitted = FsrsOptimisationService.Fit(version, items).Parameters;
        var currentLoss = FsrsOptimisationService.EvaluateLoss(version, items, currentParameters);
        var newLoss = FsrsOptimisationService.EvaluateLoss(version, items, fitted);
        if (!(currentLoss > 0) || !double.IsFinite(newLoss))
            return (snapshot, new Evaluation(FsrsAutoOptimiseOutcome.NotEnoughData));
        if (newLoss > currentLoss)
            return (snapshot, new Evaluation(FsrsAutoOptimiseOutcome.NoGain, currentLoss, newLoss));

        return (snapshot, new Evaluation(FsrsAutoOptimiseOutcome.Accepted, currentLoss, newLoss, fitted));
    }

    /// <summary>Saves the fit unless the user changed their parameters or opted out while it ran.</summary>
    private async Task<bool> SaveFit(string userId, CardType cardType, FsrsParameterProvenance.Snapshot snapshot, double[] fitted, int reviewTotal,
                                     double? currentLoss, double? newLoss)
    {
        await using var userContext = await userContextFactory.CreateDbContextAsync();
        var settings = await FsrsSettingsHelper.FindParameterBlockAsync(userContext, userId, cardType);
        if (FsrsParameterProvenance.Capture(settings) != snapshot || settings?.AutoOptimise == false)
            return false;

        settings ??= FsrsSettingsHelper.AddParameterBlock(userContext, userId, cardType);

        var now = DateTime.UtcNow;
        settings.Parameters = fitted;
        FsrsParameterProvenance.SetSource(settings, FsrsParametersSource.Auto, reviewTotal, now);
        FsrsParameterProvenance.StampAttempt(settings, now, reviewTotal, FsrsAutoOptimiseOutcome.Accepted);
        await FsrsParameterProvenance.RecordAsync(userContext, settings, snapshot, reviewTotal, now, newLoss, currentLoss);
        await userContext.SaveChangesAsync();
        return true;
    }

    private async Task RecordAttempt(string userId, CardType cardType, FsrsAutoOptimiseOutcome outcome, int reviewTotal)
    {
        await using var userContext = await userContextFactory.CreateDbContextAsync();
        var settings = await FsrsSettingsHelper.FindParameterBlockAsync(userContext, userId, cardType)
                       ?? FsrsSettingsHelper.AddParameterBlock(userContext, userId, cardType);

        FsrsParameterProvenance.StampAttempt(settings, DateTime.UtcNow, reviewTotal, outcome);
        await userContext.SaveChangesAsync();
    }
}

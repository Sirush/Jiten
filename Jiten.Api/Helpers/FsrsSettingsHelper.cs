using System.Text.Json;
using Jiten.Api.Dtos;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Helpers;

/// <summary>Reads a user's FSRS and study settings, falling back to defaults on anything unusable.</summary>
public static class FsrsSettingsHelper
{
    public static Task<UserFsrsSettings?> LoadAsync(UserDbContext userContext, string userId)
        => userContext.UserFsrsSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId);

    public static Task<FsrsParameterBlock?> LoadParameterBlockAsync(UserDbContext userContext, string userId, CardType cardType)
        => userContext.ParameterBlocks(cardType).AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId);

    /// <param name="settings">The user's settings row, already loaded; it is the word block.</param>
    public static Task<FsrsParameterBlock?> ParameterBlockFor(UserDbContext userContext, string userId, CardType cardType,
                                                              UserFsrsSettings? settings) => cardType switch
    {
        CardType.Word => Task.FromResult<FsrsParameterBlock?>(settings),
        CardType.Kanji => LoadParameterBlockAsync(userContext, userId, CardType.Kanji),
        _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
    };

    /// <summary>Tracked, for writes; null when the user has no row for this card type yet.</summary>
    public static Task<FsrsParameterBlock?> FindParameterBlockAsync(UserDbContext userContext, string userId, CardType cardType)
        => userContext.ParameterBlocks(cardType).FirstOrDefaultAsync(s => s.UserId == userId);

    /// <summary>Adds an empty row for this card type to the context. Does not save.</summary>
    public static FsrsParameterBlock AddParameterBlock(UserDbContext userContext, string userId, CardType cardType)
    {
        var block = FsrsParameterBlock.Create(userId, cardType);
        userContext.Add(block);
        return block;
    }

    public static double[] GetParameters(FsrsParameterBlock? settings) => ResolveParameters(settings).Parameters;

    /// <summary>Stored parameters carry their own version; empty, unoptimised-default or unusable ones follow the unoptimised version.</summary>
    public static (double[] Parameters, FsrsVersion Version) ResolveParameters(FsrsParameterBlock? settings)
    {
        if (TryGetStoredParameters(settings, out var parameters, out var version) && !FsrsVersions.FollowsUnoptimised(parameters))
            return (parameters, version);

        return (FsrsVersions.DefaultParameters(FsrsVersions.Unoptimised), FsrsVersions.Unoptimised);
    }

    public static double GetDesiredRetention(FsrsParameterBlock? settings)
        => settings?.DesiredRetention is double retention && IsDesiredRetentionValid(retention)
            ? retention
            : FsrsConstants.DefaultDesiredRetention;

    public static bool IsDesiredRetentionValid(double desiredRetention)
        => desiredRetention is > 0 and < 1 && !double.IsNaN(desiredRetention) && !double.IsInfinity(desiredRetention);

    public static bool TryGetStoredParameters(FsrsParameterBlock? settings, out double[] parameters)
        => TryGetStoredParameters(settings, out parameters, out _);

    public static bool TryGetStoredParameters(FsrsParameterBlock? settings, out double[] parameters, out FsrsVersion version)
    {
        parameters = [];
        version = FsrsVersions.Unoptimised;
        if (settings == null)
            return false;

        var stored = settings.GetParametersOnce();
        if (FsrsVersions.FromParameterCount(stored.Length) is not { } storedVersion)
            return false;
        if (stored.Any(value => double.IsNaN(value) || double.IsInfinity(value)))
            return false;

        parameters = stored;
        version = storedVersion;
        return true;
    }

    /// <summary>A stored parameter set in force form: empty resolves to the unoptimised defaults; null parameters when unusable.</summary>
    public static (double[]? Parameters, FsrsVersion Version) ResolveStoredJson(string parametersJson)
    {
        var settings = new UserFsrsSettings { ParametersJson = parametersJson };
        if (settings.GetParametersOnce().Length == 0)
            return (FsrsVersions.DefaultParameters(FsrsVersions.Unoptimised), FsrsVersions.Unoptimised);
        return TryGetStoredParameters(settings, out var parameters, out var version) ? (parameters, version) : (null, FsrsVersions.Unoptimised);
    }

    public static StudySettingsDto GetStudySettings(UserFsrsSettings? settings)
    {
        if (settings?.SettingsJson is { Length: > 2 } json)
        {
            try { return FillUnsetDefaults(StudySettingsMigrator.Apply(JsonSerializer.Deserialize<StudySettingsDto>(json) ?? new StudySettingsDto())); }
            catch (JsonException) { }
        }

        return FillUnsetDefaults(StudySettingsMigrator.Apply(new StudySettingsDto()));
    }

    /// <summary>Fields stored as null mean "never set"; readers see their defaults.</summary>
    public static StudySettingsDto FillUnsetDefaults(StudySettingsDto settings)
    {
        settings.PauseNewCardsOverReviewLimit ??= false;
        settings.KanjiStudyEnabled ??= false;
        settings.KanjiGate ??= KanjiGate.Off;
        settings.ComponentGate ??= ComponentGate.Off;
        settings.ComponentGateMaxRank ??= Jiten.Api.Services.WordComponentMap.DefaultMaxComponentRank;
        settings.KanjiCardLayout ??= new KanjiCardLayoutDto();
        settings.KanjiReviewStyles ??= new KanjiReviewStylesDto();
        return FillStepDefaults(settings);
    }

    /// <summary>Null steps are stored as "never set"; readers see the defaults so clients never have to know that.</summary>
    public static StudySettingsDto FillStepDefaults(StudySettingsDto settings)
    {
        settings.LearningSteps ??= FsrsStepSettings.DefaultLearningMinutes;
        settings.RelearningSteps ??= FsrsStepSettings.DefaultRelearningMinutes;
        return settings;
    }

    public static TimeSpan[] GetLearningSteps(StudySettingsDto settings)
        => FsrsStepSettings.ToTimeSpans(settings.LearningSteps ?? FsrsStepSettings.DefaultLearningMinutes);

    public static TimeSpan[] GetRelearningSteps(StudySettingsDto settings)
        => FsrsStepSettings.ToTimeSpans(settings.RelearningSteps ?? FsrsStepSettings.DefaultRelearningMinutes);

    /// <summary>
    /// The only way the API should build a scheduler: a site constructing <see cref="FsrsScheduler"/> directly
    /// silently drops the user's steps, and replay or restore would then rewrite their due dates.
    /// </summary>
    /// <param name="settings">Supplies the study settings (steps, day boundary) shared by every card type.</param>
    /// <param name="parameterBlock">The block of the card type being scheduled: <paramref name="settings"/> itself for words, the kanji row for kanji.</param>
    public static FsrsScheduler CreateScheduler(UserFsrsSettings? settings, FsrsParameterBlock? parameterBlock, bool enableFuzzing,
                                                IFsrsLoadBalancer? loadBalancer = null, EasyDaysPolicy? easyDays = null,
                                                double[]? parameters = null, double? desiredRetention = null)
        => CreateScheduler(GetStudySettings(settings), parameters ?? GetParameters(parameterBlock),
                           desiredRetention ?? GetDesiredRetention(parameterBlock), enableFuzzing, loadBalancer, easyDays);

    /// <summary>Schedules word cards, whose parameters live on the settings row itself.</summary>
    public static FsrsScheduler CreateScheduler(UserFsrsSettings? settings, bool enableFuzzing)
        => CreateScheduler(settings, settings, enableFuzzing);

    public static FsrsScheduler CreateScheduler(StudySettingsDto studySettings, double[] parameters, double desiredRetention,
                                                bool enableFuzzing, IFsrsLoadBalancer? loadBalancer = null,
                                                EasyDaysPolicy? easyDays = null, DateTime? fuzzCutoff = null)
        => new(desiredRetention: desiredRetention,
               parameters: parameters,
               learningSteps: GetLearningSteps(studySettings),
               relearningSteps: GetRelearningSteps(studySettings),
               enableFuzzing: enableFuzzing,
               loadBalancer: loadBalancer,
               easyDays: easyDays,
               minimumReviewIntervalDays: studySettings.DayBoundaryScheduling ? 1 : 0,
               fuzzCutoff: fuzzCutoff);

    public static async Task<FsrsScheduler> CreateSchedulerAsync(UserDbContext userContext, string userId, CardType cardType, bool enableFuzzing)
    {
        var settings = await LoadAsync(userContext, userId);
        return CreateScheduler(settings, await ParameterBlockFor(userContext, userId, cardType, settings), enableFuzzing);
    }

    /// <summary>Null when Easy Days is off or load balancing is disabled; Easy Days only refines load balancing.</summary>
    public static EasyDaysPolicy? BuildEasyDaysPolicy(StudySettingsDto studySettings, DateTime utcNow)
        => studySettings.LoadBalancing
            ? EasyDaysPolicy.From(studySettings.EasyDays, ResolveOffsetHours(utcNow, studySettings.Timezone))
            : null;

    public static double ResolveOffsetHours(DateTime utcNow, string? timezone)
        => ResolveTimeZone(timezone)?.GetUtcOffset(utcNow).TotalHours ?? 0;

    /// <summary>UTC instant of local midnight <paramref name="daysOffset"/> days from the user's current local day; UTC days when the zone is unset or unknown.</summary>
    public static DateTime LocalDayStartUtc(DateTime utcNow, string? timezone, int daysOffset = 0)
    {
        var tz = ResolveTimeZone(timezone);
        if (tz == null)
            return utcNow.Date.AddDays(daysOffset);

        var localDay = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz).Date.AddDays(daysOffset);
        return DayStartUtc(localDay, tz);
    }

    /// <summary>UTC instant at which the given calendar day begins in the user's zone.</summary>
    public static DateTime LocalDateStartUtc(DateOnly date, string? timezone)
    {
        var tz = ResolveTimeZone(timezone);
        var day = date.ToDateTime(TimeOnly.MinValue);
        return tz == null ? DateTime.SpecifyKind(day, DateTimeKind.Utc) : DayStartUtc(day, tz);
    }

    private static DateTime DayStartUtc(DateTime localDay, TimeZoneInfo tz)
    {
        var localStart = DateTime.SpecifyKind(localDay, DateTimeKind.Unspecified);
        // Zones that spring forward at 00:00 (Santiago, Asuncion, Havana, Cairo, Beirut) have no midnight that day; the day starts at the first instant that exists.
        while (tz.IsInvalidTime(localStart))
            localStart = localStart.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(localStart, tz);
    }

    /// <summary>Null means UTC, both for an unset setting and for an id this machine cannot resolve.</summary>
    public static TimeZoneInfo? ResolveTimeZone(string? timezone)
    {
        if (string.IsNullOrEmpty(timezone)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(timezone); }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }
    }
}

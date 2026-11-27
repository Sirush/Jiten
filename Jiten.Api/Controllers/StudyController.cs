using System.Collections.Frozen;
using System.Text.Json;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Hangfire;
using Jiten.Api.Dtos;
using Jiten.Api.Jobs;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Enums;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Swashbuckle.AspNetCore.Annotations;
using WanaKanaShaapu;

namespace Jiten.Api.Controllers;

[ApiController]
[Route("api/srs")]
[Authorize]
public partial class StudyController(
    JitenDbContext context,
    IDbContextFactory<JitenDbContext> contextFactory,
    IDbContextFactory<UserDbContext> userContextFactory,
    UserDbContext userContext,
    ICurrentUserService currentUserService,
    IHttpContextAccessor httpContextAccessor,
    IDeckWordResolver deckWordResolver,
    IStudyDeckReviewScope studyDeckReviewScope,
    IStudyDeckWordSources wordSources,
    MediaGroupService mediaGroupService,
    IFrequencySourceResolver frequencySource,
    IStudyDeckMembershipService deckMembership,
    IDeckDownloadService downloadService,
    IDeckImportService importService,
    IWordFormSiblingCache wordFormCache,
    IDerivationLinkCache derivationCache,
    IWordSetMemberCache wordSetCache,
    IStudySessionService sessionService,
    IUserLimitsService userLimits,
    ICoverageJourneyService coverageJourneyService,
    IBackgroundJobClient backgroundJobs,
    IMemoryCache memoryCache,
    IExampleSentenceQueryService exampleSentences,
    Jiten.Api.Services.SmartDeck.ISmartDeckBuilder smartDeckBuilder,
    Jiten.Api.Services.SmartDeck.ISmartDeckDirtyService smartDeckDirty,
    StackExchange.Redis.IConnectionMultiplexer redis,
    ISentenceUnlockOrder sentenceUnlockOrder,
    IJitenPlusService jitenPlusService,
    ICardBatchService cardBatches,
    IKanjiCardContentService kanjiCardContent,
    IKanjiDeckResolver kanjiDeckResolver,
    ILogger<StudyController> logger) : ControllerBase
{
    private static readonly Regex SentenceMarkerRegex = SentenceMarkers.Marked();

    /// <summary>Sentences per form drawn for ExampleSentenceSource.Random: variety without an unbounded scan.</summary>
    private const int RandomSourcePoolSize = 30;
    private const int IPlusOnePoolSize = 200;

    private const int MaxConcurrentDeckQueries = 6;
    private const int GroupCoverCount = 3;

    [HttpGet("overview-version")]
    [SwaggerOperation(Summary = "Get current overview version for cache validation")]
    public async Task<IResult> GetOverviewVersion()
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var version = await sessionService.GetStudyOverviewVersion(userId);
        return Results.Ok(new { version });
    }

    /// <summary>Read before the decks are computed, so a client caching the response can only ever under-claim its freshness.</summary>
    public const string OverviewVersionHeader = "X-Overview-Version";

    /// <summary>Decks left out of the list that still count towards the study deck limit.</summary>
    public const string HiddenStudyDecksHeader = "X-Hidden-Study-Decks";

    [HttpGet("study-decks")]
    [SwaggerOperation(Summary = "Get user's studied decks")]
    public async Task<IResult> GetStudyDecks()
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        Response.Headers[OverviewVersionHeader] = (await sessionService.GetStudyOverviewVersion(userId)).ToString();

        var studyDecks = await userContext.UserStudyDecks
            .AsNoTracking()
            .Where(sd => sd.UserId == userId)
            .OrderByDescending(sd => sd.IsActive)
            .ThenBy(sd => sd.SortOrder)
            .ToListAsync();

        var settings = await LoadStudySettings(userId);
        Response.Headers[HiddenStudyDecksHeader] = StudyDeckReviewScope.RemoveHiddenKanjiDecks(studyDecks, settings).ToString();

        if (studyDecks.Count == 0)
            return Results.Ok(new List<StudyDeckDto>());

        var deckIds = studyDecks.Where(sd => sd.DeckId.HasValue).Select(sd => sd.DeckId!.Value).ToHashSet();
        var kanjiSourceDeckIds = studyDecks.Where(sd => sd.DeckType == StudyDeckType.KanjiDynamic && sd.KanjiSource == KanjiDeckSource.Media)
                                           .SelectMany(KanjiSourceDeckIds)
                                           .ToHashSet();
        var lookupDeckIds = deckIds.Union(kanjiSourceDeckIds).ToList();

        var decksTask = context.Decks
            .AsNoTracking()
            .Where(d => lookupDeckIds.Contains(d.DeckId))
            .Select(d => new { d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.CoverName, d.MediaType, d.ParentDeckId, d.WordCount })
            .ToListAsync();

        var cardsTask = userContext.WordCards
            .AsNoTracking()
            .Where(fc => fc.UserId == userId)
            .Select(fc => new { WordId = fc.WordId!.Value, fc.ReadingIndex, fc.State, fc.Due, fc.LastReview })
            .ToListAsync();

        await Task.WhenAll(decksTask, cardsTask);

        var kanjiSourceDecks = decksTask.Result.Where(d => kanjiSourceDeckIds.Contains(d.DeckId))
                                        .ToDictionary(d => d.DeckId, d => new KanjiSourceDeckDto
                                                                          {
                                                                              DeckId = d.DeckId, OriginalTitle = d.OriginalTitle,
                                                                              RomajiTitle = d.RomajiTitle, EnglishTitle = d.EnglishTitle,
                                                                              CoverName = d.CoverName, MediaType = (int)d.MediaType
                                                                          });
        var decks = decksTask.Result.Where(d => deckIds.Contains(d.DeckId)).ToDictionary(d => d.DeckId, d => new Deck
        {
            DeckId = d.DeckId,
            OriginalTitle = d.OriginalTitle,
            RomajiTitle = d.RomajiTitle,
            EnglishTitle = d.EnglishTitle,
            CoverName = d.CoverName,
            MediaType = d.MediaType,
            ParentDeckId = d.ParentDeckId,
            WordCount = d.WordCount
        });

        var parentDeckIds = decks.Values.Where(d => d.ParentDeckId.HasValue).Select(d => d.ParentDeckId!.Value).Distinct().ToList();
        var parentDecks = parentDeckIds.Count > 0
            ? await context.Decks.AsNoTracking()
                .Where(d => parentDeckIds.Contains(d.DeckId))
                .Select(d => new { d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.CoverName })
                .ToDictionaryAsync(d => d.DeckId)
            : new();

        var cardStateMap = new Dictionary<(int, byte), (FsrsState State, DateTime Due, DateTime? LastReview)>();
        var cardStateByKey = new Dictionary<long, (FsrsState State, DateTime Due, DateTime? LastReview)>();
        foreach (var c in cardsTask.Result)
        {
            cardStateMap[(c.WordId, c.ReadingIndex)] = (c.State, c.Due, c.LastReview);
            cardStateByKey[WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex)] = (c.State, c.Due, c.LastReview);
        }

        var wordSets = await currentUserService.GetWordSets();

        var cardSnapshots = cardStateMap.ToDictionary(kv => kv.Key,
                                                      kv => new KnownCardSnapshot(kv.Value.State, kv.Value.Due, kv.Value.LastReview));
        var redundantTiers = await currentUserService.ResolveRedundantTiers(cardSnapshots, wordSets);

        var now = DateTime.UtcNow;
        var dueCutoff = GetDueWindow(now, settings);
        var resolvedDecks = new List<(UserStudyDeck Sd, Deck? Deck)>();
        var countOnlyStats = new Dictionary<int, (int Total, int Unseen, int Learning, int Review, int Mastered, int Blacklisted, int Suspended, int Due, int Young, int Mature, bool WasTruncated)>();

        // Pre-compute shared GlobalDynamic data before the per-deck loop
        Dictionary<FrequencyScope, Dictionary<(int, byte), int>>? cardFreqRanksByScope = null;
        HashSet<long>? kanaOnlyCardWords = null;
        List<int>? extraWordIds = null;
        var posFilterCache = new Dictionary<string, HashSet<int>?>();

        if (studyDecks.Any(sd => sd.DeckType == StudyDeckType.GlobalDynamic))
        {
            extraWordIds = redundantTiers.CardDriven.Keys.Select(k => WordFormHelper.DecodeWordKey(k).WordId).Distinct().ToList();
            var cardRankWordIds = cardStateMap.Keys.Select(k => k.Item1).Distinct().Union(extraWordIds).ToList();
            var precomputeGate = new SemaphoreSlim(MaxConcurrentDeckQueries);

            var scopes = studyDecks.Where(sd => sd.DeckType == StudyDeckType.GlobalDynamic)
                                   .Select(FrequencyScope.From)
                                   .Distinct()
                                   .ToList();
            var rankTasks = scopes
                .Select(scope => CountWithFactoryContext((ctx, uCtx, us) => new DeckWordResolver(ctx, uCtx, us, wordFormCache, memoryCache)
                    .GetFrequencyRanks(cardRankWordIds, scope), precomputeGate))
                .ToList();

            var kanaTask = studyDecks.Any(sd => sd.DeckType == StudyDeckType.GlobalDynamic && sd.ExcludeKana)
                ? CountWithFactoryContext((ctx, _, _) => WordFormHelper.GetKanaFormKeys(ctx, cardRankWordIds), precomputeGate)
                : null;

            var posFilters = studyDecks
                .Where(sd => sd.DeckType == StudyDeckType.GlobalDynamic && !string.IsNullOrEmpty(sd.PosFilter))
                .Select(sd => sd.PosFilter!)
                .Distinct()
                .ToList();
            var posTasks = posFilters
                .Select(pf => CountWithFactoryContext((ctx, _, _) => GetPosMatchedWordIds(ctx, pf, cardStateMap, extraWordIds), precomputeGate))
                .ToList();

            cardFreqRanksByScope = new Dictionary<FrequencyScope, Dictionary<(int, byte), int>>();
            for (var i = 0; i < scopes.Count; i++)
                cardFreqRanksByScope[scopes[i]] = await rankTasks[i];

            if (kanaTask != null)
                kanaOnlyCardWords = await kanaTask;

            for (var i = 0; i < posFilters.Count; i++)
                posFilterCache[posFilters[i]] = await posTasks[i];
        }

        // Batch load all StaticWordList data in one query instead of per-deck
        Dictionary<int, HashSet<long>>? staticWordKeysByDeck = null;
        var staticDecks = studyDecks.Where(sd => sd.DeckType.HasMaterialisedWords()).ToList();
        if (staticDecks.Count > 0)
        {
            var staticDeckIds = staticDecks.Select(sd => sd.UserStudyDeckId).ToList();
            var allStaticPairs = await userContext.UserStudyDeckWords.AsNoTracking()
                .Where(w => staticDeckIds.Contains(w.UserStudyDeckId))
                .Select(w => new { w.UserStudyDeckId, w.WordId, w.ReadingIndex })
                .ToListAsync();

            HashSet<long>? staticKanaKeys = null;
            if (staticDecks.Any(sd => sd.ExcludeKana))
            {
                var allStaticWordIds = allStaticPairs.Select(p => p.WordId).Distinct();
                staticKanaKeys = await WordFormHelper.GetKanaFormKeys(context, allStaticWordIds);
            }

            staticWordKeysByDeck = new();
            foreach (var g in allStaticPairs.GroupBy(p => p.UserStudyDeckId))
            {
                var sd = staticDecks.First(s => s.UserStudyDeckId == g.Key);
                var keySet = g.Select(p => WordFormHelper.EncodeWordKey(p.WordId, (byte)p.ReadingIndex)).ToHashSet();
                if (sd.ExcludeKana && staticKanaKeys is { Count: > 0 })
                    keySet.ExceptWith(staticKanaKeys);
                staticWordKeysByDeck[g.Key] = keySet;
            }
        }

        var globalFrequencyKeysByRange = await LoadGlobalFrequencyRanges(studyDecks);
        var sources = await wordSources.ResolveAsync(studyDecks);

        // Collect parallel tasks — each uses its own factory-created JitenDbContext
        var mediaDeckCountTasks = new List<(int StudyDeckId, Task<(int Count, HashSet<long> WordKeys)>)>();
        var globalDynamicCountTasks = new List<(int StudyDeckId, UserStudyDeck Sd, Task<(int Count, bool WasTruncated)> CountTask,
            Task<((int Mastered, int Blacklisted) Forms, IReadOnlyDictionary<VocabularyTier, int> Tiers)>? SetTask)>();

        var deckQueryGate = new SemaphoreSlim(MaxConcurrentDeckQueries);

        foreach (var sd in studyDecks)
        {
            if (sd.DeckType.DrawsFromDecks())
            {
                var deck = sd.DeckType == StudyDeckType.MediaDeck && sd.DeckId.HasValue ? decks.GetValueOrDefault(sd.DeckId.Value) : null;
                resolvedDecks.Add((sd, deck));
                if (!sources.TryGetValue(sd.UserStudyDeckId, out var source))
                    continue;

                if ((DeckDownloadType)sd.DownloadType == DeckDownloadType.TargetCoverage && sd.TargetPercentage.HasValue)
                {
                    mediaDeckCountTasks.Add((sd.UserStudyDeckId,
                        CountWithFactoryContext((ctx, uCtx, us) => new DeckWordResolver(ctx, uCtx, us, wordFormCache, memoryCache)
                            .CountTargetCoverageWords(source, sd.TargetPercentage.Value, sd.ExcludeKana, sd.PosFilter, sd.StartFromKnown),
                            deckQueryGate)));
                }
                else
                {
                    var request = DeckWordResolveRequest.ForStudyDeck(sd, source);
                    globalFrequencyKeysByRange.TryGetValue((sd.MinFrequency, sd.MaxFrequency), out var frequencyKeys);
                    mediaDeckCountTasks.Add((sd.UserStudyDeckId,
                        CountWithFactoryContext((ctx, uCtx, us) => new DeckWordResolver(ctx, uCtx, us, wordFormCache, memoryCache)
                            .CountDeckWords(request, sd.ExcludeKana, frequencyKeys),
                            deckQueryGate)));
                }
            }
            else if (sd.DeckType == StudyDeckType.GlobalDynamic)
            {
                resolvedDecks.Add((sd, null));
                var countTask = CountWithFactoryContext<(int, bool)>((ctx, uCtx, us) => new DeckWordResolver(ctx, uCtx, us, wordFormCache, memoryCache)
                    .CountGlobalDynamicWords(sd.MinGlobalFrequency, sd.MaxGlobalFrequency, sd.PosFilter, sd.ExcludeKana,
                             scope: FrequencyScope.From(sd)),
                    deckQueryGate);
                var setTask = wordSets.IsEmpty
                    ? null
                    : CountWithFactoryContext(async (ctx, uCtx, us) =>
                    {
                        var resolver = new DeckWordResolver(ctx, uCtx, us, wordFormCache, memoryCache);
                        var scope = FrequencyScope.From(sd);
                        var forms = await resolver.CountGlobalDynamicSetForms(sd.MinGlobalFrequency, sd.MaxGlobalFrequency,
                                                                              sd.PosFilter, sd.ExcludeKana, scope, wordSets);
                        var tiers = await resolver.CountGlobalDynamicTiers(sd.MinGlobalFrequency, sd.MaxGlobalFrequency,
                                                                           sd.PosFilter, sd.ExcludeKana, scope, redundantTiers);
                        return (forms, tiers);
                    }, deckQueryGate);
                globalDynamicCountTasks.Add((sd.UserStudyDeckId, sd, countTask, setTask));
            }
            else if (sd.DeckType.HasMaterialisedWords())
            {
                resolvedDecks.Add((sd, null));
                if (staticWordKeysByDeck != null && staticWordKeysByDeck.TryGetValue(sd.UserStudyDeckId, out var wordKeys))
                {
                    var stats = ComputeCardStatsFromWordKeys(wordKeys, cardStateByKey, dueCutoff, wordSets, redundantTiers);
                    countOnlyStats[sd.UserStudyDeckId] = (wordKeys.Count, Math.Max(0, wordKeys.Count - stats.Tracked),
                        stats.Learning, stats.Review, stats.Mastered, stats.Blacklisted, stats.Suspended, stats.Due, stats.Young, stats.Mature, false);
                }
            }
            else
            {
                resolvedDecks.Add((sd, null));
            }
        }

        KanjiDeckOverview? kanjiOverview = null;
        var kanjiDecks = studyDecks.Where(sd => sd.DeckType == StudyDeckType.KanjiDynamic).ToList();
        if (kanjiDecks.Count > 0)
        {
            kanjiOverview = await LoadKanjiDeckOverview(userId, studyDecks);
            foreach (var sd in kanjiDecks)
                countOnlyStats[sd.UserStudyDeckId] = await ComputeKanjiDeckStats(sd, kanjiOverview, dueCutoff);
        }

        // Await all parallel deck queries
        var allParallelTasks = mediaDeckCountTasks.Select(t => (Task)t.Item2)
            .Concat(globalDynamicCountTasks.Select(t => (Task)t.CountTask))
            .Concat(globalDynamicCountTasks.Where(t => t.SetTask != null).Select(t => (Task)t.SetTask!))
            .ToList();
        if (allParallelTasks.Count > 0)
            await Task.WhenAll(allParallelTasks);

        foreach (var (studyDeckId, task) in mediaDeckCountTasks)
        {
            var (total, wordKeys) = task.Result;
            var stats = ComputeCardStatsFromWordKeys(wordKeys, cardStateByKey, dueCutoff, wordSets, redundantTiers);
            countOnlyStats[studyDeckId] = (total, Math.Max(0, total - stats.Tracked),
                stats.Learning, stats.Review, stats.Mastered, stats.Blacklisted, stats.Suspended, stats.Due, stats.Young, stats.Mature, false);
        }

        var sharedLayerShadows = new List<(long Key, VocabularyTier Tier)>();
        if (globalDynamicCountTasks.Count > 0 && !wordSets.IsEmpty)
        {
            foreach (var key in cardStateByKey.Keys)
                if (wordSets.TryGetState(key, out var setState))
                    sharedLayerShadows.Add((key, ToTier(setState)));
            sharedLayerShadows.AddRange(redundantTiers.ShadowedSetDriven());
        }

        foreach (var (studyDeckId, sd, countTask, setTask) in globalDynamicCountTasks)
        {
            var (total, wasTruncated) = countTask.Result;
            var posMatchedWordIds = !string.IsNullOrEmpty(sd.PosFilter) && posFilterCache.TryGetValue(sd.PosFilter!, out var cached)
                ? cached : null;
            var (setForms, setDrivenTierCounts) = setTask?.Result ?? (default, FrozenDictionary<VocabularyTier, int>.Empty);
            var stats = ComputeGlobalDynamicCardStats(
                sd, cardStateMap, cardFreqRanksByScope![FrequencyScope.From(sd)], kanaOnlyCardWords, posMatchedWordIds, dueCutoff,
                setForms, setDrivenTierCounts, sharedLayerShadows, redundantTiers.CardDriven);
            countOnlyStats[studyDeckId] = (total, Math.Max(0, total - stats.Tracked),
                stats.Learning, stats.Review, stats.Mastered, stats.Blacklisted, stats.Suspended, stats.Due, stats.Young, stats.Mature, wasTruncated);
        }

        var frequencyListIds = studyDecks.Where(sd => sd.FrequencyListId.HasValue)
                                         .Select(sd => sd.FrequencyListId!.Value)
                                         .Distinct()
                                         .ToList();
        var frequencyListNames = frequencyListIds.Count == 0
            ? new Dictionary<long, string>()
            : await userContext.UserFrequencyLists.AsNoTracking()
                               .Where(f => frequencyListIds.Contains(f.Id))
                               .ToDictionaryAsync(f => f.Id, f => f.Name);

        var groupCovers = await LoadGroupCovers(sources);

        var result = resolvedDecks.Select(entry =>
        {
            var (sd, deck) = entry;
            var group = sources.GetValueOrDefault(sd.UserStudyDeckId)?.Group;
            var dto = new StudyDeckDto
            {
                UserStudyDeckId = sd.UserStudyDeckId,
                DeckType = sd.DeckType,
                Name = sd.Name,
                Description = sd.Description,
                DeckId = sd.DeckId,
                Title = deck?.OriginalTitle ?? group?.Titles.OriginalTitle ?? "",
                RomajiTitle = deck?.RomajiTitle ?? group?.Titles.RomajiTitle,
                EnglishTitle = deck?.EnglishTitle ?? group?.Titles.EnglishTitle,
                CoverName = deck?.CoverName,
                MediaType = (int)(deck?.MediaType ?? 0),
                SortOrder = sd.SortOrder,
                IsActive = sd.IsActive,
                DownloadType = sd.DownloadType,
                Order = sd.Order,
                MinFrequency = sd.MinFrequency,
                MaxFrequency = sd.MaxFrequency,
                TargetPercentage = sd.TargetPercentage,
                StartFromKnown = sd.StartFromKnown,
                MinOccurrences = sd.MinOccurrences,
                MaxOccurrences = sd.MaxOccurrences,
                ExcludeKana = sd.ExcludeKana,
                MinGlobalFrequency = sd.MinGlobalFrequency,
                MaxGlobalFrequency = sd.MaxGlobalFrequency,
                PosFilter = sd.PosFilter,
                FrequencyMediaType = (int?)sd.FrequencyMediaType,
                FrequencyListId = sd.FrequencyListId,
                FrequencySourceName = sd.FrequencyListId.HasValue
                    ? frequencyListNames.GetValueOrDefault(sd.FrequencyListId.Value)
                    : sd.FrequencyMediaType?.ToString(),
                GroupKind = sd.GroupKind,
                GroupId = sd.GroupId,
                GroupTitles = group?.Titles,
                GroupFranchiseId = group?.FranchiseId,
                GroupMediaTypes = StudyDeckGroupFilter.ParseIds(sd.GroupMediaTypes),
                GroupExcludedDeckIds = StudyDeckGroupFilter.ParseIds(sd.GroupExcludedDeckIds),
                GroupCoverNames = groupCovers.GetValueOrDefault(sd.UserStudyDeckId),
                KanjiOrder = sd.KanjiOrder,
                KanjiSource = sd.KanjiSource,
                KanjiRangeFrom = sd.KanjiRangeFrom,
                KanjiRangeTo = sd.KanjiRangeTo,
                KanjiIncludeRare = sd.DeckType == StudyDeckType.KanjiDynamic ? sd.KanjiIncludeRare : null,
                KanjiIncludeComponents = sd.DeckType == StudyDeckType.KanjiDynamic ? sd.KanjiIncludeComponents : null,
                KanjiComponentCount = sd is { DeckType: StudyDeckType.KanjiDynamic, KanjiIncludeComponents: true }
                    ? kanjiOverview?.ComponentCounts.GetValueOrDefault(sd.UserStudyDeckId)
                    : null,
                KanjiSourceDeckIds = kanjiOverview?.Specs.GetValueOrDefault(sd.UserStudyDeckId) is { MediaDeckIds.Count: > 0 } kanjiSpec
                    ? kanjiSpec.MediaDeckIds.Order().ToList()
                    : null
            };
            dto.KanjiSourceDecks = dto.KanjiSourceDeckIds?.Select(kanjiSourceDecks.GetValueOrDefault).OfType<KanjiSourceDeckDto>().ToList();

            if (deck?.ParentDeckId != null && parentDecks.TryGetValue(deck.ParentDeckId.Value, out var parent))
            {
                dto.ParentDeckId = parent.DeckId;
                dto.ParentTitle = parent.OriginalTitle;
                dto.ParentRomajiTitle = parent.RomajiTitle;
                dto.ParentEnglishTitle = parent.EnglishTitle;
                dto.ParentCoverName = parent.CoverName;
            }

            if (countOnlyStats.TryGetValue(sd.UserStudyDeckId, out var precomputed))
            {
                dto.TotalWords = precomputed.Total;
                dto.UnseenCount = precomputed.Unseen;
                dto.LearningCount = precomputed.Learning;
                dto.ReviewCount = precomputed.Review;
                dto.YoungCount = precomputed.Young;
                dto.MatureCount = precomputed.Mature;
                dto.MasteredCount = precomputed.Mastered;
                dto.BlacklistedCount = precomputed.Blacklisted;
                dto.SuspendedCount = precomputed.Suspended;
                dto.DueReviewCount = precomputed.Due;
                if (precomputed.WasTruncated)
                    dto.Warning = "Results were truncated at 500,000 words. Consider narrowing your frequency range.";
            }

            return dto;
        }).ToList();

        var smart = result.FirstOrDefault(d => d.DeckType == StudyDeckType.Smart);
        if (smart != null)
        {
            smart.Building = await smartDeckDirty.IsRebuildPending(userId);
            smart.LastRebuiltAt = await smartDeckBuilder.GetLastRebuilt(userId);
        }

        return Results.Ok(result);
    }

    /// <summary>Covers of each group study deck's narrowed decks, most popular first.</summary>
    private async Task<Dictionary<int, List<string>>> LoadGroupCovers(Dictionary<int, DeckWordSource> sources)
    {
        var groupSources = sources.Where(s => s.Value.Group != null).ToList();
        var deckIds = groupSources.SelectMany(s => s.Value.DeckIds).Distinct().ToList();
        if (deckIds.Count == 0)
            return [];

        var covers = await context.Decks.AsNoTracking()
                                  .Where(d => deckIds.Contains(d.DeckId) && d.ParentDeckId == null && d.CoverName != "nocover.jpg" && d.CoverName != "")
                                  .Select(d => new { d.DeckId, d.CoverName, d.PopularityScore })
                                  .ToDictionaryAsync(d => d.DeckId);

        return groupSources.ToDictionary(s => s.Key, s => s.Value.DeckIds
                                                            .Where(covers.ContainsKey)
                                                            .Select(id => covers[id])
                                                            .OrderByDescending(c => c.PopularityScore)
                                                            .ThenBy(c => c.DeckId)
                                                            .Take(GroupCoverCount)
                                                            .Select(c => c.CoverName)
                                                            .ToList());
    }

    [HttpPost("study-decks")]
    [SwaggerOperation(Summary = "Add a deck to study")]
    public async Task<IResult> AddStudyDeck(AddStudyDeckRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var (deckCount, limits) = await GetStudyDeckUsage(userId);
        if (deckCount >= limits.StudyDecks)
            return Results.BadRequest(LimitMessages.StudyDeckCount(limits));

        KanjiListPlan? initialKanji = null;
        if (request.DeckType == StudyDeckType.MediaDeck)
        {
            if (!request.DeckId.HasValue)
                return Results.BadRequest("DeckId is required for media decks.");
            if (request.MaxFrequency > 0 && request.MinFrequency > request.MaxFrequency)
                return Results.BadRequest("MinFrequency cannot exceed MaxFrequency.");

            var exists = await userContext.UserStudyDecks
                .AnyAsync(sd => sd.UserId == userId && sd.DeckId == request.DeckId);
            if (exists)
                return Results.BadRequest("This deck is already in your study list.");

            var deckExists = await context.Decks.AnyAsync(d => d.DeckId == request.DeckId);
            if (!deckExists)
                return Results.NotFound("Deck not found.");
        }
        else if (request.DeckType == StudyDeckType.MediaGroup)
        {
            if (request.GroupKind == null || !request.GroupId.HasValue)
                return Results.BadRequest("GroupKind and GroupId are required for media group decks.");
            if (request.MaxFrequency > 0 && request.MinFrequency > request.MaxFrequency)
                return Results.BadRequest("MinFrequency cannot exceed MaxFrequency.");

            var groupError = await ValidateGroupFilter(new MediaGroupRef(request.GroupKind.Value, request.GroupId.Value),
                                                       request.GroupMediaTypes, request.GroupExcludedDeckIds);
            if (groupError != null) return groupError;

            var mediaTypes = StudyDeckGroupFilter.Serialize(request.GroupMediaTypes);
            var excluded = StudyDeckGroupFilter.Serialize(request.GroupExcludedDeckIds);
            var exists = await userContext.UserStudyDecks
                .AnyAsync(sd => sd.UserId == userId && sd.DeckType == StudyDeckType.MediaGroup && sd.GroupKind == request.GroupKind
                                && sd.GroupId == request.GroupId && sd.GroupMediaTypes == mediaTypes && sd.GroupExcludedDeckIds == excluded);
            if (exists)
                return Results.BadRequest("This group is already in your study list with these filters.");
        }
        else if (request.DeckType == StudyDeckType.GlobalDynamic)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest("Name is required for global frequency decks.");
            if (!request.MinGlobalFrequency.HasValue && !request.MaxGlobalFrequency.HasValue)
                return Results.BadRequest("At least one frequency bound is required.");
            if (request.MaxGlobalFrequency > 0 && request.MinGlobalFrequency > request.MaxGlobalFrequency)
                return Results.BadRequest("MinGlobalFrequency cannot exceed MaxGlobalFrequency.");

            var sourceError = await ValidateFrequencySource(userId, request.FrequencyMediaType, request.FrequencyListId);
            if (sourceError != null) return sourceError;
        }
        else if (request.DeckType == StudyDeckType.StaticWordList)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest("Name is required for word list decks.");
        }
        else if (request.DeckType == StudyDeckType.KanjiDynamic)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest("Name is required for kanji decks.");

            var kanjiError = await ValidateKanjiDeck(CreateStudyDeck(userId, request, 0));
            if (kanjiError != null) return kanjiError;

            if (request.KanjiCharacters != null || request.KanjiText != null)
            {
                if (request.KanjiSource != KanjiDeckSource.List)
                    return Results.BadRequest("An initial kanji list only applies to kanji list decks.");

                var (requested, inputError) = RequestedKanji(request.KanjiCharacters, request.KanjiText);
                if (inputError != null) return Results.BadRequest(inputError);
                initialKanji = await PlanDeckKanji(requested, new HashSet<string>(StringComparer.Ordinal));
            }
        }
        else
        {
            return Results.BadRequest("Invalid deck type.");
        }

        if (!IsValidPosFilter(request.PosFilter))
            return Results.BadRequest("PosFilter must be a valid JSON array of strings.");

        if (request.Order == (int)DeckOrder.SentenceUnlock)
        {
            var orderError = await ValidateSentenceUnlockOrder(userId, request.DeckType);
            if (orderError != null) return orderError;
        }

        var maxOrder = await GetMaxStudyDeckSortOrder(userId);
        var studyDeck = CreateStudyDeck(userId, request, maxOrder + 1);
        if (initialKanji != null)
            studyDeck.KanjiList = initialKanji.Added.Select((k, i) => new UserStudyDeckKanji { KanjiCharacter = k, SortOrder = i }).ToList();

        userContext.UserStudyDecks.Add(studyDeck);
        if (request.DeckType == StudyDeckType.KanjiDynamic)
            await EditStoredSettings(userId, stored => stored.KanjiStudyEnabled = true);
        await userContext.SaveChangesAsync();
        await sessionService.BumpStudyOverviewVersion(userId);
        logger.LogInformation("User added study deck: DeckType={DeckType}, DeckId={DeckId}, GroupKind={GroupKind}, GroupId={GroupId}",
                              request.DeckType, request.DeckId, studyDeck.GroupKind, studyDeck.GroupId);
        return initialKanji != null
            ? Results.Ok(new { studyDeck.UserStudyDeckId, added = initialKanji.Added.Count, skipped = initialKanji.Skipped, unknown = initialKanji.Unknown })
            : Results.Ok(new { studyDeck.UserStudyDeckId });
    }

    /// <summary>Maximum number of media decks one batch call may carry, so a crafted request cannot fan out unbounded.</summary>
    private const int MaxBatchStudyDecks = 200;

    [HttpPost("study-decks/batch")]
    [SwaggerOperation(Summary = "Add several media decks to study in one ordered batch")]
    public async Task<IResult> BatchAddStudyDecks(BatchAddStudyDecksRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (request.DownloadType != (int)DeckDownloadType.OccurrenceCount)
            return Results.BadRequest("Batch adding only supports the occurrence count filter.");

        var requestedIds = request.DeckIds.Distinct().ToList();
        if (requestedIds.Count == 0)
            return Results.BadRequest("DeckIds cannot be empty.");
        if (requestedIds.Count > MaxBatchStudyDecks)
            return Results.BadRequest($"A batch can hold at most {MaxBatchStudyDecks} decks.");

        var (deckCount, limits) = await GetStudyDeckUsage(userId);

        var existingDeckIds = await userContext.UserStudyDecks
            .Where(sd => sd.UserId == userId && sd.DeckId != null)
            .Select(sd => sd.DeckId!.Value)
            .ToListAsync();
        var alreadyStudied = existingDeckIds.ToHashSet();

        var knownDeckIds = await context.Decks
            .Where(d => requestedIds.Contains(d.DeckId))
            .Select(d => d.DeckId)
            .ToListAsync();
        var known = knownDeckIds.ToHashSet();

        var skipped = new List<int>();
        var notFound = new List<int>();
        var addable = new List<int>();
        foreach (var deckId in requestedIds)
        {
            if (alreadyStudied.Contains(deckId)) skipped.Add(deckId);
            else if (!known.Contains(deckId)) notFound.Add(deckId);
            else addable.Add(deckId);
        }

        var freeSlots = Math.Max(0, limits.StudyDecks - deckCount);
        var stoppedAtCap = addable.Count > freeSlots;
        var toAdd = addable.Take(freeSlots).ToList();

        var newRows = new List<UserStudyDeck>();
        if (toAdd.Count > 0)
        {
            var template = new AddStudyDeckRequest
            {
                DeckType = StudyDeckType.MediaDeck,
                DownloadType = (int)DeckDownloadType.OccurrenceCount,
                Order = (int)DeckOrder.DeckFrequency,
                MinOccurrences = request.MinOccurrences
            };

            var sortOrder = await GetMaxStudyDeckSortOrder(userId) + 1;
            foreach (var deckId in toAdd)
            {
                template.DeckId = deckId;
                var row = CreateStudyDeck(userId, template, sortOrder++);
                newRows.Add(row);
                userContext.UserStudyDecks.Add(row);
            }
        }

        // The plan set is what was added plus what was already in the list; decks cut by the cap are outside it.
        var toAddSet = toAdd.ToHashSet();
        var skippedSet = skipped.ToHashSet();
        var planIds = requestedIds.Where(id => toAddSet.Contains(id) || skippedSet.Contains(id)).ToList();
        var planIdSet = planIds.ToHashSet();

        // Guarded on the plan set so a batch of only unknown ids can never deactivate or reshuffle the list.
        var deactivateOthers = request.DeactivateOthers && planIds.Count > 0;
        var addToTop = request.AddToTop && planIds.Count > 0;

        List<UserStudyDeck>? existingRows = null;
        if (deactivateOthers || addToTop)
        {
            existingRows = await userContext.UserStudyDecks
                .Where(sd => sd.UserId == userId)
                .OrderBy(sd => sd.SortOrder)
                .ToListAsync();
        }

        if (deactivateOthers)
        {
            foreach (var row in existingRows!)
                row.IsActive = row.DeckId != null && planIdSet.Contains(row.DeckId.Value);
        }

        if (addToTop)
        {
            var existingPlanRows = existingRows!
                .Where(r => r.IsActive && r.DeckId != null && planIdSet.Contains(r.DeckId.Value))
                .ToDictionary(r => r.DeckId!.Value);
            var newRowsByDeck = newRows.ToDictionary(r => r.DeckId!.Value);

            var planBlock = new List<UserStudyDeck>();
            foreach (var deckId in planIds)
            {
                if (newRowsByDeck.TryGetValue(deckId, out var added)) planBlock.Add(added);
                else if (existingPlanRows.TryGetValue(deckId, out var present)) planBlock.Add(present);
            }

            var blockSet = planBlock.ToHashSet();
            var rest = existingRows!.Where(r => r.IsActive && !blockSet.Contains(r));
            var order = 0;
            foreach (var row in planBlock) row.SortOrder = order++;
            foreach (var row in rest) row.SortOrder = order++;
        }

        if (toAdd.Count > 0 || deactivateOthers || addToTop)
        {
            await userContext.SaveChangesAsync();
            await sessionService.BumpStudyOverviewVersion(userId);
            logger.LogInformation("User batch added study decks: Added={Added}, Skipped={Skipped}, DeactivatedOthers={Deactivated}, AddToTop={AddToTop}",
                                  toAdd.Count, skipped.Count, deactivateOthers, addToTop);
        }

        return Results.Ok(new
        {
            added = toAdd,
            skipped,
            notFound,
            stoppedAtCap,
            limit = limits.StudyDecks
        });
    }

    private async Task<(int DeckCount, UserLimits Limits)> GetStudyDeckUsage(string userId)
    {
        var limits = await userLimits.GetLimitsAsync(userId);
        var deckCount = await userContext.UserStudyDecks.CountAsync(sd => sd.UserId == userId && sd.DeckType != StudyDeckType.Smart);
        return (deckCount, limits);
    }

    /// <summary>Inactive decks keep their own ordering space, so only active decks decide where an addition lands.</summary>
    private async Task<int> GetMaxStudyDeckSortOrder(string userId) =>
        await userContext.UserStudyDecks
            .Where(sd => sd.UserId == userId && sd.IsActive)
            .MaxAsync(sd => (int?)sd.SortOrder) ?? -1;

    private static UserStudyDeck CreateStudyDeck(string userId, AddStudyDeckRequest request, int sortOrder)
    {
        var deck = new UserStudyDeck
        {
            UserId = userId,
            DeckType = request.DeckType,
            Name = request.Name?.Trim() ?? "",
            Description = request.Description?.Trim(),
            DeckId = request.DeckType is StudyDeckType.MediaGroup or StudyDeckType.KanjiDynamic ? null : request.DeckId,
            GroupKind = request.DeckType == StudyDeckType.MediaGroup ? request.GroupKind : null,
            GroupId = request.DeckType == StudyDeckType.MediaGroup ? request.GroupId : null,
            GroupMediaTypes = request.DeckType == StudyDeckType.MediaGroup ? StudyDeckGroupFilter.Serialize(request.GroupMediaTypes) : null,
            GroupExcludedDeckIds = request.DeckType == StudyDeckType.MediaGroup ? StudyDeckGroupFilter.Serialize(request.GroupExcludedDeckIds) : null,
            SortOrder = sortOrder,
            DownloadType = request.DownloadType,
            Order = request.Order,
            MinFrequency = request.MinFrequency,
            MaxFrequency = request.MaxFrequency,
            TargetPercentage = request.TargetPercentage,
            StartFromKnown = request.StartFromKnown,
            MinOccurrences = request.MinOccurrences,
            MaxOccurrences = request.MaxOccurrences,
            ExcludeKana = request.ExcludeKana,
            MinGlobalFrequency = request.MinGlobalFrequency,
            MaxGlobalFrequency = request.MaxGlobalFrequency,
            PosFilter = request.PosFilter,
            FrequencyMediaType = request.DeckType == StudyDeckType.GlobalDynamic ? (MediaType?)request.FrequencyMediaType : null,
            FrequencyListId = request.DeckType == StudyDeckType.GlobalDynamic ? request.FrequencyListId : null,
            CreatedAt = DateTime.UtcNow
        };
        if (request.DeckType == StudyDeckType.KanjiDynamic)
            ApplyKanjiDeckChange(deck, KanjiDeckChange.Of(request));
        return deck;
    }

    [HttpPut("study-decks/{id:int}")]
    [SwaggerOperation(Summary = "Update study deck filters")]
    public async Task<IResult> UpdateStudyDeck(int id, UpdateStudyDeckRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var studyDeck = await userContext.UserStudyDecks
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return Results.NotFound();
        if (studyDeck.DeckType == StudyDeckType.Smart)
            return Results.BadRequest("The Smart Deck has its own settings.");

        if (studyDeck.DeckType.DrawsFromDecks() && request.MaxFrequency > 0 && request.MinFrequency > request.MaxFrequency)
            return Results.BadRequest("MinFrequency cannot exceed MaxFrequency.");

        if (studyDeck.DeckType == StudyDeckType.MediaGroup)
        {
            if (StudyDeckWordSources.GroupOf(studyDeck) is not { } group)
                return Results.NotFound("Media group not found.");

            var groupError = await ValidateGroupFilter(group, request.GroupMediaTypes, request.GroupExcludedDeckIds);
            if (groupError != null) return groupError;
        }

        if (studyDeck.DeckType == StudyDeckType.GlobalDynamic)
        {
            if (request.MaxGlobalFrequency > 0 && request.MinGlobalFrequency > request.MaxGlobalFrequency)
                return Results.BadRequest("MinGlobalFrequency cannot exceed MaxGlobalFrequency.");

            var sourceError = await ValidateFrequencySource(userId, request.FrequencyMediaType, request.FrequencyListId);
            if (sourceError != null) return sourceError;
        }

        if (studyDeck.DeckType == StudyDeckType.KanjiDynamic)
        {
            ApplyKanjiDeckChange(studyDeck, KanjiDeckChange.Of(request));
            var kanjiError = await ValidateKanjiDeck(studyDeck);
            if (kanjiError != null) return kanjiError;
        }

        if (!IsValidPosFilter(request.PosFilter))
            return Results.BadRequest("PosFilter must be a valid JSON array of strings.");

        if (request.Order == (int)DeckOrder.SentenceUnlock && studyDeck.Order != request.Order)
        {
            var orderError = await ValidateSentenceUnlockOrder(userId, studyDeck.DeckType);
            if (orderError != null) return orderError;
        }

        if (request.Name != null) studyDeck.Name = request.Name.Trim();
        if (request.Description != null) studyDeck.Description = request.Description.Trim();

        if (studyDeck.DeckType.DrawsFromDecks())
        {
            studyDeck.DownloadType = request.DownloadType ?? studyDeck.DownloadType;
            studyDeck.Order = request.Order ?? studyDeck.Order;
            studyDeck.MinFrequency = request.MinFrequency;
            studyDeck.MaxFrequency = request.MaxFrequency;
            studyDeck.TargetPercentage = request.TargetPercentage;
            studyDeck.StartFromKnown = request.StartFromKnown;
            studyDeck.MinOccurrences = request.MinOccurrences;
            studyDeck.MaxOccurrences = request.MaxOccurrences;
            studyDeck.PosFilter = request.PosFilter;
            studyDeck.ExcludeKana = request.ExcludeKana;

            if (studyDeck.DeckType == StudyDeckType.MediaGroup)
            {
                studyDeck.GroupMediaTypes = StudyDeckGroupFilter.Serialize(request.GroupMediaTypes);
                studyDeck.GroupExcludedDeckIds = StudyDeckGroupFilter.Serialize(request.GroupExcludedDeckIds);
            }
        }
        else if (studyDeck.DeckType == StudyDeckType.GlobalDynamic)
        {
            studyDeck.Order = request.Order ?? studyDeck.Order;
            studyDeck.MinGlobalFrequency = request.MinGlobalFrequency;
            studyDeck.MaxGlobalFrequency = request.MaxGlobalFrequency;
            studyDeck.ExcludeKana = request.ExcludeKana;
            studyDeck.PosFilter = request.PosFilter;
            studyDeck.FrequencyMediaType = (MediaType?)request.FrequencyMediaType;
            studyDeck.FrequencyListId = request.FrequencyListId;
        }
        else if (studyDeck.DeckType == StudyDeckType.StaticWordList)
        {
            studyDeck.Order = request.Order ?? studyDeck.Order;
            studyDeck.ExcludeKana = request.ExcludeKana;
        }

        await userContext.SaveChangesAsync();
        await sessionService.BumpStudyOverviewVersion(userId);
        await deckMembership.Invalidate(userId, studyDeck.UserStudyDeckId);

        return Results.Ok(new { success = true });
    }

    [HttpDelete("study-decks/{id:int}")]
    [SwaggerOperation(Summary = "Remove a study deck (keeps existing cards)")]
    public async Task<IResult> RemoveStudyDeck(int id)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var studyDeck = await userContext.UserStudyDecks
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return Results.NotFound();

        if (studyDeck.DeckType == StudyDeckType.Smart)
        {
            await ForgetSmartDeck(userId, studyDeck);
        }
        else
        {
            userContext.UserStudyDecks.Remove(studyDeck);
            await userContext.SaveChangesAsync();
        }
        await sessionService.BumpStudyOverviewVersion(userId);
        await deckMembership.Invalidate(userId, studyDeck.UserStudyDeckId);

        logger.LogInformation("User removed study deck: UserStudyDeckId={UserStudyDeckId}", studyDeck.UserStudyDeckId);
        return Results.Ok(new { success = true });
    }

    [HttpPut("study-decks/reorder")]
    [SwaggerOperation(Summary = "Reorder study decks")]
    public async Task<IResult> ReorderStudyDecks(ReorderStudyDecksRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (request.Items.Count == 0)
            return Results.BadRequest("Items cannot be empty.");

        if (request.Items.Select(i => i.UserStudyDeckId).Distinct().Count() != request.Items.Count)
            return Results.BadRequest("Duplicate UserStudyDeckId values.");

        var activeItems = request.Items.Where(i => i.IsActive).ToList();
        var inactiveItems = request.Items.Where(i => !i.IsActive).ToList();
        if (activeItems.Select(i => i.SortOrder).Distinct().Count() != activeItems.Count)
            return Results.BadRequest("Duplicate SortOrder values in active decks.");
        if (inactiveItems.Select(i => i.SortOrder).Distinct().Count() != inactiveItems.Count)
            return Results.BadRequest("Duplicate SortOrder values in inactive decks.");

        var ids = request.Items.Select(i => i.UserStudyDeckId).ToList();
        var decks = await userContext.UserStudyDecks
            .Where(sd => sd.UserId == userId && ids.Contains(sd.UserStudyDeckId))
            .ToListAsync();

        var canRunSmartDeck = !decks.Any(d => d.DeckType == StudyDeckType.Smart) || (await userLimits.GetLimitsAsync(userId)).IsPlus;
        var deckMap = decks.ToDictionary(d => d.UserStudyDeckId);
        foreach (var item in request.Items)
        {
            if (deckMap.TryGetValue(item.UserStudyDeckId, out var deck))
            {
                deck.SortOrder = item.SortOrder;
                deck.IsActive = item.IsActive && (canRunSmartDeck || deck.DeckType != StudyDeckType.Smart);
            }
        }

        await userContext.SaveChangesAsync();
        await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(new
        {
            success = true,
            items = decks.Select(d => new { d.UserStudyDeckId, d.SortOrder, d.IsActive }).ToList(),
        });
    }

    [HttpPost("study-decks/{id:int}/words")]
    [SwaggerOperation(Summary = "Add a single word to a static deck")]
    public async Task<IResult> AddDeckWord(int id, AddDeckWordRequest request)
    {
        var (studyDeck, error) = await GetStaticDeckForUser(id, "added");
        if (error != null) return error;

        var userId = currentUserService.UserId!;
        await using var transaction = await userContext.Database.BeginTransactionAsync();

        var limitError = await ValidateWordLimits(userId, id, 1);
        if (limitError != null) return Results.BadRequest(limitError);

        var wordFormExists = await context.WordForms
            .AnyAsync(wf => wf.WordId == request.WordId && wf.ReadingIndex == request.ReadingIndex);
        if (!wordFormExists)
            return Results.BadRequest("The specified word and reading index do not exist.");

        var existing = await userContext.UserStudyDeckWords
            .FirstOrDefaultAsync(w => w.UserStudyDeckId == id && w.WordId == request.WordId && w.ReadingIndex == request.ReadingIndex);
        if (existing != null)
        {
            existing.Occurrences += Math.Max(1, request.Occurrences);
        }
        else
        {
            var maxSort = await userContext.UserStudyDeckWords
                .Where(w => w.UserStudyDeckId == id)
                .MaxAsync(w => (int?)w.SortOrder) ?? -1;

            userContext.UserStudyDeckWords.Add(new UserStudyDeckWord
            {
                UserStudyDeckId = id,
                WordId = request.WordId,
                ReadingIndex = request.ReadingIndex,
                Occurrences = Math.Max(1, request.Occurrences),
                SortOrder = maxSort + 1
            });
        }

        bool? sentenceStored = null;
        var sentenceLimitReached = false;

        if (request.Sentence is { Length: > 0 })
        {
            sentenceStored = false;

            if (request.Sentence.Length <= 150 && SentenceMarkerRegex.IsMatch(request.Sentence))
            {
                var sortOrders = await userContext.UserExampleSentences
                    .Where(e => e.UserId == userId && e.WordId == request.WordId && e.ReadingIndex == request.ReadingIndex)
                    .Select(e => (int)e.SortOrder)
                    .ToListAsync();
                var sentenceCount = sortOrders.Count;

                var limits = await userLimits.GetLimitsAsync(userId);
                sentenceLimitReached = sentenceCount >= limits.CustomSentencesPerWord;

                if (!sentenceLimitReached)
                {
                    userContext.UserExampleSentences.Add(new UserExampleSentence
                    {
                        UserId = userId,
                        WordId = request.WordId,
                        ReadingIndex = (byte)request.ReadingIndex,
                        Text = request.Sentence,
                        Source = request.Source?.Length > 150 ? request.Source[..150] : request.Source,
                        SortOrder = (byte)(sortOrders.DefaultIfEmpty(-1).Max() + 1)
                    });
                    sentenceStored = true;
                }
            }
        }

        try
        {
            await userContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (existing == null && ex.IsUniqueViolation())
        {
            // A concurrent add of the same word committed first.
            return Results.Conflict("This word was just added to the deck.");
        }

        await transaction.CommitAsync();
        await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(new { success = true, sentenceStored, sentenceLimitReached });
    }

    [HttpPost("study-decks/{id:int}/words/batch")]
    [SwaggerOperation(Summary = "Add multiple words to a static deck")]
    public async Task<IResult> BatchAddDeckWords(int id, BatchAddDeckWordsRequest request)
    {
        if (request.Words.Count == 0)
            return Results.BadRequest("No words provided.");
        if (request.Words.Count > 10_000)
            return Results.BadRequest("Maximum of 10,000 words per batch.");

        var (studyDeck, error) = await GetStaticDeckForUser(id, "added");
        if (error != null) return error;

        var userId = currentUserService.UserId!;
        await using var transaction = await userContext.Database.BeginTransactionAsync();

        var limitError = await ValidateWordLimits(userId, id, request.Words.Count);
        if (limitError != null) return Results.BadRequest(limitError);

        var requestedWordIds = request.Words.Select(w => w.WordId).Distinct().ToList();
        var validKeys = await context.WordForms
            .Where(wf => requestedWordIds.Contains(wf.WordId))
            .Select(wf => WordFormHelper.EncodeWordKey(wf.WordId, wf.ReadingIndex))
            .ToListAsync();
        var validKeySet = validKeys.ToHashSet();

        var existingWords = await userContext.UserStudyDeckWords
            .Where(w => w.UserStudyDeckId == id && requestedWordIds.Contains(w.WordId))
            .ToListAsync();
        var existingMap = existingWords.ToDictionary(w => WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex));

        var maxSort = await userContext.UserStudyDeckWords
            .Where(w => w.UserStudyDeckId == id)
            .MaxAsync(w => (int?)w.SortOrder) ?? -1;

        var sentenceWordIds = request.Words
            .Where(w => w.Sentence is { Length: > 0 })
            .Select(w => w.WordId).Distinct().ToList();
        var sentenceSlots = new Dictionary<long, (int Count, int NextSort)>();
        var sentenceLimit = 0;
        if (sentenceWordIds.Count > 0)
        {
            sentenceLimit = (await userLimits.GetLimitsAsync(userId)).CustomSentencesPerWord;
            sentenceSlots = (await userContext.UserExampleSentences
                    .Where(e => e.UserId == userId && sentenceWordIds.Contains(e.WordId))
                    .Select(e => new { e.WordId, e.ReadingIndex, e.SortOrder })
                    .ToListAsync())
                .GroupBy(e => WordFormHelper.EncodeWordKey(e.WordId, e.ReadingIndex))
                .ToDictionary(g => g.Key, g => (g.Count(), g.Max(e => (int)e.SortOrder) + 1));
        }

        var added = 0;
        var updated = 0;
        var sentencesStored = 0;
        var sentencesSkipped = 0;
        var seen = new HashSet<long>();
        foreach (var word in request.Words)
        {
            var key = WordFormHelper.EncodeWordKey(word.WordId, word.ReadingIndex);
            if (!validKeySet.Contains(key)) continue;
            if (!seen.Add(key)) continue;

            if (existingMap.TryGetValue(key, out var existing))
            {
                existing.Occurrences += Math.Max(1, word.Occurrences);
                updated++;
            }
            else
            {
                existingMap[key] = new UserStudyDeckWord();
                userContext.UserStudyDeckWords.Add(new UserStudyDeckWord
                {
                    UserStudyDeckId = id,
                    WordId = word.WordId,
                    ReadingIndex = word.ReadingIndex,
                    Occurrences = Math.Max(1, word.Occurrences),
                    SortOrder = ++maxSort
                });
                added++;
            }

            if (word.Sentence is { Length: > 0 } sentence)
            {
                var (sentenceCount, nextSort) = sentenceSlots.GetValueOrDefault(key);
                if (sentence.Length <= 150 && SentenceMarkerRegex.IsMatch(sentence) && sentenceCount < sentenceLimit)
                {
                    userContext.UserExampleSentences.Add(new UserExampleSentence
                    {
                        UserId = userId,
                        WordId = word.WordId,
                        ReadingIndex = (byte)word.ReadingIndex,
                        Text = sentence,
                        Source = word.Source?.Length > 150 ? word.Source[..150] : word.Source,
                        SortOrder = (byte)nextSort
                    });
                    sentenceSlots[key] = (sentenceCount + 1, nextSort + 1);
                    sentencesStored++;
                }
                else
                {
                    sentencesSkipped++;
                }
            }
        }

        if (added > 0 || updated > 0)
            await userContext.SaveChangesAsync();
        await transaction.CommitAsync();
        if (added > 0 || updated > 0)
            await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(new { added, updated, sentencesStored, sentencesSkipped });
    }

    [HttpPost("study-decks/{id:int}/words/batch-delete")]
    [SwaggerOperation(Summary = "Remove multiple words from a static deck")]
    public async Task<IResult> BatchRemoveDeckWords(int id, BatchRemoveDeckWordsRequest request)
    {
        if (request.Words.Count == 0)
            return Results.BadRequest("No words provided.");
        if (request.Words.Count > 10_000)
            return Results.BadRequest("Maximum of 10,000 words per batch.");

        var (_, error) = await GetStaticDeckForUser(id, "removed from");
        if (error != null) return error;

        var userId = currentUserService.UserId!;
        var requestedKeys = request.Words.Select(w => WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex)).ToHashSet();
        var requestedWordIds = request.Words.Select(w => w.WordId).Distinct().ToList();
        var words = (await userContext.UserStudyDeckWords
                .Where(w => w.UserStudyDeckId == id && requestedWordIds.Contains(w.WordId))
                .ToListAsync())
            .Where(w => requestedKeys.Contains(WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex)))
            .ToList();

        if (words.Count > 0)
        {
            userContext.UserStudyDeckWords.RemoveRange(words);
            await userContext.SaveChangesAsync();
            await sessionService.BumpStudyOverviewVersion(userId);
        }

        return Results.Ok(new { removed = words.Count });
    }

    [HttpGet("study-decks/{id:int}/word-keys")]
    [SwaggerOperation(Summary = "Get all word keys (wordId + readingIndex) in a static deck")]
    public async Task<IResult> GetDeckWordKeys(int id)
    {
        var (_, error) = await GetStaticDeckForUser(id, "viewed");
        if (error != null) return error;

        var keys = await userContext.UserStudyDeckWords
            .Where(w => w.UserStudyDeckId == id)
            .Select(w => new { w.WordId, w.ReadingIndex })
            .ToListAsync();

        return Results.Ok(keys);
    }

    [HttpDelete("study-decks/{id:int}/words/{wordId:int}/{readingIndex:int}")]
    [SwaggerOperation(Summary = "Remove a word from a static deck")]
    public async Task<IResult> RemoveDeckWord(int id, int wordId, int readingIndex)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var (_, error) = await GetStaticDeckForUser(id, "removed from");
        if (error != null) return error;

        var word = await userContext.UserStudyDeckWords
            .FirstOrDefaultAsync(w => w.UserStudyDeckId == id && w.WordId == wordId && w.ReadingIndex == (short)readingIndex);
        if (word == null) return Results.NotFound("Word not found in deck.");

        userContext.UserStudyDeckWords.Remove(word);
        await userContext.SaveChangesAsync();
        await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(new { success = true });
    }

    [HttpPatch("study-decks/{id:int}/words/{wordId:int}/{readingIndex:int}")]
    [SwaggerOperation(Summary = "Update word occurrences in a static deck")]
    public async Task<IResult> UpdateDeckWord(int id, int wordId, int readingIndex, UpdateDeckWordRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var (_, error) = await GetStaticDeckForUser(id, "updated");
        if (error != null) return error;

        var word = await userContext.UserStudyDeckWords
            .FirstOrDefaultAsync(w => w.UserStudyDeckId == id && w.WordId == wordId && w.ReadingIndex == (short)readingIndex);
        if (word == null) return Results.NotFound("Word not found in deck.");

        word.Occurrences = Math.Max(1, request.Occurrences);
        await userContext.SaveChangesAsync();
        await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(new { success = true });
    }

    [HttpGet("study-decks/{id:int}/words")]
    [SwaggerOperation(Summary = "List words in a static deck with full JMDict details")]
    [ProducesResponseType(typeof(PaginatedResponse<StaticDeckWordsResponse>), StatusCodes.Status200OK)]
    public async Task<IResult> GetDeckWords(int id, int? offset = 0, string? sort = "importOrder", SortOrder sortOrder = SortOrder.Ascending, string? search = null)
    {
        const int pageSize = 100;
        if (offset < 0) return Results.BadRequest("Offset cannot be negative.");
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var studyDeck = await userContext.UserStudyDecks
            .AsNoTracking()
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return Results.NotFound();
        if (!studyDeck.DeckType.HasMaterialisedWords())
            return Results.BadRequest("Only static word list decks support word listing.");

        var query = userContext.UserStudyDeckWords
            .AsNoTracking()
            .Where(w => w.UserStudyDeckId == id);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var searchTerm = search.Trim();
            var deckWordIds = await query.Select(w => w.WordId).Distinct().ToListAsync();

            var matchingWordIds = await context.WordForms
                .AsNoTracking()
                .Where(f => deckWordIds.Contains(f.WordId) && f.Text.Contains(searchTerm))
                .Select(f => f.WordId)
                .Distinct()
                .ToListAsync();

            if (!SearchHelper.ContainsJapanese(searchTerm))
            {
                var likePattern = $"%{searchTerm}%";
                var matchingByMeaning = await context.Definitions
                    .AsNoTracking()
                    .Where(d => deckWordIds.Contains(d.WordId)
                                && d.EnglishMeanings.Any(m => EF.Functions.ILike(m, likePattern)))
                    .Select(d => d.WordId)
                    .Distinct()
                    .ToListAsync();
                matchingWordIds = matchingWordIds.Union(matchingByMeaning).ToList();
            }

            var matchSet = matchingWordIds.ToHashSet();
            query = query.Where(w => matchSet.Contains(w.WordId));
        }

        var totalCount = await query.CountAsync();

        var desc = sortOrder == SortOrder.Descending;

        List<UserStudyDeckWord> pageWords;
        if (sort == "frequency")
        {
            var allWordIds = await query.Select(w => w.WordId).Distinct().ToListAsync();
            var freqLookup = await context.WordFormFrequencies
                .AsNoTracking()
                .Where(f => allWordIds.Contains(f.WordId))
                .GroupBy(f => f.WordId)
                .Select(g => new { WordId = g.Key, MinRank = g.Min(f => f.FrequencyRank) })
                .ToDictionaryAsync(x => x.WordId, x => x.MinRank);

            var allWords = await query.ToListAsync();
            var sorted = desc
                ? allWords.OrderByDescending(w => freqLookup.GetValueOrDefault(w.WordId, int.MaxValue)).ThenBy(w => w.SortOrder)
                : allWords.OrderBy(w => freqLookup.GetValueOrDefault(w.WordId, int.MaxValue)).ThenBy(w => w.SortOrder);

            pageWords = sorted
                .Skip(offset ?? 0)
                .Take(pageSize)
                .ToList();
        }
        else if (sort == "occurrences")
        {
            var ordered = desc
                ? query.OrderByDescending(w => w.Occurrences).ThenBy(w => w.SortOrder)
                : query.OrderBy(w => w.Occurrences).ThenBy(w => w.SortOrder);
            pageWords = await ordered
                .Skip(offset ?? 0)
                .Take(pageSize)
                .ToListAsync();
        }
        else
        {
            var ordered = desc
                ? query.OrderByDescending(w => w.SortOrder)
                : query.OrderBy(w => w.SortOrder);
            pageWords = await ordered
                .Skip(offset ?? 0)
                .Take(pageSize)
                .ToListAsync();
        }

        var pageWordIds = pageWords.Select(w => w.WordId).Distinct().ToList();

        var words = await context.JMDictWords
            .AsNoTracking()
            .Include(w => w.Definitions.OrderBy(d => d.SenseIndex))
            .Where(w => pageWordIds.Contains(w.WordId))
            .ToListAsync();

        var wordForms = await context.WordForms
            .AsNoTracking()
            .Where(wf => pageWordIds.Contains(wf.WordId))
            .ToListAsync();
        RubyTextHelper.EnrichForms(wordForms);

        var formsByWord = wordForms.GroupBy(f => f.WordId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var frequencies = await context.WordFormFrequencies
            .AsNoTracking()
            .Where(f => pageWordIds.Contains(f.WordId))
            .ToListAsync();

        var freqByWordReading = frequencies
            .ToDictionary(f => (f.WordId, f.ReadingIndex));

        // Form selection above stays on the global ranking; only the rank each row shows follows the account default.
        var scopedFreqs = await frequencySource.LoadFrequencies(context, pageWordIds);

        var wordDict = words.ToDictionary(w => w.WordId);

        var dtos = pageWords.Select(pw =>
        {
            if (!wordDict.TryGetValue(pw.WordId, out var w)) return null;
            if (!formsByWord.TryGetValue(pw.WordId, out var forms) || forms.Count == 0) return null;

            var bestForm = forms.FirstOrDefault(f => f.ReadingIndex == pw.ReadingIndex)
                           ?? forms.OrderBy(f => f.ReadingIndex).First();

            var firstDef = w.Definitions
                .Where(d => d.EnglishMeanings.Count > 0)
                .OrderBy(d => d.SenseIndex)
                .FirstOrDefault();

            string? primaryKanjiText = null;
            if (bestForm.FormType == JmDictFormType.KanaForm)
            {
                var kanjiForm = forms
                    .Where(f => f.FormType == JmDictFormType.KanjiForm && !f.IsSearchOnly)
                    .OrderByDescending(f => freqByWordReading.GetValueOrDefault((w.WordId, f.ReadingIndex))?.FrequencyRank != null ? 1 : 0)
                    .ThenBy(f => freqByWordReading.GetValueOrDefault((w.WordId, f.ReadingIndex))?.FrequencyRank ?? int.MaxValue)
                    .ThenBy(f => f.ReadingIndex)
                    .FirstOrDefault();
                if (kanjiForm != null)
                    primaryKanjiText = kanjiForm.RubyText;
            }

            return new StaticDeckWordDto
            {
                WordId = w.WordId,
                ReadingIndex = (byte)bestForm.ReadingIndex,
                Text = bestForm.Text,
                RubyText = bestForm.RubyText,
                PrimaryKanjiText = primaryKanjiText,
                PartsOfSpeech = w.PartsOfSpeech,
                Meanings = firstDef?.EnglishMeanings ?? [],
                FrequencyRank = scopedFreqs.Rank(pw.WordId, bestForm.ReadingIndex) is var scopedRank && scopedRank > 0
                    ? scopedRank
                    : int.MaxValue,
                Occurrences = pw.Occurrences,
                DeckSortOrder = pw.SortOrder
            };
        }).Where(e => e != null).Cast<StaticDeckWordDto>().ToList();

        var response = new StaticDeckWordsResponse
        {
            DeckName = studyDeck.Name,
            Words = dtos
        };

        return Results.Ok(new PaginatedResponse<StaticDeckWordsResponse>(response, totalCount, pageSize, offset ?? 0));
    }

    [HttpGet("study-decks/{id:int}/vocabulary")]
    [SwaggerOperation(Summary = "Browse study deck vocabulary with full word details")]
    [ProducesResponseType(typeof(PaginatedResponse<List<WordDto>>), StatusCodes.Status200OK)]
    public async Task<IResult> GetStudyDeckVocabulary(
        int id,
        [FromQuery] int offset = 0,
        [FromQuery] string sortBy = "",
        [FromQuery] SortOrder sortOrder = SortOrder.Ascending,
        [FromQuery] string displayFilter = "all",
        [FromQuery] string? suspended = null,
        [FromQuery] string? redundant = null,
        [FromQuery] string? search = null,
        [FromQuery] string? pos = null,
        [FromQuery] string? excludePos = null,
        [FromQuery] bool hideKanaOnly = false,
        [FromQuery] int limit = 100)
    {
        int pageSize = Math.Clamp(limit, 1, 200);
        if (offset < 0) return Results.BadRequest("Offset cannot be negative.");

        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var studyDeck = await userContext.UserStudyDecks
            .AsNoTracking()
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return Results.NotFound();

        List<(int WordId, short ReadingIndex, int Occurrences)> allItems;

        switch (studyDeck.DeckType)
        {
            case StudyDeckType.MediaDeck:
            case StudyDeckType.MediaGroup:
            {
                if (studyDeck.DeckType == StudyDeckType.MediaDeck && studyDeck.DeckId == null)
                    return Results.BadRequest("Media deck not linked.");

                var source = await wordSources.ResolveAsync(studyDeck) ?? DeckWordSource.Merged([]);
                var query = deckWordResolver.QuerySource(source);

                if (!string.IsNullOrEmpty(studyDeck.PosFilter))
                {
                    var posTags = JsonSerializer.Deserialize<string[]>(studyDeck.PosFilter);
                    if (posTags is { Length: > 0 })
                    {
                        var wordIdsWithPos = context.JMDictWords.AsNoTracking()
                            .Where(w => w.PartsOfSpeech.Any(p => posTags.Contains(p)));
                        query = query.Where(dw => wordIdsWithPos.Any(w => w.WordId == dw.WordId));
                    }
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var searchIds = await SearchHelper.ResolveSearchWordIds(context, search);
                    query = query.Where(dw => searchIds.Contains(dw.WordId));
                }

                switch ((DeckDownloadType)studyDeck.DownloadType)
                {
                    case DeckDownloadType.TopGlobalFrequency:
                        query = query.Where(dw => context.WordFormFrequencies
                            .Any(wff => wff.WordId == dw.WordId && wff.ReadingIndex == (short)dw.ReadingIndex &&
                                        wff.FrequencyRank >= studyDeck.MinFrequency && wff.FrequencyRank <= studyDeck.MaxFrequency));
                        break;
                    case DeckDownloadType.TopDeckFrequency:
                    {
                        var rangeIds = await deckWordResolver.QuerySource(source)
                            .OrderByDescending(dw => dw.Occurrences)
                            .ThenBy(dw => context.WordFormFrequencies
                                                 .Where(wff => wff.WordId == dw.WordId
                                                               && wff.ReadingIndex == (short)dw.ReadingIndex
                                                               && wff.FrequencyRank > 0)
                                                 .Select(wff => (int?)wff.FrequencyRank)
                                                 .FirstOrDefault() ?? int.MaxValue)
                            .ThenBy(dw => dw.DeckWordId)
                            .Skip(studyDeck.MinFrequency)
                            .Take(studyDeck.MaxFrequency - studyDeck.MinFrequency)
                            .Select(dw => dw.DeckWordId)
                            .ToListAsync();
                        query = query.Where(dw => rangeIds.Contains(dw.DeckWordId));
                        break;
                    }
                    case DeckDownloadType.TopChronological:
                    {
                        var rangeIds = await deckWordResolver.QuerySource(source)
                            .OrderBy(dw => dw.DeckWordId)
                            .Skip(studyDeck.MinFrequency)
                            .Take(studyDeck.MaxFrequency - studyDeck.MinFrequency)
                            .Select(dw => dw.DeckWordId)
                            .ToListAsync();
                        query = query.Where(dw => rangeIds.Contains(dw.DeckWordId));
                        break;
                    }
                    case DeckDownloadType.OccurrenceCount:
                        if (studyDeck.MinOccurrences.HasValue)
                            query = query.Where(dw => dw.Occurrences >= studyDeck.MinOccurrences.Value);
                        if (studyDeck.MaxOccurrences.HasValue)
                            query = query.Where(dw => dw.Occurrences <= studyDeck.MaxOccurrences.Value);
                        break;
                }

                var sortScope = sortBy == "globalFreq" ? await frequencySource.Resolve(userId) : default;

                IOrderedQueryable<DeckWord> sorted = sortBy switch
                {
                    // The study order starts from deck frequency; ranked words are moved ahead once the list is filtered.
                    "sentenceUnlock" => query.OrderByDescending(d => d.Occurrences).ThenBy(d => d.DeckWordId),
                    "deckFreq" => sortOrder == SortOrder.Ascending
                        ? query.OrderByDescending(d => d.Occurrences).ThenBy(d => d.DeckWordId)
                        : query.OrderBy(d => d.Occurrences).ThenBy(d => d.DeckWordId),
                    "globalFreq" when !sortScope.IsGlobal => query.OrderBy(d => d.DeckWordId),
                    "globalFreq" => sortOrder == SortOrder.Ascending
                        ? query.OrderBy(d => context.WordFormFrequencies
                            .Where(wff => wff.WordId == d.WordId && wff.ReadingIndex == (short)d.ReadingIndex)
                            .Select(wff => wff.FrequencyRank)
                            .FirstOrDefault()).ThenBy(d => d.DeckWordId)
                        : query.OrderByDescending(d => context.WordFormFrequencies
                            .Where(wff => wff.WordId == d.WordId && wff.ReadingIndex == (short)d.ReadingIndex)
                            .Select(wff => wff.FrequencyRank)
                            .FirstOrDefault()).ThenBy(d => d.DeckWordId),
                    _ => sortOrder == SortOrder.Ascending
                        ? query.OrderBy(d => d.DeckWordId)
                        : query.OrderByDescending(d => d.DeckWordId),
                };

                var mediaDeckItems = await sorted
                    .Select(d => new { d.WordId, ReadingIndex = (short)d.ReadingIndex, d.Occurrences })
                    .ToListAsync();
                allItems = mediaDeckItems.Select(d => (d.WordId, d.ReadingIndex, d.Occurrences)).ToList();
                if (!sortScope.IsGlobal)
                    allItems = await SortByFrequency(allItems, sortScope, sortOrder);

                if ((DeckDownloadType)studyDeck.DownloadType == DeckDownloadType.TargetCoverage && studyDeck.TargetPercentage.HasValue)
                {
                    var (_, targetKeys) = await deckWordResolver.CountTargetCoverageWords(
                        source, studyDeck.TargetPercentage.Value, false, studyDeck.PosFilter, studyDeck.StartFromKnown);
                    allItems = allItems.Where(i => targetKeys.Contains(WordFormHelper.EncodeWordKey(i.WordId, i.ReadingIndex))).ToList();
                }

                if (studyDeck.ExcludeKana)
                {
                    var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(context, allItems.Select(i => i.WordId).Distinct());
                    if (kanaFormKeys.Count > 0)
                        allItems = allItems.Where(i => !kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(i.WordId, i.ReadingIndex))).ToList();
                }

                if (sortBy == "sentenceUnlock" && studyDeck.DeckId.HasValue)
                {
                    allItems = await sentenceUnlockOrder.OrderAsync(studyDeck.DeckId.Value, allItems, i => (i.WordId, (byte)i.ReadingIndex));
                    if (sortOrder == SortOrder.Descending) allItems.Reverse();
                }

                break;
            }

            case StudyDeckType.GlobalDynamic:
            {
                var scope = FrequencyScope.From(studyDeck);
                if (!scope.IsGlobal)
                {
                    var scoped = await deckWordResolver.ResolveGlobalDynamicWords(
                        studyDeck.MinGlobalFrequency, studyDeck.MaxGlobalFrequency, studyDeck.PosFilter,
                        studyDeck.ExcludeKana, false, false, scope);

                    IEnumerable<ResolvedWord> scopedWords = scoped.Words;
                    if (!string.IsNullOrWhiteSpace(search))
                    {
                        var scopedSearchIds = (await SearchHelper.ResolveSearchWordIds(context, search)).ToHashSet();
                        scopedWords = scopedWords.Where(w => scopedSearchIds.Contains(w.WordId));
                    }

                    scopedWords = sortOrder == SortOrder.Ascending
                        ? scopedWords.OrderBy(w => w.SortOrder)
                        : scopedWords.OrderByDescending(w => w.SortOrder);

                    allItems = scopedWords.Select(w => (w.WordId, (short)w.ReadingIndex, 1)).ToList();
                    break;
                }

                var freqQuery = context.WordFormFrequencies.AsNoTracking().AsQueryable();
                if (studyDeck.MinGlobalFrequency.HasValue)
                    freqQuery = freqQuery.Where(wff => wff.FrequencyRank >= studyDeck.MinGlobalFrequency.Value);
                if (studyDeck.MaxGlobalFrequency.HasValue)
                    freqQuery = freqQuery.Where(wff => wff.FrequencyRank <= studyDeck.MaxGlobalFrequency.Value);

                if (!string.IsNullOrEmpty(studyDeck.PosFilter))
                {
                    var posTags = JsonSerializer.Deserialize<string[]>(studyDeck.PosFilter);
                    if (posTags is { Length: > 0 })
                    {
                        var wordIdsWithPos = context.JMDictWords.AsNoTracking()
                            .Where(w => w.PartsOfSpeech.Any(p => posTags.Contains(p)));
                        freqQuery = freqQuery.Where(wff => wordIdsWithPos.Any(w => w.WordId == wff.WordId));
                    }
                }

                if (studyDeck.ExcludeKana)
                    freqQuery = freqQuery.Where(wff => context.WordForms
                        .Any(wf => wf.WordId == wff.WordId && wf.ReadingIndex == wff.ReadingIndex && wf.FormType != JmDictFormType.KanaForm));

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var searchIds = await SearchHelper.ResolveSearchWordIds(context, search);
                    freqQuery = freqQuery.Where(wff => searchIds.Contains(wff.WordId));
                }

                var freqSorted = sortOrder == SortOrder.Ascending
                    ? freqQuery.OrderBy(wff => wff.FrequencyRank)
                    : freqQuery.OrderByDescending(wff => wff.FrequencyRank);

                var globalItems = await freqSorted
                    .Select(wff => new { wff.WordId, wff.ReadingIndex, Occurrences = 1 })
                    .ToListAsync();
                allItems = globalItems.Select(d => (d.WordId, d.ReadingIndex, d.Occurrences)).ToList();

                break;
            }

            case StudyDeckType.StaticWordList:
            case StudyDeckType.Smart:
            {
                var query = userContext.UserStudyDeckWords.AsNoTracking()
                    .Where(w => w.UserStudyDeckId == id);

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var searchIds = await SearchHelper.ResolveSearchWordIds(context, search);
                    var searchSet = searchIds.ToHashSet();
                    query = query.Where(w => searchSet.Contains(w.WordId));
                }

                bool needsInMemorySort = sortBy == "globalFreq";

                var dbSorted = sortBy switch
                {
                    "occurrences" => sortOrder == SortOrder.Ascending
                        ? query.OrderBy(w => w.Occurrences).ThenBy(w => w.SortOrder)
                        : query.OrderByDescending(w => w.Occurrences).ThenBy(w => w.SortOrder),
                    _ => sortOrder == SortOrder.Ascending
                        ? query.OrderBy(w => w.SortOrder)
                        : query.OrderByDescending(w => w.SortOrder),
                };

                var rawItems = await dbSorted
                    .Select(w => new { w.WordId, w.ReadingIndex, w.Occurrences })
                    .ToListAsync();

                allItems = rawItems.Select(d => (d.WordId, d.ReadingIndex, d.Occurrences)).ToList();

                var listSortScope = needsInMemorySort && studyDeck.DeckType == StudyDeckType.StaticWordList
                    ? await frequencySource.Resolve(userId)
                    : default;

                if (needsInMemorySort && !listSortScope.IsGlobal)
                {
                    allItems = await SortByFrequency(allItems, listSortScope, sortOrder);
                }
                else if (needsInMemorySort)
                {
                    var wordIds = allItems.Select(i => i.WordId).Distinct().ToList();
                    var freqMap = await WordFormHelper.LoadWordFormFrequencies(context, wordIds);
                    allItems = (sortOrder == SortOrder.Ascending
                        ? allItems.OrderBy(i => freqMap.TryGetValue((i.WordId, i.ReadingIndex), out var f) ? f.FrequencyRank : int.MaxValue)
                        : allItems.OrderByDescending(i => freqMap.TryGetValue((i.WordId, i.ReadingIndex), out var f) ? f.FrequencyRank : int.MaxValue))
                        .ToList();
                }

                if (studyDeck.ExcludeKana)
                {
                    var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(context, allItems.Select(i => i.WordId).Distinct());
                    if (kanaFormKeys.Count > 0)
                        allItems = allItems.Where(i => !kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(i.WordId, i.ReadingIndex))).ToList();
                }

                break;
            }

            default:
                return Results.BadRequest("Unknown deck type.");
        }

        var posMatchIds = await VocabularyFilterHelper.GetPosFilteredWordIds(
            context, pos, allItems.Select(i => i.WordId));
        if (posMatchIds != null)
            allItems = allItems.Where(i => posMatchIds.Contains(i.WordId)).ToList();

        var posExcludeIds = await VocabularyFilterHelper.GetPosFilteredWordIds(
            context, excludePos, allItems.Select(i => i.WordId));
        if (posExcludeIds != null)
            allItems = allItems.Where(i => !posExcludeIds.Contains(i.WordId)).ToList();

        if (hideKanaOnly)
        {
            var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(context, allItems.Select(i => i.WordId).Distinct());
            if (kanaFormKeys.Count > 0)
                allItems = allItems
                    .Where(i => !kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(i.WordId, i.ReadingIndex)))
                    .ToList();
        }

        var displayFilterSpec = VocabularyDisplayFilter.Parse(displayFilter, suspended, redundant);

        if (currentUserService.IsAuthenticated && displayFilterSpec.IsActive)
        {
            var wordKeys = allItems.Select(i => (i.WordId, (byte)i.ReadingIndex)).ToList();
            var knownStates = await currentUserService.GetKnownWordsState(wordKeys);

            allItems = allItems.Where(i =>
                displayFilterSpec.Matches(knownStates.GetValueOrDefault((i.WordId, (byte)i.ReadingIndex), [KnownState.New])))
                               .ToList();
        }

        int totalCount = allItems.Count;
        var pagedItems = allItems.Skip(offset).Take(pageSize).ToList();

        var pagedWordIds = pagedItems.Select(p => p.WordId).Distinct().ToList();
        var formDict = await WordFormHelper.LoadWordForms(context, pagedWordIds);
        // A deck that names its own ranking outranks the account default; only an unscoped deck falls through to it.
        var vocabularyScope = FrequencyScope.From(studyDeck);
        if (vocabularyScope.IsGlobal) vocabularyScope = await frequencySource.Resolve();
        var formFreqDict = await frequencySource.LoadFrequencies(context, pagedWordIds, vocabularyScope);

        var words = await context.JMDictWords
            .AsNoTracking()
            .Include(w => w.Definitions.OrderBy(d => d.SenseIndex))
            .Where(w => pagedWordIds.Contains(w.WordId))
            .ToDictionaryAsync(w => w.WordId);

        var knownWordStates = await currentUserService.GetKnownWordsState(
            pagedItems.Select(p => (p.WordId, (byte)p.ReadingIndex)));

        var vocabulary = pagedItems
            .Where(p => words.ContainsKey(p.WordId))
            .Select(p =>
            {
                var word = words[p.WordId];
                var readingIndex = (byte)p.ReadingIndex;
                var form = formDict.GetValueOrDefault((p.WordId, p.ReadingIndex));

                var mainReading = form != null
                    ? WordFormHelper.ToFormDto(form, formFreqDict.Resolve(p.WordId, p.ReadingIndex))
                    : new WordFormDto { ReadingIndex = readingIndex };

                return new WordDto
                {
                    WordId = p.WordId,
                    MainReading = mainReading,
                    AlternativeReadings = [],
                    Definitions = word.Definitions.ToDefinitionDtos(),
                    PartsOfSpeech = word.PartsOfSpeech.ToHumanReadablePartsOfSpeech(),
                    Occurrences = p.Occurrences,
                    PitchAccents = PitchAccentResolver.For(word, form),
                    KnownStates = knownWordStates.GetValueOrDefault((p.WordId, readingIndex), [KnownState.New])
                };
            })
            .ToList();

        return Results.Ok(new PaginatedResponse<List<WordDto>>(vocabulary, totalCount, pageSize, offset));
    }

    [HttpPost("study-decks/import/preview")]
    [SwaggerOperation(Summary = "Parse file and preview import matches")]
    [RequestSizeLimit(50 * 1024 * 1024)]
    public async Task<IResult> ImportPreview(IFormFile file, [FromForm] bool parseFullText = false)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (file.Length == 0) return Results.BadRequest("File is empty.");
        if (file.Length > 50 * 1024 * 1024) return Results.BadRequest("File exceeds 50 MB limit.");

        await using var stream = file.OpenReadStream();
        var result = await importService.ParseAndPreview(stream, file.FileName, parseFullText);
        return Results.Ok(result);
    }

    [HttpPost("study-decks/import")]
    [SwaggerOperation(Summary = "Commit import as new static word list deck")]
    public async Task<IResult> ImportCommit(ImportCommitRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (string.IsNullOrWhiteSpace(request.Name))
            return Results.BadRequest("Name is required.");
        if (string.IsNullOrWhiteSpace(request.PreviewToken))
            return Results.BadRequest("Preview token is required.");

        var result = await importService.CommitImport(userId, request);
        if (result.Error != null) return Results.BadRequest(result.Error);
        await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(new { userStudyDeckId = result.DeckId });
    }

    [HttpPost("study-decks/import/preview-text")]
    [SwaggerOperation(Summary = "Parse text lines and preview import matches")]
    public async Task<IResult> ImportPreviewText([FromBody] ImportPreviewTextRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (request.Lines == null || request.Lines.Count == 0)
            return Results.BadRequest("No text provided.");
        if (request.Lines.Count > 50_000)
            return Results.BadRequest("Maximum of 50,000 lines.");

        var result = await importService.ParseAndPreviewText(request.Lines, request.ParseFullText);
        return Results.Ok(result);
    }

    [HttpPost("study-decks/import/jpdb")]
    [SwaggerOperation(Summary = "Import JPDB decks as word lists, replacing lists with the same name")]
    [RequestSizeLimit(50 * 1024 * 1024)]
    public async Task<IResult> ImportJpdbDecks([FromBody] JpdbDeckImportRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (request.Decks == null || request.Decks.Count == 0)
            return Results.BadRequest("No decks provided.");
        if (request.Decks.Any(d => d.Name.Length > 200))
            return Results.BadRequest("Deck name exceeds 200 characters.");

        var result = await importService.ImportJpdbDecks(userId, request);
        if (result.Error != null)
        {
            logger.LogWarning("JPDB deck import rejected: DeckCount={DeckCount}, WordCount={WordCount}, Error={Error}",
                request.Decks.Count, request.Decks.Sum(d => d.Words.Count), result.Error);
            return Results.BadRequest(result.Error);
        }
        await sessionService.BumpStudyOverviewVersion(userId);

        logger.LogInformation("User imported JPDB decks: DeckCount={DeckCount}, Matched={Matched}, Unmatched={Unmatched}",
            result.Decks.Count, result.Decks.Sum(d => d.Matched), result.Decks.Sum(d => d.Unmatched));
        return Results.Ok(new { decks = result.Decks });
    }

    [HttpPost("study-decks/{id:int}/import")]
    [SwaggerOperation(Summary = "Import words from preview token into an existing static deck")]
    public async Task<IResult> ImportToExistingDeck(int id, [FromBody] ImportToExistingRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var (studyDeck, error) = await GetStaticDeckForUser(id, "imported into");
        if (error != null) return error;

        if (string.IsNullOrWhiteSpace(request.PreviewToken))
            return Results.BadRequest("Preview token is required.");

        var result = await importService.ImportToExistingDeck(userId, id, request);
        if (result.Error != null) return Results.BadRequest(result.Error);
        await sessionService.BumpStudyOverviewVersion(userId);

        return Results.Ok(new { added = result.DeckId != null });
    }

    [HttpPost("study-decks/preview-count")]
    [SwaggerOperation(Summary = "Preview word count for study deck filters")]
    public async Task<IResult> PreviewStudyDeckCount(AddStudyDeckRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        List<(int WordId, byte ReadingIndex)> wordPairs;

        if (request.DeckType == StudyDeckType.KanjiDynamic)
            return await PreviewKanjiDeckCount(userId, request);

        if (request.DeckType == StudyDeckType.GlobalDynamic)
        {
            var sourceError = await ValidateFrequencySource(userId, request.FrequencyMediaType, request.FrequencyListId);
            if (sourceError != null) return sourceError;

            var result = await deckWordResolver.ResolveGlobalDynamicWords(
                request.MinGlobalFrequency, request.MaxGlobalFrequency, request.PosFilter,
                request.ExcludeKana, false, false,
                new FrequencyScope((MediaType?)request.FrequencyMediaType, request.FrequencyListId));
            wordPairs = result.Words.Select(w => (w.WordId, w.ReadingIndex)).ToList();
        }
        else if (request.DeckType == StudyDeckType.StaticWordList)
        {
            return Results.BadRequest("Preview count is not supported for static word list decks.");
        }
        else // MediaDeck (default) or MediaGroup
        {
            DeckWordSource source;
            if (request.DeckType == StudyDeckType.MediaGroup)
            {
                if (request.GroupKind == null || !request.GroupId.HasValue)
                    return Results.BadRequest("GroupKind and GroupId are required for media group preview.");

                var group = new MediaGroupRef(request.GroupKind.Value, request.GroupId.Value);
                var groupError = await ValidateGroupFilter(group, request.GroupMediaTypes, request.GroupExcludedDeckIds);
                if (groupError != null) return groupError;

                source = DeckWordSource.Merged(await mediaGroupService.ResolveDeckIdsAsync(group,
                    request.GroupMediaTypes?.Select(t => (MediaType)t).ToList(), request.GroupExcludedDeckIds) ?? []);
            }
            else
            {
                if (!request.DeckId.HasValue)
                    return Results.BadRequest("DeckId is required for media deck preview.");

                var deck = await context.Decks.AsNoTracking().FirstOrDefaultAsync(d => d.DeckId == request.DeckId.Value);
                if (deck == null) return Results.NotFound("Deck not found.");
                source = DeckWordSource.ForDeck(deck.DeckId, deck.WordCount);
            }

            if ((DeckDownloadType)request.DownloadType == DeckDownloadType.TargetCoverage && request.TargetPercentage.HasValue)
            {
                var (_, targetKeys) = await deckWordResolver.CountTargetCoverageWords(
                    source, request.TargetPercentage.Value, false, request.PosFilter, request.StartFromKnown);
                if (targetKeys.Count == 0) return Results.Ok(new { total = 0, unlearned = 0 });

                var allDeckWords = await deckWordResolver.QuerySource(source)
                    .Select(dw => new { dw.WordId, dw.ReadingIndex })
                    .ToListAsync();

                wordPairs = allDeckWords
                    .Where(dw => targetKeys.Contains(WordFormHelper.EncodeWordKey(dw.WordId, dw.ReadingIndex)))
                    .Select(dw => (dw.WordId, dw.ReadingIndex))
                    .ToList();
            }
            else
            {
                var (words, error) = await deckWordResolver.ResolveDeckWords(new DeckWordResolveRequest(
                    source,
                    (DeckDownloadType)request.DownloadType, (DeckOrder)request.Order,
                    request.MinFrequency, request.MaxFrequency,
                    false, false,
                    request.TargetPercentage,
                    request.MinOccurrences, request.MaxOccurrences,
                    request.PosFilter, request.StartFromKnown));

                if (error != null) return error;
                if (words == null || words.Count == 0) return Results.Ok(0);

                wordPairs = words.Select(w => (w.WordId, w.ReadingIndex)).ToList();
            }
        }

        if (wordPairs.Count == 0) return Results.Ok(new { total = 0, unlearned = 0 });

        if (request.ExcludeKana)
        {
            var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(context, wordPairs.Select(w => w.WordId));
            if (kanaFormKeys.Count > 0)
                wordPairs = wordPairs
                    .Where(w => !kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex)))
                    .ToList();
        }

        var total = wordPairs.Count;
        var unlearned = await CountUntrackedWords(userId, wordPairs);

        return Results.Ok(new { total, unlearned });
    }

    private async Task<int> CountUntrackedWords(string userId, List<(int WordId, byte ReadingIndex)> wordPairs)
    {
        var wordIds = wordPairs.Select(w => w.WordId).Distinct().ToList();
        var learnedSet = await userContext.WordCards
            .Where(c => c.UserId == userId && wordIds.Contains(c.WordId!.Value))
            .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.State })
            .ToListAsync();
        var cardStateMap = new Dictionary<(int, byte), FsrsState>();
        foreach (var c in learnedSet)
            cardStateMap[(c.WordId, c.ReadingIndex)] = c.State;

        var wordSets = await wordSetCache.LoadForUserAsync(userContext, userId, withKanaRedundancy: true);
        var trackedKeys = new HashSet<long>();
        foreach (var (wordId, ri) in cardStateMap.Keys)
            trackedKeys.Add(WordFormHelper.EncodeWordKey(wordId, ri));

        WordFormHelper.ExpandKanaRedundancyKeys(wordFormCache, cardStateMap.Keys, trackedKeys);

        return wordPairs.Count(w =>
        {
            var key = WordFormHelper.EncodeWordKey(w.WordId, (byte)w.ReadingIndex);
            return !trackedKeys.Contains(key) && !wordSets.Covers(key);
        });
    }

    [HttpGet("study-batch")]
    [SwaggerOperation(Summary = "Get a batch of cards for study")]
    public async Task<IResult> GetStudyBatch(
        [FromQuery] int limit = 20,
        [FromQuery] string? sessionId = null,
        [FromQuery] int? extraNewCards = null,
        [FromQuery] int? extraReviews = null,
        [FromQuery] int? aheadMinutes = null,
        [FromQuery] int? mistakeDays = null,
        [FromQuery] DateTimeOffset? reviewedBefore = null,
        [FromQuery] StudySessionMode? mode = null)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        if (aheadMinutes.HasValue && mistakeDays.HasValue)
            return Results.BadRequest("Cannot combine aheadMinutes and mistakeDays");
        if (mode is { } requestedMode && !Enum.IsDefined(requestedMode))
            return Results.BadRequest("Unknown study mode.");

        if (extraNewCards.HasValue) extraNewCards = Math.Clamp(extraNewCards.Value, 0, 200);
        if (extraReviews.HasValue) extraReviews = Math.Clamp(extraReviews.Value, 0, 500);
        if (aheadMinutes.HasValue) aheadMinutes = Math.Clamp(aheadMinutes.Value, 60, 10080);
        if (mistakeDays.HasValue) mistakeDays = Math.Clamp(mistakeDays.Value, 1, 7);

        if (!string.IsNullOrEmpty(sessionId) && await sessionService.ValidateSession(sessionId, userId))
            await sessionService.RefreshSession(sessionId);
        else
            sessionId = await sessionService.CreateSession(userId);

        var userSettingsRow = await FsrsSettingsHelper.LoadAsync(userContext, userId);
        var settings = FsrsSettingsHelper.GetStudySettings(userSettingsRow);
        var sessionMode = mode ?? DefaultSessionMode(settings);
        var memoryScheduler = FsrsSettingsHelper.CreateScheduler(userSettingsRow, enableFuzzing: false);
        limit = Math.Clamp(limit, 1, settings.BatchSize);
        var now = DateTime.UtcNow;
        var (todayStart, _) = ResolveTimezone(now, settings.Timezone);
        Dictionary<long, int>? cursorHintByKey = null;

        var studyMore = aheadMinutes.HasValue || mistakeDays.HasValue;
        var todayByType = await LoadTodayStatsByType(userId, todayStart, SessionCardType(sessionMode));
        var budgets = SessionCardTypes(sessionMode)
            .ToDictionary(type => type, type => BudgetFor(settings, type, todayByType[type], extraNewCards, extraReviews, studyMore));
        var newCardBudget = budgets.GetValueOrDefault(CardType.Word).NewCardBudget;

        // ── Phase 1: Build the known-key set that makes deck forms redundant ──
        HashSet<long>? existingKeys = newCardBudget > 0 ? new HashSet<long>() : null;
        var setCoveredKeys = UserWordSets.Empty;
        var derivationCategories = DerivationSettingsHelper.Parse(settings.DerivationalRedundancyCategories);
        var derivationKnownKeys = new List<(int WordId, byte ReadingIndex)>();

        // Both collections are only consumed during new-card selection (Phase 4, gated on
        // newCardBudget > 0), so skip the full-table scan + word-set query on pure-review fetches.
        if (newCardBudget > 0)
        {
            await foreach (var c in userContext.WordCards
                .AsNoTracking()
                .Where(c => c.UserId == userId)
                .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex })
                .AsAsyncEnumerable())
            {
                existingKeys?.Add(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex));
                derivationKnownKeys.Add((c.WordId, c.ReadingIndex));
            }

            setCoveredKeys = await wordSetCache.LoadForUserAsync(userContext, userId, withKanaRedundancy: true,
                                                                 derivationCategories: derivationCategories);

            if (existingKeys != null)
            {
                // Pair-level covers only: a form is skipped when one of its own covering siblings is known,
                // which is the same rule the deck counter and vocabulary page apply.
                WordFormHelper.ExpandKanaRedundancyKeys(wordFormCache, derivationKnownKeys, existingKeys);
                WordFormHelper.ExpandDerivationRedundancyKeys(derivationCache, derivationCategories,
                                                              derivationKnownKeys, existingKeys);
            }
        }

        // ── Load study decks (used by both review filtering and new card selection) ──
        var studyDecks = await userContext.UserStudyDecks
            .AsNoTracking()
            .Where(sd => sd.UserId == userId)
            .OrderBy(sd => sd.SortOrder)
            .ToListAsync();
        StudyDeckReviewScope.RemoveHiddenKanjiDecks(studyDecks, settings);

        // ── Phase 3: Collect due reviews ──
        var baseCutoff = GetDueCutoff(now, settings);
        var dueCutoff = aheadMinutes.HasValue ? baseCutoff.AddMinutes(aheadMinutes.Value) : baseCutoff;
        var learnAheadCutoff = GetLearnAheadCutoff(now, settings);
        if (learnAheadCutoff < dueCutoff) learnAheadCutoff = dueCutoff;
        var batch = new List<BatchEntry>();
        var dueCardLookup = new Dictionary<(int, byte), FsrsCard>();
        var (totalDueCount, wordDueCards) = await SelectReviews(userId, CardType.Word, settings, budgets.GetValueOrDefault(CardType.Word).ReviewBudget,
                                                                mistakeDays, reviewedBefore, now, todayStart, dueCutoff, learnAheadCutoff,
                                                                studyDecks.Where(sd => sd.IsActive).ToList());
        foreach (var card in wordDueCards)
            dueCardLookup[card.WordKey()] = card;

        // ── Phase 4: Resolve new word candidates from study decks ──
        var sourceDeckNames = new Dictionary<long, string>();
        var smartDeckKeys = new HashSet<long>();
        if (newCardBudget > 0)
        {
            var activeDecks = studyDecks.Where(sd => sd.IsActive).ToList();
            var deckSources = await wordSources.ResolveAsync(activeDecks);
            var sourceDeckIds = deckSources.Values.SelectMany(src => src.DeckIds).Distinct().ToList();
            var frequencyOrderSource = await frequencySource.Resolve(userId);

            var isCrossDeck = settings.NewCardGathering == StudyNewCardGathering.CrossDeckFrequency;
            var isRoundRobin = settings.NewCardGathering == StudyNewCardGathering.RoundRobin;
            var lanes = new List<NewCardLane<(int WordId, byte ReadingIndex)>>();
            var laneSources = new Dictionary<int, (string Name, bool IsSmart)>();
            var totalCandidates = 0;
            var allEligibleMediaKeys = isCrossDeck ? new HashSet<long>() : null;

            foreach (var studyDeck in activeDecks)
            {
                List<(int WordId, byte ReadingIndex)>? wordPairs = null;

                if (studyDeck.DeckType.DrawsFromDecks())
                {
                    if (!deckSources.TryGetValue(studyDeck.UserStudyDeckId, out var source)) continue;

                    var (words, error) = await deckWordResolver.ResolveDeckWords(
                        DeckWordResolveRequest.ForStudyDeck(studyDeck, source, frequencyOrderSource));

                    if (error != null || words == null) continue;
                    wordPairs = words.Select(w => (w.WordId, w.ReadingIndex)).ToList();
                    if (studyDeck.Order == (int)DeckOrder.SentenceUnlock && studyDeck.DeckId.HasValue)
                        wordPairs = await sentenceUnlockOrder.OrderAsync(studyDeck.DeckId.Value, wordPairs, w => w);
                }
                else if (studyDeck.DeckType == StudyDeckType.GlobalDynamic)
                {
                    var gdResult = await deckWordResolver.ResolveGlobalDynamicWords(
                        studyDeck.MinGlobalFrequency, studyDeck.MaxGlobalFrequency, studyDeck.PosFilter,
                        studyDeck.ExcludeKana, false, false, FrequencyScope.From(studyDeck));
                    wordPairs = gdResult.Words.Select(w => (w.WordId, w.ReadingIndex)).ToList();
                    if (studyDeck.Order == (int)DeckOrder.Random)
                        DeckWordResolver.ShuffleInPlace(wordPairs);
                }
                else if (studyDeck.DeckType.HasMaterialisedWords())
                {
                    var resolved = await deckWordResolver.ResolveStaticDeckWords(studyDeck.UserStudyDeckId, studyDeck.Order,
                        orderSource: StaticOrderSource(studyDeck, frequencyOrderSource));
                    wordPairs = resolved.Select(w => (w.WordId, w.ReadingIndex)).ToList();
                }

                if (wordPairs == null) continue;

                // Filter candidates inline: exclude tracked, redundant kana
                IEnumerable<(int WordId, byte ReadingIndex)> filtered = wordPairs;

                if (studyDeck.ExcludeKana)
                {
                    var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(context, wordPairs.Select(w => w.WordId).Distinct());
                    if (kanaFormKeys.Count > 0)
                        filtered = wordPairs.Where(w => !kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex)));
                }

                var deckName = deckSources.GetValueOrDefault(studyDeck.UserStudyDeckId)?.Title ?? studyDeck.Name;

                var claimsOnScan = !isRoundRobin && !isCrossDeck;
                var namesOnScan = claimsOnScan || (isCrossDeck && studyDeck.DeckType.DrawsFromDecks());
                var deckCandidates = new List<(int WordId, byte ReadingIndex)>();
                foreach (var word in filtered)
                {
                    var key = WordFormHelper.EncodeWordKey(word.WordId, word.ReadingIndex);
                    if (existingKeys!.Contains(key) || setCoveredKeys.Covers(key)) continue;
                    if (claimsOnScan)
                        existingKeys!.Add(key);
                    deckCandidates.Add((word.WordId, word.ReadingIndex));
                    if (namesOnScan && sourceDeckNames.TryAdd(key, deckName) && studyDeck.DeckType == StudyDeckType.Smart)
                        smartDeckKeys.Add(key);
                }
                if (!namesOnScan)
                    laneSources[studyDeck.UserStudyDeckId] = (deckName, studyDeck.DeckType == StudyDeckType.Smart);

                if (isCrossDeck && studyDeck.DeckType.DrawsFromDecks())
                {
                    foreach (var c in deckCandidates)
                        allEligibleMediaKeys!.Add(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex));
                    continue;
                }

                if (deckCandidates.Count > 0)
                    lanes.Add(new NewCardLane<(int WordId, byte ReadingIndex)>(studyDeck.UserStudyDeckId, studyDeck.SortOrder, deckCandidates));

                totalCandidates += deckCandidates.Count;

                if (!isRoundRobin && !isCrossDeck && totalCandidates >= newCardBudget)
                    break;
            }

            if (isCrossDeck && allEligibleMediaKeys!.Count > 0)
            {
                var crossDeckOccurrences = await context.DeckWords
                    .AsNoTracking()
                    .Where(dw => sourceDeckIds.Contains(dw.DeckId))
                    .GroupBy(dw => new { dw.WordId, dw.ReadingIndex })
                    .Select(g => new
                    {
                        g.Key.WordId,
                        g.Key.ReadingIndex,
                        TotalOccurrences = g.Sum(x => x.Occurrences)
                    })
                    .OrderByDescending(x => x.TotalOccurrences)
                    .ToListAsync();

                var ranked = new List<(int WordId, byte ReadingIndex)>();
                foreach (var item in crossDeckOccurrences)
                {
                    var key = WordFormHelper.EncodeWordKey(item.WordId, (byte)item.ReadingIndex);
                    if (allEligibleMediaKeys.Contains(key))
                        ranked.Add((item.WordId, (byte)item.ReadingIndex));
                }

                // Every media and media group deck shares one ranked lane; the first of them by sort order identifies it for the cursor.
                var firstMedia = activeDecks.First(sd => sd.DeckType.DrawsFromDecks() && deckSources.ContainsKey(sd.UserStudyDeckId));
                lanes.Insert(0, new NewCardLane<(int WordId, byte ReadingIndex)>(firstMedia.UserStudyDeckId, firstMedia.SortOrder, ranked));
            }

            var rotates = (isRoundRobin || isCrossDeck) && lanes.Count > 1;
            List<(int WordId, byte ReadingIndex, int Lane)> candidates;
            if (rotates)
            {
                var startLane = ResolveCursorLane(lanes, userSettingsRow?.NewCardCursorStudyDeckId, studyDecks);
                candidates = InterleaveLanes(lanes, startLane, existingKeys!, c => WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex))
                             .Select(c => (c.Item.WordId, c.Item.ReadingIndex, c.Lane))
                             .ToList();
            }
            else if (isRoundRobin || isCrossDeck)
            {
                candidates = lanes.SelectMany((lane, i) => lane.Candidates.Select(c => (c.WordId, c.ReadingIndex, i)))
                    .Where(c => existingKeys!.Add(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex)))
                    .ToList();
            }
            else
            {
                candidates = lanes.SelectMany((lane, i) => lane.Candidates.Select(c => (c.WordId, c.ReadingIndex, i))).ToList();
            }

            if (rotates) cursorHintByKey = new Dictionary<long, int>();
            foreach (var c in candidates.Take(newCardBudget))
            {
                batch.Add(BatchEntry.NewWord(c.WordId, c.ReadingIndex));
                var key = WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex);
                if (laneSources.TryGetValue(lanes[c.Lane].UserStudyDeckId, out var source))
                {
                    sourceDeckNames[key] = source.Name;
                    if (source.IsSmart) smartDeckKeys.Add(key);
                }
                if (rotates)
                    cursorHintByKey![CardKey.ForWord(c.WordId, c.ReadingIndex).CursorHint] = lanes[(c.Lane + 1) % lanes.Count].UserStudyDeckId;
            }
        }

        KanjiBatchSelection? kanjiBatch = budgets.TryGetValue(CardType.Kanji, out var kanjiBudget)
            ? await SelectKanjiBatch(userId, userSettingsRow, settings, studyDecks, kanjiBudget, now, todayStart, dueCutoff, learnAheadCutoff,
                                     mistakeDays, reviewedBefore)
            : null;
        totalDueCount += kanjiBatch?.TotalDue ?? 0;
        batch = await MergeCardTypes([..wordDueCards, ..kanjiBatch?.DueCards ?? []], batch, kanjiBatch?.NewCards ?? [], settings, memoryScheduler,
                                     kanjiBatch?.Scheduler, now, dueCutoff, mistakeDays.HasValue);
        var newCardsToday = budgets.Values.Sum(b => b.NewCardsToday);
        var reviewsToday = budgets.Values.Sum(b => b.ReviewsToday);
        var newCardsRemaining = budgets.Values.Sum(b => b.NewCardsRemaining);

        if (batch.Count == 0)
        {
            return Results.Ok(new StudyBatchResponse
            {
                SessionId = sessionId,
                NewCardsRemaining = newCardsRemaining,
                ReviewsRemaining = 0,
                NewCardsToday = newCardsToday,
                ReviewsToday = reviewsToday,
                ServerTime = now,
                Mode = sessionMode,
            });
        }

        // ── Phase 5: Interleave and build response ──
        var ordered = settings.Interleaving switch
        {
            StudyInterleaving.NewFirst => batch.OrderBy(c => !c.IsNew).ToList(),
            StudyInterleaving.ReviewsFirst => batch.OrderBy(c => c.IsNew).ToList(),
            _ => InterleaveMixed(batch, limit)
        };

        ordered = ordered.Take(limit).ToList();

        foreach (var c in kanjiBatch?.NewCards ?? [])
            if (c.NextDeckId is { } nextDeckId)
                (cursorHintByKey ??= [])[CardKey.ForKanji(c.Character).CursorHint] = nextDeckId;

        if (cursorHintByKey != null)
        {
            // The cursor moves on first grade, not on fetch, so a peeked or abandoned batch never skips decks.
            var servedKeys = ordered.Where(c => c.IsNew).Select(c => c.Key.CursorHint).ToHashSet();
            await sessionService.StoreNewCardCursorHints(userId,
                cursorHintByKey.Where(kv => servedKeys.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));
        }

        var wordItems = ordered.Where(c => c.Key.Type == CardType.Word).ToList();
        var wordIds = wordItems.Select(c => c.Key.WordId).Distinct().ToList();
        var hasWords = wordIds.Count > 0;

        var wordsDataTask = hasWords
            ? context.JMDictWords
                .AsNoTracking()
                .Include(w => w.Definitions)
                .Where(w => wordIds.Contains(w.WordId))
                .ToDictionaryAsync(w => w.WordId)
            : Task.FromResult(new Dictionary<int, JmDictWord>());
        var confusablePairs = wordItems.Select(c => (c.Key.WordId, c.Key.ReadingIndex)).Distinct().ToList();
        var confusablesTask = ConfusableReadingsHelper.LoadBatchConfusableReadings(contextFactory, confusablePairs);

        var wordsData = await wordsDataTask;
        var wordForms = hasWords
            ? await context.WordForms
                .AsNoTracking()
                .Where(wf => wordIds.Contains(wf.WordId))
                .ToListAsync()
            : [];
        RubyTextHelper.EnrichForms(wordForms);
        var wordFormsMap = wordForms.GroupBy(wf => wf.WordId)
            .ToDictionary(g => g.Key, g => g.OrderBy(wf => wf.ReadingIndex).ToList());
        var freqs = hasWords ? await frequencySource.LoadFrequencies(context, wordIds) : null;
        var confusables = await confusablesTask;

        var occDeckIds = hasWords
            ? (await wordSources.ResolveAsync(studyDecks)).Values.SelectMany(src => src.DeckIds).Distinct().ToList()
            : [];
        var deckOccurrences = occDeckIds.Count > 0
            ? await context.DeckWords
                .AsNoTracking()
                .Where(dw => occDeckIds.Contains(dw.DeckId) && wordIds.Contains(dw.WordId))
                .Select(dw => new { dw.DeckId, dw.WordId, dw.ReadingIndex, dw.Occurrences })
                .ToListAsync()
            : new();
        var occurrenceMap = deckOccurrences
            .GroupBy(dw => WordFormHelper.EncodeWordKey(dw.WordId, dw.ReadingIndex))
            .ToDictionary(g => g.Key, g => g.ToList());

        var occurrenceDeckIds = deckOccurrences.Select(dw => dw.DeckId).Distinct().ToList();
        var occurrenceDecks = occurrenceDeckIds.Count > 0
            ? await context.Decks.AsNoTracking()
                .Where(d => occurrenceDeckIds.Contains(d.DeckId))
                .Select(d => new { d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.ParentDeckId })
                .ToDictionaryAsync(d => d.DeckId)
            : new();

        var occParentDeckIds = occurrenceDecks.Values.Where(d => d.ParentDeckId.HasValue).Select(d => d.ParentDeckId!.Value).Distinct().ToList();
        var occParentDecks = occParentDeckIds.Count > 0
            ? await context.Decks.AsNoTracking()
                .Where(d => occParentDeckIds.Contains(d.DeckId))
                .Select(d => new { d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle })
                .ToDictionaryAsync(d => d.DeckId)
            : new();

        var kanjiCards = kanjiBatch != null
            ? await BuildKanjiStudyCards(userId, kanjiBatch,
                                         ordered.Where(o => o.Key.Type == CardType.Kanji).Select(o => o.Key.KanjiCharacter).ToHashSet(StringComparer.Ordinal),
                                         settings, now)
            : [];
        var smartReasons = new Dictionary<long, SmartDeckReasonDto>();
        if (smartDeckKeys.Count > 0)
        {
            var newKeys = wordItems.Where(o => o.IsNew).Select(o => o.WordKey).ToHashSet();
            smartReasons = await BuildSmartReasons(userId, smartDeckKeys.Where(newKeys.Contains).ToList());
        }

        var wordCards = new List<StudyCardDto>(wordItems.Count);
        foreach (var item in wordItems)
        {
            var (wordId, readingIndex) = (item.Key.WordId, item.Key.ReadingIndex);
            wordsData.TryGetValue(wordId, out var word);
            wordFormsMap.TryGetValue(wordId, out var forms);
            var freq = freqs!.Resolve(wordId, readingIndex);

            var mainForm = forms?.FirstOrDefault(f => f.ReadingIndex == readingIndex);
            var exKey = item.WordKey;
            var fsrsCard = dueCardLookup.GetValueOrDefault((wordId, readingIndex));

            wordCards.Add(new StudyCardDto
            {
                CardId = item.CardId,
                WordId = wordId,
                ReadingIndex = readingIndex,
                State = item.State,
                IsNewCard = item.IsNew,
                Due = fsrsCard?.Due,
                LastReview = fsrsCard?.LastReview,
                Lapses = fsrsCard?.Lapses ?? 0,
                IsLeech = fsrsCard != null && LeechHelper.IsLeech(fsrsCard.Lapses, memoryScheduler.GetStabilityDays(fsrsCard), settings.LeechThreshold),
                WordText = mainForm?.RubyText ?? mainForm?.Text ?? "",
                WordTextPlain = mainForm?.Text ?? "",
                Reading = mainForm != null ? RubyTextHelper.FormReading(mainForm, forms!) : "",
                Readings = forms?.Select(f => new StudyReadingDto
                {
                    Text = f.Text,
                    RubyText = f.RubyText,
                    ReadingIndex = f.ReadingIndex,
                    FormType = (int)f.FormType
                }).ToList() ?? new(),
                Definitions = word?.Definitions
                    .Where(d => d.EnglishMeanings.Count > 0)
                    .OrderBy(d => d.SenseIndex)
                    .Select((d, i) => new StudyDefinitionDto
                    {
                        Index = i + 1,
                        Meanings = d.EnglishMeanings.ToArray(),
                        PartsOfSpeech = d.PartsOfSpeech.ToHumanReadablePartsOfSpeech().ToArray()
                    }).ToList() ?? new(),
                PartsOfSpeech = (word?.PartsOfSpeech.ToHumanReadablePartsOfSpeech() ?? []).ToArray(),
                PitchAccents = PitchAccentResolver.For(mainForm, word?.PitchAccents)?.ToArray(),
                FrequencyRank = freq.Rank,
                DeckOccurrences = occurrenceMap.TryGetValue(exKey, out var occs)
                    ? occs
                        .OrderByDescending(o => o.Occurrences)
                        .Where(o => occurrenceDecks.ContainsKey(o.DeckId))
                        .Select(o =>
                        {
                            var occDeck = occurrenceDecks[o.DeckId];
                            var dto = new StudyDeckOccurrenceDto
                            {
                                DeckId = o.DeckId,
                                OriginalTitle = occDeck.OriginalTitle,
                                RomajiTitle = occDeck.RomajiTitle,
                                EnglishTitle = occDeck.EnglishTitle,
                                Occurrences = o.Occurrences
                            };
                            if (occDeck.ParentDeckId != null && occParentDecks.TryGetValue(occDeck.ParentDeckId.Value, out var occParent))
                            {
                                dto.ParentOriginalTitle = occParent.OriginalTitle;
                                dto.ParentRomajiTitle = occParent.RomajiTitle;
                                dto.ParentEnglishTitle = occParent.EnglishTitle;
                            }
                            return dto;
                        }).ToList()
                    : null,
                SourceDeckName = item.IsNew && sourceDeckNames.TryGetValue(exKey, out var srcName) ? srcName : null,
                SmartReason = item.IsNew && smartDeckKeys.Contains(exKey) ? smartReasons.GetValueOrDefault(exKey) : null,
                ConfusableReadings = confusables.GetValueOrDefault((wordId, readingIndex))
            });
        }

        if (hasWords)
        {
            var previewScheduler = FsrsSettingsHelper.CreateScheduler(settings, FsrsSettingsHelper.GetParameters(userSettingsRow),
                                                                       FsrsSettingsHelper.GetDesiredRetention(userSettingsRow), enableFuzzing: false);

            var now2 = DateTime.UtcNow;
            foreach (var dto in wordCards)
            {
                FsrsCard fsrsCard;
                if (dueCardLookup.TryGetValue((dto.WordId, (byte)dto.ReadingIndex), out var existing) && existing.State != FsrsState.New)
                    fsrsCard = existing;
                else
                    fsrsCard = new FsrsCard(userId, dto.WordId, (byte)dto.ReadingIndex);

                dto.IntervalPreview = IntervalPreviewDto.From(previewScheduler.PreviewOutcomes(fsrsCard, now2));
            }
        }

        var remainingReviews = totalDueCount - ordered.Count(k => !k.IsNew);

        await sessionService.RecordServedCards(userId, wordItems.Select(c => c.WordKey).ToList());

        var cards = new List<object>(ordered.Count);
        var nextWordCard = 0;
        foreach (var item in ordered)
            cards.Add(item.Key.Type switch
            {
                CardType.Word => wordCards[nextWordCard++],
                CardType.Kanji => kanjiCards[item.Key.KanjiCharacter],
                _ => throw new ArgumentOutOfRangeException(nameof(item), item.Key.Type, "Unknown card type.")
            });

        return Results.Ok(new StudyBatchResponse
        {
            SessionId = sessionId,
            Cards = cards,
            NewCardsRemaining = newCardsRemaining,
            ReviewsRemaining = Math.Max(0, remainingReviews),
            NewCardsToday = newCardsToday,
            ReviewsToday = reviewsToday,
            ServerTime = now,
            Mode = sessionMode,
        });
    }

    [HttpGet("study-settings")]
    [SwaggerOperation(Summary = "Get study experience settings")]
    public async Task<IResult> GetStudySettings()
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var settings = await LoadStudySettings(userId);
        return Results.Ok(settings);
    }

    [HttpPut("study-settings")]
    [SwaggerOperation(Summary = "Update study experience settings")]
    public async Task<IResult> UpdateStudySettings(StudySettingsDto request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        StudySettingsMigrator.Apply(request);

        request.NewCardsPerDay = Math.Clamp(request.NewCardsPerDay, 0, 9999);
        request.MaxReviewsPerDay = Math.Clamp(request.MaxReviewsPerDay, 0, 9999);
        request.KanjiNewCardsPerDay = Math.Clamp(request.KanjiNewCardsPerDay, 0, 9999);
        request.KanjiMaxReviewsPerDay = Math.Clamp(request.KanjiMaxReviewsPerDay, 0, 9999);
        request.BatchSize = Math.Clamp(request.BatchSize, 1, 999);
        request.GradingButtons = request.GradingButtons is 2 or 4 ? request.GradingButtons : 4;

        var defaultKeybinds = new StudyKeybindsDto();
        var kb = request.Keybinds;
        kb.Grade1 = SanitizeKeybind(kb.Grade1, defaultKeybinds.Grade1);
        kb.Grade2 = SanitizeKeybind(kb.Grade2, defaultKeybinds.Grade2);
        kb.Grade3 = SanitizeKeybind(kb.Grade3, defaultKeybinds.Grade3);
        kb.Grade4 = SanitizeKeybind(kb.Grade4, defaultKeybinds.Grade4);
        kb.FlipCard = SanitizeKeybind(kb.FlipCard, defaultKeybinds.FlipCard);
        kb.Blacklist = SanitizeKeybind(kb.Blacklist, defaultKeybinds.Blacklist);
        kb.Forget = SanitizeKeybind(kb.Forget, defaultKeybinds.Forget);
        kb.Master = SanitizeKeybind(kb.Master, defaultKeybinds.Master);
        kb.Suspend = SanitizeKeybind(kb.Suspend, defaultKeybinds.Suspend);
        kb.Bury = SanitizeKeybind(kb.Bury, defaultKeybinds.Bury);
        kb.Undo = SanitizeKeybind(kb.Undo, defaultKeybinds.Undo);
        kb.WrapUp = SanitizeKeybind(kb.WrapUp, defaultKeybinds.WrapUp);
        kb.PauseTimer = SanitizeKeybind(kb.PauseTimer, defaultKeybinds.PauseTimer);
        kb.ReplayAudio = SanitizeKeybind(kb.ReplayAudio, defaultKeybinds.ReplayAudio);
        kb.DictPrev = SanitizeKeybind(kb.DictPrev, defaultKeybinds.DictPrev);
        kb.DictNext = SanitizeKeybind(kb.DictNext, defaultKeybinds.DictNext);

        if (!string.IsNullOrEmpty(request.Timezone))
        {
            try { TimeZoneInfo.FindSystemTimeZoneById(request.Timezone); }
            catch (TimeZoneNotFoundException) { request.Timezone = null; }
        }

        // Write-in review: clamp the auto-advance delay, and never let every modality be off
        // (an empty rotation would leave nothing to study) — fall back to standard cards.
        request.WriteInReview.AutoAdvanceSeconds = Math.Clamp(request.WriteInReview.AutoAdvanceSeconds, 0.0, 60.0);
        if (!request.WriteInReview.ModalitySrs && !request.WriteInReview.ModalityReading && !request.WriteInReview.ModalityMeaning)
            request.WriteInReview.ModalitySrs = true;
        if (request.KanjiReviewStyles is { Standard: false, Meaning: false, Reading: false, Draw: false } kanjiStyles)
            kanjiStyles.Standard = true;

        // Easy Days: must be 7 weekday weights in [0, 1]; drop anything malformed.
        if (request.EasyDays != null)
        {
            if (request.EasyDays.Length != 7)
                request.EasyDays = null;
            else
                for (var i = 0; i < 7; i++)
                    request.EasyDays[i] = Math.Clamp(request.EasyDays[i], 0.0, 1.0);
        }

        if (request.LearningSteps != null && FsrsStepSettings.Validate(request.LearningSteps, "Learning steps") is { } learningError)
            return Results.BadRequest(learningError);
        if (request.RelearningSteps != null && FsrsStepSettings.Validate(request.RelearningSteps, "Relearning steps") is { } relearningError)
            return Results.BadRequest(relearningError);
        request.LearnAheadMinutes = Math.Clamp(request.LearnAheadMinutes, 0, 120);
        request.AgainBuryThreshold = Math.Clamp(request.AgainBuryThreshold, 0, 99);

        if (request.CardLayout != null)
            SanitizeCardLayout(request.CardLayout);
        request.CardLayoutPresets = SanitizeCardLayoutPresets(request.CardLayoutPresets);

        var fsrsSettings = await userContext.UserFsrsSettings
            .FirstOrDefaultAsync(s => s.UserId == userId);

        if (fsrsSettings == null)
        {
            fsrsSettings = new UserFsrsSettings { UserId = userId };
            userContext.UserFsrsSettings.Add(fsrsSettings);
        }

        // A null cardLayout from a stale client that predates this feature must not clear a stored
        // layout; treat null as "unchanged" and preserve what is on disk. An explicit clear from a
        // current client is expressed as an EMPTY layout (version set, empty lists), never null.
        // Same rule for cardLayoutPresets: null preserves, [] clears.
        var stored = DeserializeStoredSettings(fsrsSettings.SettingsJson);

        if (request.CardLayout == null && stored?.CardLayout != null)
            request.CardLayout = stored.CardLayout;
        if (request.CardLayoutPresets == null && stored?.CardLayoutPresets != null)
            request.CardLayoutPresets = stored.CardLayoutPresets;
        request.LearningSteps ??= stored?.LearningSteps;
        request.RelearningSteps ??= stored?.RelearningSteps;
        request.KanjiStudyEnabled ??= stored?.KanjiStudyEnabled;
        request.KanjiCardLayout ??= stored?.KanjiCardLayout;
        request.KanjiReviewStyles ??= stored?.KanjiReviewStyles;

        var previousTimezone = stored?.Timezone;
        var previousDerivationCategories =
            DerivationSettingsHelper.Parse(stored?.DerivationalRedundancyCategories);

        // Same null-preserves rule as above; 0 is the explicit "back to global". Setting one source clears the other.
        var frequencyMediaType = request.DefaultFrequencyMediaType ?? stored?.DefaultFrequencyMediaType ?? 0;
        var frequencyListId = request.DefaultFrequencyListId ?? stored?.DefaultFrequencyListId ?? 0;
        if (request.DefaultFrequencyMediaType is > 0) frequencyListId = 0;
        else if (request.DefaultFrequencyListId is > 0) frequencyMediaType = 0;
        if (frequencyMediaType > 0 && frequencyListId > 0) frequencyMediaType = 0;

        request.DefaultFrequencyMediaType = frequencyMediaType > 0 ? frequencyMediaType : null;
        request.DefaultFrequencyListId = frequencyListId > 0 ? frequencyListId : null;

        var frequencySourceError = await ValidateFrequencySource(userId, request.DefaultFrequencyMediaType, request.DefaultFrequencyListId);
        if (frequencySourceError != null) return frequencySourceError;

        // Same null-preserves rule as the layout above: a client that predates the field omits it, and must not
        // silently switch the feature off and shrink the user's coverage.
        var requestedDerivationCategories = request.DerivationalRedundancyCategories == null
            ? previousDerivationCategories
            : DerivationSettingsHelper.Parse(request.DerivationalRedundancyCategories);
        request.DerivationalRedundancyCategories = DerivationSettingsHelper.ToKeys(requestedDerivationCategories);

        fsrsSettings.SettingsJson = JsonSerializer.Serialize(request);
        await userContext.SaveChangesAsync();
        await sessionService.BumpStudyOverviewVersion(userId);

        if (previousTimezone != request.Timezone)
            await ReviewRollupHelper.MarkDirtyAndQueue(userContext, backgroundJobs, userId);

        if (!previousDerivationCategories.SetEquals(requestedDerivationCategories))
        {
            DerivationSettingsHelper.Invalidate(memoryCache, userId);
            await CoverageDirtyHelper.MarkCoverageDirty(userContext, userId);
        }

        if (stored?.DefaultFrequencyMediaType != request.DefaultFrequencyMediaType ||
            stored?.DefaultFrequencyListId != request.DefaultFrequencyListId)
            FrequencySourceResolver.Invalidate(memoryCache, userId);

        return Results.Ok(FsrsSettingsHelper.FillUnsetDefaults(request));
    }

    private async Task<StudySettingsDto> LoadStudySettings(string userId)
        => FsrsSettingsHelper.GetStudySettings(await FsrsSettingsHelper.LoadAsync(userContext, userId));

    private static string SanitizeKeybind(string value, string fallback)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 20) return fallback;
        return value;
    }

    private const int MaxCardLayoutBlocksPerSide = 30;
    private const int MaxCardBlockTypeLength = 40;
    private const int MaxCardBlockIdLength = 32;
    private const int MaxCardBlockOptionKeys = 20;
    private const int MaxCardBlockOptionValueLength = 500;
    private const int MaxCardLayoutPresets = 10;
    private const int MaxCardLayoutPresetNameLength = 40;

    private static StudySettingsDto? DeserializeStoredSettings(string? json)
    {
        if (string.IsNullOrEmpty(json) || json == "{}") return null;
        try { return JsonSerializer.Deserialize<StudySettingsDto>(json); }
        catch (JsonException) { return null; }
    }

    private static void SanitizeCardLayout(CardLayoutDto layout)
    {
        layout.Front = SanitizeCardLayoutBlocks(layout.Front);
        layout.Back = SanitizeCardLayoutBlocks(layout.Back);
    }

    private static List<CardLayoutBlockDto> SanitizeCardLayoutBlocks(List<CardLayoutBlockDto>? blocks)
    {
        if (blocks == null) return new List<CardLayoutBlockDto>();
        if (blocks.Count > MaxCardLayoutBlocksPerSide)
            blocks = blocks.Take(MaxCardLayoutBlocksPerSide).ToList();

        foreach (var block in blocks)
        {
            block.Id = TruncateString(block.Id, MaxCardBlockIdLength);
            block.Type = TruncateString(block.Type, MaxCardBlockTypeLength);
            block.Options = SanitizeCardBlockOptions(block.Options);
        }

        return blocks;
    }

    private static Dictionary<string, JsonElement>? SanitizeCardBlockOptions(Dictionary<string, JsonElement>? options)
    {
        if (options == null || options.Count == 0) return options;

        var result = new Dictionary<string, JsonElement>();
        foreach (var (key, value) in options)
        {
            if (result.Count >= MaxCardBlockOptionKeys) break;
            if (value.GetRawText().Length > MaxCardBlockOptionValueLength) continue;
            result[key] = value;
        }

        return result;
    }

    private static List<CardLayoutPresetDto>? SanitizeCardLayoutPresets(List<CardLayoutPresetDto>? presets)
    {
        if (presets == null) return null;
        if (presets.Count > MaxCardLayoutPresets)
            presets = presets.Take(MaxCardLayoutPresets).ToList();

        foreach (var preset in presets)
        {
            preset.Name = TruncateString(preset.Name?.Trim(), MaxCardLayoutPresetNameLength);
            SanitizeCardLayout(preset.Layout ??= new CardLayoutDto());
        }

        return presets;
    }

    private static string TruncateString(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return value ?? string.Empty;
        return value.Length > maxLength ? value[..maxLength] : value;
    }

    private sealed record NewCardLane<T>(int UserStudyDeckId, int SortOrder, IReadOnlyList<T> Candidates);

    /// <summary>A cursor deck without a lane hands over to the next lane by sort order; a vanished deck restarts at lane 0.</summary>
    private static int ResolveCursorLane<T>(List<NewCardLane<T>> lanes, int? cursorDeckId, List<UserStudyDeck> studyDecks)
    {
        if (cursorDeckId == null) return 0;

        for (var i = 0; i < lanes.Count; i++)
            if (lanes[i].UserStudyDeckId == cursorDeckId) return i;

        var cursorDeck = studyDecks.FirstOrDefault(sd => sd.UserStudyDeckId == cursorDeckId);
        if (cursorDeck == null) return 0;

        for (var i = 0; i < lanes.Count; i++)
            if (lanes[i].SortOrder > cursorDeck.SortOrder) return i;
        return 0;
    }

    /// <summary>Each turn a lane yields its first candidate no other lane has claimed yet, so overlap never costs a lane its turn.</summary>
    private static List<(T Item, int Lane)> InterleaveLanes<T, TKey>(List<NewCardLane<T>> lanes, int startLane, HashSet<TKey> claimed,
                                                                    Func<T, TKey> claimKey, int limit = int.MaxValue)
    {
        var result = new List<(T, int)>();
        var indexes = new int[lanes.Count];
        var exhausted = lanes.Count(l => l.Candidates.Count == 0);
        while (exhausted < lanes.Count && result.Count < limit)
        {
            for (var d = 0; d < lanes.Count && result.Count < limit; d++)
            {
                var lane = (d + startLane) % lanes.Count;
                var candidates = lanes[lane].Candidates;
                if (indexes[lane] >= candidates.Count) continue;

                while (indexes[lane] < candidates.Count)
                {
                    var c = candidates[indexes[lane]++];
                    if (!claimed.Add(claimKey(c))) continue;
                    result.Add((c, lane));
                    break;
                }
                if (indexes[lane] >= candidates.Count) exhausted++;
            }
        }
        return result;
    }

    private static List<BatchEntry> InterleaveMixed(List<BatchEntry> items, int limit)
    {
        var reviews = items.Where(i => !i.IsNew).ToList();
        var newCards = items.Where(i => i.IsNew).ToList();

        if (newCards.Count == 0) return reviews;
        if (reviews.Count == 0) return newCards;

        var total = reviews.Count + newCards.Count;
        var newInWindow = Math.Clamp(
            (int)Math.Round((double)limit * newCards.Count / total),
            1,
            Math.Min(newCards.Count, limit));
        var reviewsInWindow = Math.Min(reviews.Count, Math.Max(0, limit - newInWindow));

        var result = new List<BatchEntry>(reviewsInWindow + newInWindow);
        var ratio = Math.Max(1, reviewsInWindow / newInWindow);
        var ri = 0;
        var ni = 0;

        while (ri < reviewsInWindow || ni < newInWindow)
        {
            for (var i = 0; i < ratio && ri < reviewsInWindow; i++)
                result.Add(reviews[ri++]);

            if (ni < newInWindow)
                result.Add(newCards[ni++]);
        }

        return result;
    }

    [HttpGet("due-summary")]
    [SwaggerOperation(Summary = "Get due card counts for decks overview")]
    public async Task<IResult> GetDueSummary([FromQuery] StudySessionMode? mode = null)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (mode is { } requestedMode && !Enum.IsDefined(requestedMode)) return Results.BadRequest("Unknown study mode.");

        var settings = await LoadStudySettings(userId);
        var effective = mode ?? DefaultSessionMode(settings);

        var now = DateTime.UtcNow;
        var (todayStart, _) = ResolveTimezone(now, settings.Timezone);
        var todayByType = await LoadTodayStatsByType(userId, todayStart, SessionCardType(effective));
        List<UserStudyDeck>? activeStudyDecks = null;
        async Task<List<UserStudyDeck>> ActiveStudyDecks() => activeStudyDecks ??= await LoadActiveStudyDecks(userId, settings);
        Task<DueSummaryDto> DueSummaryOf(CardType type) => ComputeDueSummary(userId, type, settings, now, todayStart, todayByType[type], ActiveStudyDecks);

        var summary = effective switch
        {
            StudySessionMode.Words => await DueSummaryOf(CardType.Word),
            StudySessionMode.Kanji => await DueSummaryOf(CardType.Kanji),
            _ => CombineDueSummaries(await DueSummaryOf(CardType.Word), await DueSummaryOf(CardType.Kanji))
        };
        summary.HasStudyDecks = await userContext.UserStudyDecks.AsNoTracking().AnyAsync(sd => sd.UserId == userId);
        summary.HasKanji = settings.KanjiStudyEnabled == true;
        summary.SessionMode = effective;
        return Results.Ok(summary);
    }

    private async Task<DueSummaryDto> ComputeDueSummary(string userId, CardType cardType, StudySettingsDto settings, DateTime now, DateTime todayStart,
                                                        TodayReviewStats todayStats, Func<Task<List<UserStudyDeck>>> activeStudyDecks)
    {
        var dueCutoff = GetDueCutoff(now, settings);
        var learnAheadCutoff = GetLearnAheadCutoff(now, settings);
        var budget = BudgetFor(settings, cardType, todayStats);

        var dueBaseQuery = ReviewableCards(userId, cardType).Where(c => c.State != FsrsState.New);
        var dueNowQuery = DueQuery(userId, cardType, now, todayStart, dueCutoff, learnAheadCutoff).Where(c => c.State != FsrsState.New);

        List<UserStudyDeck>? scopeDecks = null;
        HashSet<long>? studyDeckBaseKeys = null;
        if (StudyDeckReviewScope.ReviewsLimitedToStudyDecks(settings, cardType))
        {
            scopeDecks = await activeStudyDecks();
            studyDeckBaseKeys = await GetStudyDeckBaseKeys(scopeDecks);
        }

        var (reviewsDue, deckFilter) = await CountInReviewScope(userId, cardType, settings, dueNowQuery, scopeDecks, studyDeckBaseKeys);

        var newCardsAvailable = budget.NewCardBudget <= 0
            ? 0
            : cardType switch
            {
                CardType.Word => await CountNewWords(userId, settings, await activeStudyDecks(), studyDeckBaseKeys, budget.NewCardBudget,
                                                kanaRedundancyFromAllCards: true),
                CardType.Kanji => await CountKanjiCandidates(userId, await activeStudyDecks(), budget.NewCardBudget),
                _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
            };

        DateTime? nextReviewAt = null;
        if (reviewsDue == 0)
        {
            if (deckFilter != null)
            {
                var ordered = dueBaseQuery
                    .Where(c => c.Due > dueCutoff)
                    .OrderBy(c => c.Due)
                    .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.Due });
                var skip = 0;
                const int pageSize = 200;
                while (true)
                {
                    var page = await ordered.Skip(skip).Take(pageSize).ToListAsync();
                    if (page.Count == 0) break;
                    var match = page.FirstOrDefault(c =>
                        deckFilter.Contains(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex)));
                    if (match != null) { nextReviewAt = match.Due; break; }
                    skip += pageSize;
                }
            }
            else
            {
                nextReviewAt = await dueBaseQuery
                    .Where(c => c.Due > dueCutoff)
                    .OrderBy(c => c.Due)
                    .Select(c => (DateTime?)c.Due)
                    .FirstOrDefaultAsync();
            }
        }

        nextReviewAt = SnapToLocalDayStart(nextReviewAt, settings);

        return new DueSummaryDto
        {
            ReviewsDue = reviewsDue,
            NewCardsAvailable = newCardsAvailable,
            ReviewsToday = budget.ReviewsToday,
            NewCardsToday = budget.NewCardsToday,
            ReviewBudgetLeft = budget.ReviewBudgetLeft,
            NextReviewAt = nextReviewAt,
        };
    }

    /// <summary>New words still to study. The due summary counts kana siblings of every card as known, the same known set as the selection path; the study-more dialog counts only those of reviewed cards.</summary>
    private async Task<int> CountNewWords(string userId, StudySettingsDto settings, List<UserStudyDeck> studyDecks, HashSet<long>? studyDeckBaseKeys,
                                          int budget, bool kanaRedundancyFromAllCards)
    {
        var existingKeys = new HashSet<long>();
        var cards = await userContext.WordCards.AsNoTracking()
            .Where(c => c.UserId == userId)
            .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.State })
            .ToListAsync();
        foreach (var c in cards)
            existingKeys.Add(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex));

        var derivationKnownKeys = cards.Select(c => (c.WordId, c.ReadingIndex)).ToList();

        var derivationCategories = DerivationSettingsHelper.Parse(settings.DerivationalRedundancyCategories);
        var wordSets = await wordSetCache.LoadForUserAsync(userContext, userId, withKanaRedundancy: kanaRedundancyFromAllCards,
                                                           derivationCategories: derivationCategories);

        var kanaKnownKeys = kanaRedundancyFromAllCards
            ? derivationKnownKeys
            : cards.Where(c => c.State != FsrsState.New).Select(c => (c.WordId, c.ReadingIndex));
        WordFormHelper.ExpandKanaRedundancyKeys(wordFormCache, kanaKnownKeys, existingKeys);
        WordFormHelper.ExpandDerivationRedundancyKeys(derivationCache, derivationCategories, derivationKnownKeys, existingKeys);

        var candidateKeys = new HashSet<long>(studyDeckBaseKeys ?? await GetStudyDeckBaseKeys(studyDecks));

        foreach (var sd in studyDecks.Where(sd => sd.DeckType == StudyDeckType.GlobalDynamic))
            candidateKeys.UnionWith(await deckWordResolver.GetGlobalDynamicWordKeys(sd.MinGlobalFrequency, sd.MaxGlobalFrequency, sd.PosFilter,
                                                                FrequencyScope.From(sd)));

        candidateKeys.ExceptWith(existingKeys);
        if (!wordSets.IsEmpty)
            candidateKeys.RemoveWhere(wordSets.Covers);
        return Math.Min(candidateKeys.Count, budget);
    }

    [HttpGet("study-more-count")]
    [SwaggerOperation(Summary = "Preview card count for study-more options",
                      Description = "With sessionMode, the counts of the card types that study mode reviews, summed; without it, one card type.")]
    public async Task<IResult> GetStudyMoreCount(
        [FromQuery] string mode,
        [FromQuery] int? extraNewCards = null,
        [FromQuery] int? extraReviews = null,
        [FromQuery] int? aheadMinutes = null,
        [FromQuery] int? mistakeDays = null,
        [FromQuery] CardType cardType = CardType.Word,
        [FromQuery] StudySessionMode? sessionMode = null)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var now = DateTime.UtcNow;
        var settings = await LoadStudySettings(userId);
        var count = 0;
        foreach (var type in sessionMode is { } m ? SessionCardTypes(m) : new[] { cardType })
            count += await CountStudyMore(userId, type, settings, now, mode, extraNewCards, extraReviews, aheadMinutes, mistakeDays);

        return Results.Ok(new { count });
    }

    private async Task<int> CountStudyMore(string userId, CardType cardType, StudySettingsDto settings, DateTime now, string mode, int? extraNewCards,
                                           int? extraReviews, int? aheadMinutes, int? mistakeDays)
    {
        var (todayStart, _) = ResolveTimezone(now, settings.Timezone);
        var dueCutoff = GetDueCutoff(now, settings);
        var count = 0;

        switch (mode)
        {
            case "extraNew":
            {
                var budget = BudgetFor(settings, cardType, await LoadTodayStats(userId, todayStart, cardType), extraNewCards).NewCardBudget;
                count = cardType switch
                {
                    CardType.Word => await CountNewWords(userId, settings, await LoadActiveStudyDecks(userId, settings), null, budget,
                                                        kanaRedundancyFromAllCards: false),
                    CardType.Kanji => budget > 0 ? await CountKanjiCandidates(userId, await LoadActiveStudyDecks(userId, settings), budget) : 0,
                    _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
                };
                break;
            }

            case "extraReview":
            {
                var due = ReviewableCards(userId, cardType)
                    .Where(c => c.Due <= dueCutoff)
                    .Where(ReviewNotServedEarlySameDay(now, todayStart));
                count = Math.Min((await CountInReviewScope(userId, cardType, settings, due)).Count, extraReviews ?? 0);
                break;
            }

            case "ahead":
            {
                var aheadCutoff = dueCutoff.AddMinutes(Math.Clamp(aheadMinutes ?? 1440, 60, 10080));
                var ahead = ReviewableCards(userId, cardType)
                    .Where(c => c.State != FsrsState.New && c.Due <= aheadCutoff)
                    .Where(ReviewNotServedEarlySameDay(now, todayStart));
                count = (await CountInReviewScope(userId, cardType, settings, ahead)).Count;
                break;
            }

            case "mistakes":
            {
                var mistakes = await RecentMistakeQuery(userId, cardType, now, now.AddDays(-Math.Clamp(mistakeDays ?? 3, 1, 7)));
                count = mistakes == null ? 0 : await mistakes.CountAsync();
                break;
            }
        }

        return count;
    }

    [HttpGet("review-forecast")]
    [SwaggerOperation(Summary = "Get upcoming review forecast",
                      Description = "With mode, the card types that study mode reviews summed bucket by bucket, with the earliest next review; without it, one card type.")]
    public async Task<IResult> GetReviewForecast([FromQuery] CardType cardType = CardType.Word, [FromQuery] StudySessionMode? mode = null)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var now = DateTime.UtcNow;
        var settings = await LoadStudySettings(userId);
        var forecasts = new List<ReviewForecast>();
        foreach (var type in mode is { } m ? SessionCardTypes(m) : new[] { cardType })
            forecasts.Add(await ComputeReviewForecast(userId, type, settings, now));

        return Results.Ok(forecasts.Count == 1
                              ? forecasts[0]
                              : new ReviewForecast(forecasts.Sum(f => f.DueWithinHour), forecasts.Sum(f => f.DueToday),
                                                      forecasts.Sum(f => f.DueTomorrow), forecasts.Min(f => f.NextReviewAt),
                                                      forecasts.Any(f => f.DayBoundaryScheduling)));
    }

    private sealed record ReviewForecast(int DueWithinHour, int DueToday, int DueTomorrow, DateTime? NextReviewAt, bool DayBoundaryScheduling);

    private static IReadOnlyList<CardType> SessionCardTypes(StudySessionMode mode)
        => SessionCardType(mode) is { } only ? [only] : Enum.GetValues<CardType>();

    private async Task<ReviewForecast> ComputeReviewForecast(string userId, CardType cardType, StudySettingsDto settings, DateTime now)
    {
        var oneHour = now.AddHours(1);
        var (todayStart, _) = ResolveTimezone(now, settings.Timezone);
        var tomorrowUtc = todayStart.AddHours(24);
        var dayAfterUtc = todayStart.AddHours(48);
        var dayBoundary = settings.DayBoundaryScheduling;

        DateTime forecastBase, bucket0End, bucket1End, bucket2End;
        if (dayBoundary)
        {
            forecastBase = LocalDayStartUtc(now, settings.Timezone, 1);
            bucket0End = LocalDayStartUtc(now, settings.Timezone, 2);
            bucket1End = LocalDayStartUtc(now, settings.Timezone, 3);
            bucket2End = LocalDayStartUtc(now, settings.Timezone, 4);
        }
        else
        {
            forecastBase = now;
            bucket0End = oneHour;
            bucket1End = tomorrowUtc;
            bucket2End = dayAfterUtc;
        }

        var baseQuery = ReviewableCards(userId, cardType).Where(c => c.State != FsrsState.New && c.Due > forecastBase);

        int dueWithinHour, dueToday, dueTomorrow;
        DateTime? nextReviewAt = null;

        if (StudyDeckReviewScope.ReviewsLimitedToStudyDecks(settings, cardType))
        {
            var upcomingCards = await baseQuery
                .Where(c => c.Due <= bucket2End)
                .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.Due })
                .ToListAsync();
            var filter = await BuildDeckReviewFilter(userId, settings, upcomingCards.Select(c => (c.WordId, c.ReadingIndex)).ToList());
            var filtered = upcomingCards.Where(c => filter.Contains(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex))).ToList();

            dueWithinHour = filtered.Count(c => c.Due <= bucket0End);
            dueToday = filtered.Count(c => c.Due > bucket0End && c.Due <= bucket1End);
            dueTomorrow = filtered.Count(c => c.Due > bucket1End && c.Due <= bucket2End);

            if (dueWithinHour == 0 && dueToday == 0 && (!dayBoundary || dueTomorrow == 0))
            {
                var ordered = baseQuery.OrderBy(c => c.Due)
                    .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.Due });
                var skip = 0;
                const int pageSize = 200;
                while (true)
                {
                    var page = await ordered.Skip(skip).Take(pageSize).ToListAsync();
                    if (page.Count == 0) break;
                    var match = page.FirstOrDefault(c =>
                        filter.Contains(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex)));
                    if (match != null) { nextReviewAt = match.Due; break; }
                    skip += pageSize;
                }
            }
        }
        else
        {
            var forecast = await baseQuery
                .Where(c => c.Due <= bucket2End)
                .GroupBy(c => c.Due <= bucket0End ? 0 : c.Due <= bucket1End ? 1 : 2)
                .Select(g => new { Bucket = g.Key, Count = g.Count() })
                .ToListAsync();

            dueWithinHour = forecast.FirstOrDefault(f => f.Bucket == 0)?.Count ?? 0;
            dueToday = forecast.FirstOrDefault(f => f.Bucket == 1)?.Count ?? 0;
            dueTomorrow = forecast.FirstOrDefault(f => f.Bucket == 2)?.Count ?? 0;

            if (dueWithinHour == 0 && dueToday == 0 && (!dayBoundary || dueTomorrow == 0))
            {
                nextReviewAt = await baseQuery
                    .OrderBy(c => c.Due)
                    .Select(c => (DateTime?)c.Due)
                    .FirstOrDefaultAsync();
            }
        }

        nextReviewAt = SnapToLocalDayStart(nextReviewAt, settings);

        return new ReviewForecast(dueWithinHour, dueToday, dueTomorrow, nextReviewAt, dayBoundary);
    }

    [HttpGet("knowledge-growth")]
    [EnableRateLimiting("journey")]
    [SwaggerOperation(Summary = "Get the user's known-word or learned-kanji count over time",
                      Description = "Cumulative known words per adaptive bucket, dated from each word's first review. With cardType=Kanji, the same series over kanji cards, in the word-named fields.")]
    [ProducesResponseType(typeof(GlobalGrowthDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<GlobalGrowthDto>> GetKnowledgeGrowth(CancellationToken ct, [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Unauthorized();

        return Ok(cardType == CardType.Kanji
                      ? await coverageJourneyService.GetKanjiGrowthAsync(userId, ct)
                      : await coverageJourneyService.GetGlobalGrowthAsync(userId, ct));
    }

    [HttpGet("review-forecast-30d")]
    [SwaggerOperation(Summary = "Get review forecast bucketed by user-local day (default 30 days, optional days param clamped to [7, 365])",
                      Description = "With mode, each day counts the card types that study mode reviews, and kanjiCount the kanji among them; without it, one card type.")]
    public async Task<IResult> GetReviewForecast30d([FromQuery] int days = 30, [FromQuery] CardType cardType = CardType.Word,
                                                    [FromQuery] StudySessionMode? mode = null)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var dayCount = Math.Clamp(days, 7, 365);

        var now = DateTime.UtcNow;
        var settings = await LoadStudySettings(userId);
        var (_, offsetHours) = ResolveTimezone(now, settings.Timezone);

        var localToday = now.AddHours(offsetHours).Date;
        string DateOf(int i) => localToday.AddDays(i).ToString("yyyy-MM-dd");

        if (mode is not { } sessionMode)
        {
            var counts = await CountDuePerDay(userId, cardType, settings, localToday, offsetHours, dayCount);
            return Results.Ok(new { days = counts.Select((count, i) => (object)new { date = DateOf(i), count }).ToArray() });
        }

        var total = new int[dayCount];
        var kanji = new int[dayCount];
        foreach (var type in SessionCardTypes(sessionMode))
        {
            var counts = await CountDuePerDay(userId, type, settings, localToday, offsetHours, dayCount);
            for (var i = 0; i < dayCount; i++)
            {
                total[i] += counts[i];
                if (type == CardType.Kanji) kanji[i] += counts[i];
            }
        }

        return Results.Ok(new { days = total.Select((count, i) => (object)new { date = DateOf(i), count, kanjiCount = kanji[i] }).ToArray() });
    }

    /// <summary>Due reviews of one card type per user-local day from <paramref name="localToday"/>; anything overdue lands on day 0.</summary>
    private async Task<int[]> CountDuePerDay(string userId, CardType cardType, StudySettingsDto settings, DateTime localToday, double offsetHours,
                                             int dayCount)
    {
        var windowStartUtc = localToday.AddHours(-offsetHours);
        var windowEndUtc = localToday.AddDays(dayCount).AddHours(-offsetHours);

        var baseQuery = ReviewableCards(userId, cardType).Where(c => c.State != FsrsState.New && c.Due <= windowEndUtc);

        var counts = new int[dayCount];

        if (StudyDeckReviewScope.ReviewsLimitedToStudyDecks(settings, cardType))
        {
            var cards = await baseQuery
                .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.Due })
                .ToListAsync();
            var filter = await BuildDeckReviewFilter(userId, settings, cards.Select(c => (c.WordId, c.ReadingIndex)).ToList());
            foreach (var c in cards)
            {
                if (!filter.Contains(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex))) continue;
                var dayIndex = c.Due <= windowStartUtc ? 0 : (int)(c.Due.AddHours(offsetHours).Date - localToday).TotalDays;
                if (dayIndex >= 0 && dayIndex < dayCount) counts[dayIndex]++;
            }
        }
        else
        {
            var dues = await baseQuery.Select(c => c.Due).ToListAsync();
            foreach (var due in dues)
            {
                var dayIndex = due <= windowStartUtc ? 0 : (int)(due.AddHours(offsetHours).Date - localToday).TotalDays;
                if (dayIndex >= 0 && dayIndex < dayCount) counts[dayIndex]++;
            }
        }

        return counts;
    }

    // Retention grid for the workload curve. Spans 0.70-0.97 by default and is widened to always
    // include the user's own desired retention, so an unusually low/high setting still sees the
    // territory on both sides of its point rather than a clamped curve.
    private const double WorkloadGridLow = 0.70;
    private const double WorkloadGridHigh = 0.97;
    private const int WorkloadGridPoints = 9;
    // When the user's setting falls outside the default span we push the grid past it by this margin on
    // both sides, so the anchor point sits inside the curve instead of on the clamped edge.
    private const double WorkloadGridMargin = 0.03;
    private const int WorkloadMaxNewCardsPerDay = 200;
    // Time model: per-maturity seconds/review are learned from the user's own review durations (ms, capped
    // to drop AFK outliers), bucketed by maturity exactly like RetentionCalculator. Below the
    // per-bucket sample floor we fall back to the user's overall average, then to neutral defaults that
    // encode the usual shape (mature recall fastest, first exposures slowest).
    private const double WorkloadDefaultLearningSeconds = 8.0;
    private const double WorkloadDefaultYoungSeconds = 6.0;
    private const double WorkloadDefaultMatureSeconds = 4.0;
    private const double WorkloadReviewSecondsCap = 60.0;
    private const int WorkloadMinSamplesForSeconds = 30;

    [HttpGet("workload-curve")]
    [SwaggerOperation(Summary = "Simulate review workload (avg reviews generated per day) across a grid of desired-retention values",
                      Description = "Forward-simulates the user's current card population (optionally plus future new-card inflow) under several desired-retention settings, so the UI can show the what-if cost of changing the desired retention.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IResult> GetWorkloadCurve(
        [FromQuery] int horizonDays = 365,
        [FromQuery] bool includeNewCards = false,
        [FromQuery] bool respectStudyDecksOnly = true,
        [FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        horizonDays = Math.Clamp(horizonDays, 30, 730);

        var userSettings = await userContext.UserFsrsSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId);
        var parameterBlock = await FsrsSettingsHelper.ParameterBlockFor(userContext, userId, cardType, userSettings);
        var baseRetention = parameterBlock?.DesiredRetention is double dr and > 0 and < 1 ? dr : FsrsConstants.DefaultDesiredRetention;

        var studySettings = await LoadStudySettings(userId);
        var now = DateTime.UtcNow;

        var cardRows = await ReviewableCards(userId, cardType)
            .Where(c => c.State != FsrsState.New)
            .Select(c => new { c.WordId, c.ReadingIndex, c.State, c.Step, c.Stability, c.Difficulty, c.StabilityFast, c.Due, c.LastReview })
            .ToListAsync();

        if (respectStudyDecksOnly && StudyDeckReviewScope.ReviewsLimitedToStudyDecks(studySettings, cardType))
        {
            var filter = await BuildDeckReviewFilter(userId, studySettings, cardRows.Select(c => (c.WordId!.Value, c.ReadingIndex)).ToList());
            cardRows = cardRows
                .Where(c => filter.Contains(WordFormHelper.EncodeWordKey(c.WordId!.Value, c.ReadingIndex)))
                .ToList();
        }

        var seeds = new List<FsrsCard>(cardRows.Count);
        foreach (var c in cardRows)
        {
            seeds.Add(new FsrsCard
            {
                State = c.State,
                Step = c.Step,
                Stability = c.Stability,
                Difficulty = c.Difficulty,
                StabilityFast = c.StabilityFast,
                Due = c.Due,
                LastReview = c.LastReview,
            });
        }

        var newCardsPerDay = LimitsFor(studySettings, cardType).NewCardsPerDay;
        if (includeNewCards && newCardsPerDay > 0)
        {
            var perDay = Math.Min(newCardsPerDay, WorkloadMaxNewCardsPerDay);
            for (var day = 0; day < horizonDays; day++)
            {
                var due = now.AddDays(day);
                for (var i = 0; i < perDay; i++)
                {
                    seeds.Add(new FsrsCard
                    {
                        State = FsrsState.Learning,
                        Step = 0,
                        Stability = null,
                        Difficulty = null,
                        Due = due,
                        LastReview = null,
                    });
                }
            }
        }

        // Sample once (shared across every retention point) so the multipliers compare like-for-like.
        var total = seeds.Count;
        var scale = FsrsWorkloadSimulator.SampleInPlace(seeds, 20260612);

        // Per-maturity time model from the user's own review durations (data we already store).
        var (learningSeconds, youngSeconds, matureSeconds) = await ComputeReviewSecondsModel(userId, cardType);

        var retentions = BuildWorkloadRetentionGrid(baseRetention);
        var projByRetention = new Dictionary<double, FsrsWorkloadSimulator.WorkloadProjection>();
        foreach (var r in retentions)
        {
            var scheduler = FsrsSettingsHelper.CreateScheduler(userSettings, parameterBlock, enableFuzzing: false, desiredRetention: r);
            projByRetention[r] = FsrsWorkloadSimulator.Project(seeds, scheduler, horizonDays, now);
        }

        var sampledCount = seeds.Count;
        // Scale review flows back up from the sampled population; recall is a population-independent average
        // (mean per-card retrievability), so it reads as "share of your collection you'd recall on a day"
        // and doesn't balloon when new-card inflow grows the population.
        double ScaledReviewsPerDay(FsrsWorkloadSimulator.WorkloadProjection p) => p.ReviewsPerDay * scale;
        double RecallFraction(FsrsWorkloadSimulator.WorkloadProjection p) => sampledCount > 0 ? p.Memorized / sampledCount : 0;
        double MinutesPerDay(FsrsWorkloadSimulator.WorkloadProjection p) =>
            (p.LearningPerDay * learningSeconds + p.YoungPerDay * youngSeconds + p.MaturePerDay * matureSeconds) * scale / 60.0;

        var baseReviews = projByRetention.TryGetValue(baseRetention, out var bp) ? ScaledReviewsPerDay(bp) : 0;
        var points = retentions
            .Select(r =>
            {
                var proj = projByRetention[r];
                return new
                {
                    retention = r,
                    reviewsPerDay = Math.Round(ScaledReviewsPerDay(proj), 2),
                    minutesPerDay = Math.Round(MinutesPerDay(proj), 1),
                    recallPct = Math.Round(RecallFraction(proj) * 100, 1),
                    multiplier = baseReviews > 0 ? Math.Round(ScaledReviewsPerDay(proj) / baseReviews, 3) : 1.0,
                };
            })
            .ToArray();

        return Results.Ok(new
        {
            baseRetention,
            horizonDays,
            includeNewCards,
            sampled = seeds.Count,
            total,
            learningSeconds = Math.Round(learningSeconds, 1),
            youngSeconds = Math.Round(youngSeconds, 1),
            matureSeconds = Math.Round(matureSeconds, 1),
            points,
        });
    }

    /// <summary>
    /// Learns average seconds-per-review, split by maturity (learning / young / mature), from the user's
    /// own review-duration history, bucketed by <see cref="RetentionCalculator.Category"/>. A sparse bucket
    /// falls back to the user's overall average, and a
    /// fresh user to neutral defaults, so the curve is always populated.
    /// </summary>
    private async Task<(double LearningSeconds, double YoungSeconds, double MatureSeconds)> ComputeReviewSecondsModel(string userId, CardType cardType)
    {
        var rows = (await CardArchiveService.LoadAllReviewsAsync(userContext, userId, cardType))
                   .Where(r => r.DurationMs != null)
                   .ToList();

        double learnSum = 0, youngSum = 0, matureSum = 0;
        int learnN = 0, youngN = 0, matureN = 0;
        foreach (var cardGroup in rows.GroupBy(r => r.CardId))
        {
            DateTime? previous = null;
            foreach (var entry in cardGroup.OrderBy(e => e.ReviewUtc))
            {
                var s = Math.Min(entry.DurationMs!.Value / 1000.0, WorkloadReviewSecondsCap);
                if (s > 0)
                {
                    var category = RetentionCalculator.Category(
                        entry.State, previous is { } prev ? (entry.ReviewUtc - prev).TotalDays : null);

                    switch (category)
                    {
                        case 0: learnSum += s; learnN++; break;
                        case 2: matureSum += s; matureN++; break;
                        default: youngSum += s; youngN++; break;
                    }
                }

                previous = entry.ReviewUtc;
            }
        }

        var totalN = learnN + youngN + matureN;
        double? overall = totalN > 0 ? (learnSum + youngSum + matureSum) / totalN : null;
        double Resolve(double sum, int n, double fallback) =>
            n >= WorkloadMinSamplesForSeconds ? sum / n : overall ?? fallback;

        return (
            Resolve(learnSum, learnN, WorkloadDefaultLearningSeconds),
            Resolve(youngSum, youngN, WorkloadDefaultYoungSeconds),
            Resolve(matureSum, matureN, WorkloadDefaultMatureSeconds));
    }

    private static List<double> BuildWorkloadRetentionGrid(double baseRetention)
    {
        var low = Math.Min(WorkloadGridLow, baseRetention - WorkloadGridMargin);
        var high = Math.Max(WorkloadGridHigh, baseRetention + WorkloadGridMargin);

        var values = new SortedSet<double>();
        for (var i = 0; i < WorkloadGridPoints; i++)
        {
            var r = low + (high - low) * i / (WorkloadGridPoints - 1);
            values.Add(Math.Round(Math.Clamp(r, 0.5, 0.99), 2));
        }

        // The user's own retention is the 1x anchor and must be an exact point, even if it is not on the grid.
        values.RemoveWhere(r => Math.Abs(r - baseRetention) < 0.005);
        values.Add(baseRetention);

        return values.ToList();
    }

    [HttpGet("deck-streak")]
    [SwaggerOperation(Summary = "Get streak info and recent activity for the decks page")]
    public async Task<IResult> GetDeckStreak()
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var settings = await LoadStudySettings(userId);
        var now = DateTime.UtcNow;
        var (todayStart, offsetHours) = ResolveTimezone(now, settings.Timezone);
        var today = now.AddHours(offsetHours).Date;
        var windowStart = today.AddDays(-83);

        List<DateTime> allDates;
        List<(DateTime Date, int Count)> dailyStats;

        var rollup = await ReviewRollupHelper.TryLoadAsync(userContext, userId);
        if (rollup != null)
        {
            allDates = StudyDatesFrom(rollup);
            dailyStats = rollup.Where(d => d.LocalDate >= DateOnly.FromDateTime(windowStart))
                               .OrderBy(d => d.LocalDate)
                               .Select(d => (d.LocalDate.ToDateTime(TimeOnly.MinValue), d.ReviewCount))
                               .ToList();
        }
        else
        {
            // Includes archived history, and buckets each review at its own instant's offset exactly as the
            // rollup rebuild does, so the numbers do not shift when the backfill reaches this user.
            var timezone = FsrsSettingsHelper.ResolveTimeZone(settings.Timezone);
            var byDay = (await CardArchiveService.LoadAllReviewsAsync(userContext, userId, null))
                        .GroupBy(r => ReviewRollupHelper.LocalDateOf(r.ReviewUtc, timezone))
                        .ToList();

            allDates = byDay
                .Select(g => g.Key.ToDateTime(TimeOnly.MinValue))
                .OrderByDescending(d => d)
                .ToList();

            dailyStats = byDay
                .Where(g => g.Key >= DateOnly.FromDateTime(windowStart))
                .OrderBy(g => g.Key)
                .Select(g => (g.Key.ToDateTime(TimeOnly.MinValue), g.Count()))
                .ToList();
        }

        var totalReviewDays = allDates.Count;
        var (currentStreak, longestStreak) = ComputeStreaks(allDates, today);

        return Results.Ok(new
        {
            currentStreak,
            longestStreak,
            isNewRecord = currentStreak > 0 && currentStreak >= longestStreak,
            totalReviewDays,
            recentDays = dailyStats.Select(d => new { date = DateOnly.FromDateTime(d.Date).ToString("yyyy-MM-dd"), count = d.Count }).ToList(),
        });
    }

    [HttpGet("session-streak")]
    [SwaggerOperation(Summary = "Get current streak info for session summary")]
    public async Task<IResult> GetSessionStreak()
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var settings = await LoadStudySettings(userId);
        var now = DateTime.UtcNow;
        var (_, offsetHours) = ResolveTimezone(now, settings.Timezone);
        var today = now.AddHours(offsetHours).Date;

        var rollup = await ReviewRollupHelper.TryLoadAsync(userContext, userId);
        var recentDates = rollup != null
            ? StudyDatesFrom(rollup)
            : (await CardArchiveService.LoadAllReviewDatesAsync(userContext, userId,
                                                                FsrsSettingsHelper.ResolveTimeZone(settings.Timezone)))
              .Select(d => d.ToDateTime(TimeOnly.MinValue))
              .OrderByDescending(d => d)
              .ToList();

        var (currentStreak, longestStreak) = ComputeStreaks(recentDates, today);

        return Results.Ok(new
        {
            currentStreak,
            longestStreak,
            isNewRecord = currentStreak > 0 && currentStreak >= longestStreak,
        });
    }

    [HttpGet("retention")]
    [SwaggerOperation(Summary = "Get measured true retention (overall / young / mature) over 30d, 90d, all-time and a monthly series")]
    public async Task<IResult> GetRetention([FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var settings = await LoadStudySettings(userId);
        var now = DateTime.UtcNow;
        var (_, offsetHours) = ResolveTimezone(now, settings.Timezone);

        var userSettings = await FsrsSettingsHelper.LoadParameterBlockAsync(userContext, userId, cardType);
        var desiredRetention = userSettings?.DesiredRetention is double dr and > 0 and < 1 ? dr : FsrsConstants.DefaultDesiredRetention;


        var entries = (await CardArchiveService.LoadAllReviewsAsync(userContext, userId, cardType))
            .Select(r => new RetentionCalculator.ReviewEntry(
                        r.CardId, r.ReviewUtc, r.Rating == FsrsRating.Again, (int)r.Rating, r.DurationMs, r.State));

        var result = RetentionCalculator.Compute(entries, offsetHours, now);

        return Results.Ok(new
        {
            desiredRetention,
            matureThresholdDays = RetentionCalculator.MatureThresholdDays,
            windows = new
            {
                last30 = MapWindow(result.Last30),
                last90 = MapWindow(result.Last90),
                all = MapWindow(result.AllTime),
            },
            weekly = result.Weekly.Select(MapPeriod),
            monthly = result.Monthly.Select(MapPeriod),
            answerButtons = new
            {
                last30 = MapAnswerButtons(result.AnswerButtons.Last30),
                last90 = MapAnswerButtons(result.AnswerButtons.Last90),
                all = MapAnswerButtons(result.AnswerButtons.All),
            },
            hourly = new
            {
                last30 = MapHourly(result.Hourly.Last30),
                last90 = MapHourly(result.Hourly.Last90),
                all = MapHourly(result.Hourly.All),
            },
            reviewTime = new
            {
                // Bucket labels are window-invariant, so they live once at the top level.
                bucketLabels = ReviewTimeBucketLabels,
                last30 = MapReviewTime(result.ReviewTime.Last30),
                last90 = MapReviewTime(result.ReviewTime.Last90),
                all = MapReviewTime(result.ReviewTime.All),
            },
            today = new
            {
                reviews = result.Today.Reviews,
                again = result.Today.Again,
                retention = MapBucket(result.Today.Retention),
                minutes = result.Today.Minutes,
                newCards = result.Today.NewCards,
            },
        });
    }

    private static object MapPeriod(RetentionCalculator.PeriodRetention p) => new
    {
        period = p.Period,
        overall = MapBucket(p.Overall),
        young = MapBucket(p.Young),
        mature = MapBucket(p.Mature),
        grades = p.Grades,
    };

    private static object MapWindow(RetentionCalculator.RetentionWindow w) => new
    {
        overall = MapBucket(w.Overall),
        young = MapBucket(w.Young),
        mature = MapBucket(w.Mature),
    };

    private static object MapBucket(RetentionCalculator.RetentionBucket b) => new
    {
        total = b.Total,
        passed = b.Passed,
        retention = b.Retention,
    };

    private static readonly string[] ReviewTimeBucketLabels =
        ["<1s", "1–2s", "2–3s", "3–5s", "5–8s", "8–12s", "12–20s", "20–30s", "30–60s", "60s+"];

    private static object MapAnswerButtons(RetentionCalculator.AnswerButtons a) => new
    {
        learning = a.Learning,
        young = a.Young,
        mature = a.Mature,
    };

    private static object MapHourly(IReadOnlyList<RetentionCalculator.HourlyBucket> hourly) =>
        hourly.Select(h => new { count = h.Count, retention = MapBucket(h.Retention) });

    private static object MapReviewTime(RetentionCalculator.ReviewTimeStats rt) => new
    {
        buckets = rt.Buckets,
        averageSeconds = rt.AverageSeconds,
        totalHours = rt.TotalHours,
        count = rt.Count,
    };

    // Stability histogram edges in days: <1, 1–3, 3–7, 7–14, 14–30, 30–60, 60–90, 90–180, 180–365, ≥365.
    private static readonly double[] StabilityEdgesDays = [1, 3, 7, 14, 30, 60, 90, 180, 365];

    [HttpGet("card-stats")]
    [SwaggerOperation(Summary = "Get card state counts plus difficulty / stability / retrievability histograms for the SRS stats page",
                      Description = "dueCount counts learning, review and relearning cards due before the end of the user's local day.")]
    public async Task<IResult> GetCardStats([FromQuery] CardType cardType = CardType.Word)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var userSettings = await FsrsSettingsHelper.LoadAsync(userContext, userId);
        var parameterBlock = await FsrsSettingsHelper.ParameterBlockFor(userContext, userId, cardType, userSettings);
        var scheduler = FsrsSettingsHelper.CreateScheduler(userSettings, parameterBlock, enableFuzzing: false);

        var now = DateTime.UtcNow;
        var studySettings = FsrsSettingsHelper.GetStudySettings(userSettings);
        var leechThreshold = studySettings.LeechThreshold;
        var tomorrowStart = FsrsSettingsHelper.LocalDayStartUtc(now, studySettings.Timezone, daysOffset: 1);

        var cards = await userContext.CardsOfType(cardType)
            .AsNoTracking()
            .Where(c => c.UserId == userId)
            .Select(c => new { c.WordId, c.ReadingIndex, c.KanjiCharacter, c.State, c.Stability, c.Difficulty, c.StabilityFast, c.Due, c.LastReview, c.Lapses })
            .ToListAsync();

        int newCount = 0, learning = 0, relearning = 0, young = 0, mature = 0, suspended = 0, mastered = 0, blacklisted = 0, dueCount = 0;

        var difficultyValues = new List<double>();
        var stabilityValues = new List<double>();
        var difficultyBuckets = new int[20];
        var stabilityBuckets = new int[StabilityEdgesDays.Length + 1];

        var retrievabilityBuckets = new int[20];
        var retrievabilityValues = new List<double>();
        double retrievabilitySum = 0;
        int masteredCount = 0;

        int activeLeeches = 0, suspendedLeeches = 0, recoveredLeeches = 0;
        var leechCards = new List<(int? WordId, byte ReadingIndex, string? Kanji, int Lapses, FsrsState State)>();

        foreach (var c in cards)
        {
            var memory = new FsrsCard
            {
                State = c.State, Stability = c.Stability, Difficulty = c.Difficulty, StabilityFast = c.StabilityFast,
                LastReview = c.LastReview, Due = c.Due
            };
            double? stabilityDays = c.Stability != null ? scheduler.GetStabilityDays(memory) : null;

            if (leechThreshold > 0 && c.Lapses >= leechThreshold
                && c.State is not (FsrsState.Mastered or FsrsState.Blacklisted))
            {
                if ((stabilityDays ?? 0) >= RetentionCalculator.MatureThresholdDays)
                {
                    recoveredLeeches++;
                }
                else
                {
                    if (c.State == FsrsState.Suspended) suspendedLeeches++;
                    else activeLeeches++;
                    leechCards.Add((c.WordId, c.ReadingIndex, c.KanjiCharacter, c.Lapses, c.State));
                }
            }

            if ((c.State is FsrsState.Learning or FsrsState.Review or FsrsState.Relearning) && c.Due < tomorrowStart)
                dueCount++;

            switch (c.State)
            {
                case FsrsState.New: newCount++; break;
                case FsrsState.Learning: learning++; break;
                case FsrsState.Relearning: relearning++; break;
                case FsrsState.Suspended: suspended++; break;
                case FsrsState.Mastered: mastered++; masteredCount++; break;
                case FsrsState.Blacklisted: blacklisted++; break;
                case FsrsState.Review:
                    if (KnownWordRules.IsMatureInterval(c.Due, c.LastReview)) mature++;
                    else young++;
                    break;
            }

            if (c.Difficulty is { } d)
            {
                difficultyValues.Add(d);
                var pct = Math.Clamp((d - 1) / 9 * 100, 0, 100);
                var idx = Math.Min((int)(pct / 5), 19);
                difficultyBuckets[idx]++;
            }

            if (stabilityDays is { } s)
            {
                stabilityValues.Add(s);
                var bucket = StabilityEdgesDays.Length;
                for (var i = 0; i < StabilityEdgesDays.Length; i++)
                {
                    if (s < StabilityEdgesDays[i]) { bucket = i; break; }
                }
                stabilityBuckets[bucket]++;
            }

            if (c.Stability != null && c.LastReview != null
                && c.State is FsrsState.Review or FsrsState.Relearning)
            {
                var r = scheduler.GetCardRetrievability(memory, now);
                retrievabilityValues.Add(r);
                retrievabilitySum += r;
                var pct = Math.Clamp(r * 100, 0, 100);
                var idx = Math.Min((int)(pct / 5), 19);
                retrievabilityBuckets[idx]++;
            }
        }

        var total = cards.Count;

        var topLeeches = leechCards
            .OrderByDescending(l => l.Lapses)
            .Take(10)
            .ToList();
        var leechForms = topLeeches.Count > 0 && cardType == CardType.Word
            ? await WordFormHelper.LoadWordForms(context, topLeeches.Select(l => l.WordId!.Value).Distinct().ToList())
            : new Dictionary<(int, short), JmDictWordForm>();

        return Results.Ok(new
        {
            stateCounts = new
            {
                @new = newCount,
                learning,
                relearning,
                young,
                mature,
                suspended,
                mastered,
                blacklisted,
                total,
            },
            dueCount,
            difficulty = new
            {
                buckets = difficultyBuckets,
                medianPct = Median(difficultyValues) is { } md ? (double?)Math.Clamp((md - 1) / 9 * 100, 0, 100) : null,
                count = difficultyValues.Count,
            },
            stability = new
            {
                buckets = stabilityBuckets,
                bucketLabels = new[] { "<1d", "1–3d", "3–7d", "1–2w", "2–4w", "1–2mo", "2–3mo", "3–6mo", "6–12mo", "1y+" },
                medianDays = Median(stabilityValues),
                count = stabilityValues.Count,
            },
            retrievability = new
            {
                buckets = retrievabilityBuckets,
                averagePct = retrievabilityValues.Count > 0 ? (double?)(retrievabilitySum / retrievabilityValues.Count * 100) : null,
                estimatedKnowledge = (int)Math.Round(retrievabilitySum),
                count = retrievabilityValues.Count,
                masteredCount,
            },
            leeches = new
            {
                threshold = leechThreshold,
                active = activeLeeches,
                suspended = suspendedLeeches,
                recovered = recoveredLeeches,
                top = cardType switch
                {
                    CardType.Word => topLeeches.Select(l => (object)new
                    {
                        wordId = l.WordId!.Value,
                        readingIndex = l.ReadingIndex,
                        wordText = leechForms.GetValueOrDefault((l.WordId!.Value, l.ReadingIndex))?.Text ?? "",
                        lapses = l.Lapses,
                        state = (int)l.State,
                    }).ToList(),
                    CardType.Kanji => topLeeches.Select(l => (object)new { character = l.Kanji!, lapses = l.Lapses, state = (int)l.State }).ToList(),
                    _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
                },
            },
        });
    }

    private static double? Median(List<double> values)
    {
        if (values.Count == 0) return null;
        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }

    private static (int currentStreak, int longestStreak) ComputeStreaks(List<DateTime> sortedDatesDesc, DateTime today)
    {
        if (sortedDatesDesc.Count == 0)
            return (0, 0);

        var currentStreak = 0;
        var checkDate = today;

        if (sortedDatesDesc[0].Date != today)
        {
            if (sortedDatesDesc[0].Date == today.AddDays(-1))
                checkDate = today.AddDays(-1);
            else
                goto longestOnly;
        }

        foreach (var date in sortedDatesDesc)
        {
            if (date.Date == checkDate)
            {
                currentStreak++;
                checkDate = checkDate.AddDays(-1);
            }
            else if (date.Date < checkDate)
                break;
        }

        longestOnly:

        var longest = 0;
        var streak = 1;
        for (var i = 1; i < sortedDatesDesc.Count; i++)
        {
            if (sortedDatesDesc[i - 1].Date.AddDays(-1) == sortedDatesDesc[i].Date)
                streak++;
            else
            {
                longest = Math.Max(longest, streak);
                streak = 1;
            }
        }
        longest = Math.Max(longest, streak);

        return (currentStreak, Math.Max(longest, currentStreak));
    }

    private static List<DateTime> StudyDatesFrom(List<UserReviewDaily> rollup)
        => rollup.Select(d => d.LocalDate.ToDateTime(TimeOnly.MinValue))
                 .OrderByDescending(d => d)
                 .ToList();

    private static (DateTime dayStart, double offsetHours) ResolveTimezone(DateTime utcNow, string? timezone)
        => (FsrsSettingsHelper.LocalDayStartUtc(utcNow, timezone), FsrsSettingsHelper.ResolveOffsetHours(utcNow, timezone));

    private static DateTime LocalDayStartUtc(DateTime utcNow, string? timezone, int daysOffset)
        => FsrsSettingsHelper.LocalDayStartUtc(utcNow, timezone, daysOffset);

    private static DateTime GetDueCutoff(DateTime utcNow, StudySettingsDto settings)
        => SrsDueWindow.ReviewCutoff(utcNow, settings);

    private static DateTime GetLearnAheadCutoff(DateTime utcNow, StudySettingsDto settings)
        => SrsDueWindow.LearningCutoff(utcNow, settings);

    /// <summary>Day-boundary and review-ahead cutoffs serve cards early; a Review card graded today (FSRS-7 can schedule it minutes out) waits for its real due time, or it would loop within the session.</summary>
    private static Expression<Func<FsrsCard, bool>> ReviewNotServedEarlySameDay(DateTime utcNow, DateTime todayStart)
        => c => c.Due <= utcNow
                || c.State == FsrsState.Learning
                || c.State == FsrsState.Relearning
                || !c.LastReview.HasValue
                || c.LastReview < todayStart;

    private static FrequencyScope StaticOrderSource(UserStudyDeck studyDeck, FrequencyScope accountDefault) =>
        studyDeck.DeckType == StudyDeckType.StaticWordList ? accountDefault : default;

    private async Task<List<(int WordId, short ReadingIndex, int Occurrences)>> SortByFrequency(
        List<(int WordId, short ReadingIndex, int Occurrences)> items, FrequencyScope scope, SortOrder sortOrder)
    {
        var keys = await deckWordResolver.LoadFrequencyOrderKeys(items.Select(i => i.WordId).Distinct().ToList(), scope);
        if (sortOrder == SortOrder.Ascending)
            return items.OrderBy(i => keys.For(i.WordId, (byte)i.ReadingIndex)).ToList();

        return items.Select(i => (Item: i, Key: keys.For(i.WordId, (byte)i.ReadingIndex)))
                    .OrderBy(x => x.Key.Scoped == int.MaxValue)
                    .ThenByDescending(x => x.Key.Scoped)
                    .ThenBy(x => x.Key.Global == int.MaxValue)
                    .ThenByDescending(x => x.Key.Global)
                    .Select(x => x.Item)
                    .ToList();
    }

    private static SrsDueWindow GetDueWindow(DateTime utcNow, StudySettingsDto settings)
        => SrsDueWindow.At(utcNow, settings);

    private static DateTime? SnapToLocalDayStart(DateTime? utc, StudySettingsDto settings)
    {
        if (!utc.HasValue || !settings.DayBoundaryScheduling) return utc;
        var (dayStart, _) = ResolveTimezone(utc.Value, settings.Timezone);
        return dayStart;
    }

    [HttpPost("card-examples")]
    [SwaggerOperation(Summary = "Get example sentences for specific word pairs")]
    public async Task<IResult> GetCardExamples([FromBody] CardExamplesRequest request,
                                               [FromServices] ISentenceTokenService sentenceTokens)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (request.Pairs is not { Count: > 0 and <= 20 }) return Results.BadRequest();

        var pairWordIds = request.Pairs.Select(p => p.WordId).Distinct().ToList();

        var customSentences = await userContext.UserExampleSentences
            .AsNoTracking()
            .Where(e => e.UserId == userId && pairWordIds.Contains(e.WordId))
            .ToListAsync();

        var customByKey = customSentences
            .GroupBy(e => $"{e.WordId}-{e.ReadingIndex}")
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new Dictionary<string, StudyExampleSentenceDto>();
        var remainingPairs = new List<CardExamplesRequest.WordPair>();

        foreach (var pair in request.Pairs)
        {
            var key = $"{pair.WordId}-{pair.ReadingIndex}";
            if (customByKey.TryGetValue(key, out var customs) && customs.Count > 0)
            {
                var picked = customs[Random.Shared.Next(customs.Count)];
                result[key] = BuildCustomStudyExample(picked);
            }
            else
            {
                remainingPairs.Add(pair);
            }
        }

        if (remainingPairs.Count == 0)
            return Results.Ok(new CardExamplesResponse { Examples = result });

        var settings = await LoadStudySettings(userId);
        var randomSource = settings.ExampleSentenceSource == ExampleSentenceSource.Random;

        var studyDeckIdArray = randomSource ? [] : await ActiveStudyDeckSentenceSources(userId);

        var pairForms = remainingPairs.Select(p => (p.WordId, ReadingIndex: (byte)p.ReadingIndex)).Distinct().ToList();

        var servedKeys = await sessionService.GetServedCards(userId, pairForms.Select(f => WordFormHelper.EncodeWordKey(f.WordId, f.ReadingIndex)).ToList());
        bool IsServed(int wordId, byte readingIndex) => servedKeys.Contains(WordFormHelper.EncodeWordKey(wordId, readingIndex));

        var studyCandidates = studyDeckIdArray.Length > 0
            ? await StudyDeckCandidates(pairForms, studyDeckIdArray, IsServed)
            : new Dictionary<int, List<long>>();
        var studyExampleIds = studyCandidates.Values.SelectMany(ids => ids).ToList();

        var corpusExampleIds = new List<long>();
        var corpusForms = pairForms.Where(f => !studyCandidates.ContainsKey(ExampleSentenceTokens.WordKey(f.WordId, f.ReadingIndex)));
        foreach (var group in corpusForms.GroupBy(f => IsServed(f.WordId, f.ReadingIndex)))
        {
            var want = group.Key ? IPlusOnePoolSize : randomSource ? RandomSourcePoolSize : 1;
            var sampled = await SentenceSampler.SampleAsync(context,
                                                            group.Select(f => ExampleSentenceTokens.WordKey(f.WordId, f.ReadingIndex)).ToList(),
                                                            want);
            corpusExampleIds.AddRange(sampled.Values.SelectMany(ids => ids));
        }

        var exampleIds = studyExampleIds.Concat(corpusExampleIds).Distinct().ToList();

        if (exampleIds.Count == 0)
            return Results.Ok(new CardExamplesResponse { Examples = result });

        var sentences = await context.ExampleSentences
            .AsNoTracking()
            .Where(es => exampleIds.Contains(es.SentenceId))
            .ToDictionaryAsync(es => es.SentenceId);

        var studyIdSet = studyExampleIds.ToHashSet();

        // One sentence per form, picked at random so a form several study decks cover is not always answered by the
        // same deck; study-deck candidates answer the form whenever any exist, the corpus sample only otherwise.
        var pools = FormMatches(sentences.Values, pairForms)
            .GroupBy(m => (m.WordId, m.ReadingIndex))
            .Select(g => g.Where(m => studyIdSet.Contains(m.SentenceId)).ToList() is { Count: > 0 } study ? study : g.ToList())
            .ToList();

        var servedCandidates = pools.SelectMany(p => p).Where(m => IsServed(m.WordId, m.ReadingIndex)).ToList();
        var unknownCounts = servedCandidates.Count > 0
            ? await sentenceTokens.CountUnknownAsync(servedCandidates.Select(m => (m.SentenceId, m.WordId, sentences[m.SentenceId].Tokens)))
            : [];

        bool IsIPlusOne(FormMatch m) => unknownCounts.GetValueOrDefault((m.SentenceId, m.WordId), -1) == 0;

        var matches = pools.Select(pool =>
            {
                var readable = pool.Where(IsIPlusOne).ToList();
                var from = readable.Count > 0 ? readable : pool;
                return from[Random.Shared.Next(from.Count)];
            })
            .ToList();

        var exampleDeckIds = matches.Select(m => sentences[m.SentenceId].DeckId).Distinct().ToList();
        var exampleDecks = await context.Decks.AsNoTracking()
            .Where(d => exampleDeckIds.Contains(d.DeckId))
            .Select(d => new DeckProjection(d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.MediaType, d.ParentDeckId))
            .ToDictionaryAsync(d => d.DeckId);
        var missingParentIds = exampleDecks.Values
            .Where(d => d.ParentDeckId is { } p && !exampleDecks.ContainsKey(p))
            .Select(d => d.ParentDeckId!.Value)
            .Distinct()
            .ToList();
        if (missingParentIds.Count > 0)
        {
            await foreach (var parent in context.Decks.AsNoTracking()
                               .Where(d => missingParentIds.Contains(d.DeckId))
                               .Select(d => new DeckProjection(d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.MediaType, d.ParentDeckId))
                               .AsAsyncEnumerable())
                exampleDecks[parent.DeckId] = parent;
        }

        foreach (var match in matches)
        {
            var example = BuildStudyExampleSentence(match, sentences[match.SentenceId], exampleDecks, exampleDecks);
            example.IsIPlusOne = IsIPlusOne(match);
            result.TryAdd($"{match.WordId}-{match.ReadingIndex}", example);
        }

        var corpusExamples = result.Values.Where(e => !e.IsCustom).ToList();
        var furigana = await sentenceTokens.BuildFuriganaDtosAsync(
            corpusExamples.Select(e => (e.SentenceId, e.Text, (byte[]?)sentences.GetValueOrDefault(e.SentenceId)?.Tokens)));
        foreach (var example in corpusExamples)
        {
            var annotations = furigana.GetValueOrDefault(example.SentenceId);
            example.Furigana = annotations?.Furigana;
            example.Words = annotations?.Words;
        }

        return Results.Ok(new CardExamplesResponse { Examples = result });
    }

    /// <summary>
    /// Extra example sentences for one form. Active study decks come first only when the sentence origin
    /// setting is StudyDecks; under Random the study decks carry no weight at all.
    /// </summary>
    [HttpPost("word-example-sentences")]
    [EnableRateLimiting("heavy")]
    [SwaggerOperation(Summary = "Get example sentences for a word, honouring the sentence origin setting")]
    [ProducesResponseType(typeof(ExampleSentencesByDifficultyResponse), StatusCodes.Status200OK)]
    public async Task<IResult> GetWordExampleSentences([FromBody] WordExampleSentencesRequest request,
                                                       [FromServices] ISentenceTokenService sentenceTokens)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (request.ExcludedDeckIds.Count > 500) return Results.BadRequest();

        var settings = await LoadStudySettings(userId);
        var studyDeckIds = settings.ExampleSentenceSource == ExampleSentenceSource.Random
            ? []
            : await ActiveStudyDeckSentenceSources(userId);

        var take = Math.Clamp(request.Take, 1, 20);
        var readingIndex = (byte)request.ReadingIndex;
        var served = (await sessionService.GetServedCards(userId, [WordFormHelper.EncodeWordKey(request.WordId, readingIndex)])).Count > 0;

        // Only the first page of a served card leads with i+1 sentences; later pages stay random or walk the difficulty bands.
        var readable = request.ReadableFirst && served
            ? await exampleSentences.GetReadableAsync(request.WordId, request.ReadingIndex, request.ExcludedDeckIds, take, studyDeckIds)
            : [];
        var remaining = take - readable.Count;
        var excludedDeckIds = request.ExcludedDeckIds
                                     .Concat(readable.Select(s => s.SourceDeckParent?.DeckId ?? s.SourceDeck?.DeckId).OfType<int>())
                                     .Distinct()
                                     .ToList();

        if (request.Sorting == ExampleSentenceSorting.Random)
        {
            var sentences = remaining > 0
                ? await exampleSentences.GetRandomAsync(request.WordId, request.ReadingIndex, excludedDeckIds, null, remaining, studyDeckIds)
                : [];
            if (served) await FlagIPlusOne(request.WordId, sentences, sentenceTokens);
            return Results.Ok(new ExampleSentencesByDifficultyResponse { Sentences = [..readable, ..sentences] });
        }

        var readableByDifficulty = request.Descending
            ? readable.OrderByDescending(s => s.Difficulty).ToList()
            : readable.OrderBy(s => s.Difficulty).ToList();

        if (remaining == 0)
        {
            // No band was searched, so the cursor stays put and the next page starts the walk from the requested band.
            var cursor = request.Descending ? request.MaxDifficulty : request.MinDifficulty;
            return Results.Ok(new ExampleSentencesByDifficultyResponse
            {
                MinDifficulty = request.MinDifficulty,
                MaxDifficulty = request.MaxDifficulty,
                SearchedBandMin = cursor,
                SearchedBandMax = cursor,
                Sentences = readableByDifficulty
            });
        }

        var byDifficulty = await exampleSentences.GetByDifficultyAsync(request.WordId, request.ReadingIndex, excludedDeckIds,
                                                                       null, request.MinDifficulty, request.MaxDifficulty,
                                                                       request.Descending, remaining, studyDeckIds);
        if (served) await FlagIPlusOne(request.WordId, byDifficulty.Sentences, sentenceTokens);
        byDifficulty.Sentences = [..readableByDifficulty, ..byDifficulty.Sentences];
        return Results.Ok(byDifficulty);
    }

    private async Task FlagIPlusOne(int wordId, List<ExampleSentenceDto> sentences, ISentenceTokenService sentenceTokens)
    {
        if (sentences.Count == 0) return;

        var ids = sentences.Select(s => s.SentenceId).ToList();
        var tokens = await context.ExampleSentences
            .AsNoTracking()
            .Where(s => ids.Contains(s.SentenceId))
            .Select(s => new { s.SentenceId, s.Tokens })
            .ToListAsync();
        var unknownCounts = await sentenceTokens.CountUnknownAsync(tokens.Select(t => (t.SentenceId, wordId, t.Tokens)));

        foreach (var sentence in sentences)
            sentence.IsIPlusOne = unknownCounts.GetValueOrDefault((sentence.SentenceId, wordId), -1) == 0;
    }

    /// <summary>Active media study decks, active media group decks' members and an active Smart Deck's source titles, plus their subdecks, since a multi-volume title keeps its sentences on its volumes.</summary>
    private async Task<int[]> ActiveStudyDeckSentenceSources(string userId)
    {
        var activeDecks = await userContext.UserStudyDecks
            .AsNoTracking()
            .Where(sd => sd.UserId == userId && sd.IsActive
                         && (sd.DeckType == StudyDeckType.MediaDeck || sd.DeckType == StudyDeckType.MediaGroup || sd.DeckType == StudyDeckType.Smart))
            .ToListAsync();

        var deckIds = (await wordSources.ResolveAsync(activeDecks)).Values.SelectMany(src => src.DeckIds).ToList();
        if (activeDecks.Any(sd => sd.DeckType == StudyDeckType.Smart))
        {
            var sources = await smartDeckBuilder.LoadSourcesCached(userId);
            deckIds.AddRange(sources.Titles.Select(t => t.ParentDeckId));
        }

        deckIds = deckIds.Distinct().ToList();
        if (deckIds.Count == 0) return [];

        var subdeckIds = await context.Decks
            .AsNoTracking()
            .Where(d => d.ParentDeckId.HasValue && deckIds.Contains(d.ParentDeckId.Value))
            .Select(d => d.DeckId)
            .ToListAsync();

        return deckIds.Union(subdeckIds).ToArray();
    }

    private record DeckProjection(int DeckId, string OriginalTitle, string? RomajiTitle, string? EnglishTitle, MediaType MediaType, int? ParentDeckId);

    private record TodayReviewStats(int ReviewsToday, int UniqueCardsToday, int NewCardsToday);

    private async Task<TodayReviewStats> LoadTodayStats(string userId, DateTime todayStart, CardType cardType = CardType.Word)
        => (await LoadTodayStatsByType(userId, todayStart, cardType))[cardType];

    /// <summary>A card is new today when it has no review before <paramref name="todayStart"/>; ReviewsToday counts only reviews of the other cards. A null <paramref name="cardType"/> covers both types; a type left out counts as zero.</summary>
    private async Task<Dictionary<CardType, TodayReviewStats>> LoadTodayStatsByType(string userId, DateTime todayStart, CardType? cardType)
    {
        var logs = (cardType is { } only ? userContext.ReviewLogsOf(only) : userContext.FsrsReviewLogs)
            .AsNoTracking()
            .Where(l => l.Card.UserId == userId && l.ReviewDateTime >= todayStart);

        var perCard = await logs
            .GroupBy(l => new { l.CardId, l.Card.CardType })
            .Select(g => new
            {
                g.Key.CardType,
                Count = g.Count(),
                HadEarlier = userContext.FsrsReviewLogs.Any(p => p.CardId == g.Key.CardId && p.ReviewDateTime < todayStart)
            })
            .ToListAsync();

        return Enum.GetValues<CardType>().ToDictionary(type => type, type =>
        {
            var ofType = perCard.Where(c => c.CardType == type).ToList();
            return new TodayReviewStats(
                ofType.Where(c => c.HadEarlier).Sum(c => c.Count),
                ofType.Count(c => c.HadEarlier),
                ofType.Count(c => !c.HadEarlier));
        });
    }

    private sealed class HeldForm
    {
        public int WordId { get; set; }
        public short ReadingIndex { get; set; }
        public int DeckId { get; set; }
    }

    private sealed class KeyedSentenceRow
    {
        public long SentenceId { get; set; }
        public int[] WordKeys { get; set; } = [];
    }

    private record FormMatch(long SentenceId, int WordId, byte ReadingIndex, byte Position, byte Length);

    /// <summary>Up to a pool of random sentences per form from the given study decks, keyed by WordKey; a wider pool for served cards, which get an i+1 pick.</summary>
    private async Task<Dictionary<int, List<long>>> StudyDeckCandidates(List<(int WordId, byte ReadingIndex)> forms, int[] studyDeckIds,
                                                       Func<int, byte, bool> isServed)
    {
        List<KeyedSentenceRow> rows;
        if (context.Database.ProviderName?.Contains("Npgsql") == true)
        {
            // DeckWords answers "which study decks hold which form" from one covering index, so forms no
            // study deck contains never reach the sentence table and the query is skipped outright.
            var held = await context.Database
                .SqlQueryRaw<HeldForm>(@"
                    SELECT dw.""WordId"" AS ""WordId"", dw.""ReadingIndex"" AS ""ReadingIndex"", dw.""DeckId"" AS ""DeckId""
                    FROM unnest({0}::int[], {1}::smallint[]) AS v(wid, ri)
                    JOIN jiten.""DeckWords"" dw
                      ON dw.""WordId"" = v.wid AND dw.""ReadingIndex"" = v.ri AND dw.""DeckId"" = ANY({2})
                ", forms.Select(f => f.WordId).ToArray(), forms.Select(f => (short)f.ReadingIndex).ToArray(), studyDeckIds)
                .ToListAsync();
            if (held.Count == 0) return new();

            var heldKeys = held.Select(h => ExampleSentenceTokens.WordKey(h.WordId, (byte)h.ReadingIndex)).Distinct().ToArray();

            // The held decks' rows are materialised first: letting the planner probe the GIN index instead builds a
            // bitmap of every sentence holding any of the forms, which for a common word is millions of rows.
            rows = await context.Database
                .SqlQueryRaw<KeyedSentenceRow>(@"
                    WITH deck_rows AS MATERIALIZED (
                        SELECT es.""SentenceId"", es.""WordKeys"" FROM jiten.""ExampleSentences"" es WHERE es.""DeckId"" = ANY({0})
                    )
                    SELECT ""SentenceId"", ""WordKeys"" FROM deck_rows WHERE ""WordKeys"" && {1}",
                    held.Select(h => h.DeckId).Distinct().ToArray(), heldKeys)
                .ToListAsync();
        }
        else
        {
            var keys = forms.Select(f => ExampleSentenceTokens.WordKey(f.WordId, f.ReadingIndex)).ToArray();
            rows = await context.ExampleSentences
                .AsNoTracking()
                .Where(es => studyDeckIds.Contains(es.DeckId) && es.WordKeys.Any(k => keys.Contains(k)))
                .Select(es => new KeyedSentenceRow { SentenceId = es.SentenceId, WordKeys = es.WordKeys })
                .ToListAsync();
        }

        var byKey = new Dictionary<int, List<long>>();
        foreach (var (wordId, readingIndex) in forms)
        {
            var key = ExampleSentenceTokens.WordKey(wordId, readingIndex);
            var ids = rows.Where(r => Array.BinarySearch(r.WordKeys, key) >= 0)
                          .Select(r => r.SentenceId)
                          .OrderBy(_ => Random.Shared.Next())
                          .Take(isServed(wordId, readingIndex) ? IPlusOnePoolSize : RandomSourcePoolSize)
                          .ToList();
            if (ids.Count > 0) byKey[key] = ids;
        }

        return byKey;
    }

    private static List<FormMatch> FormMatches(IEnumerable<ExampleSentence> sentences, List<(int WordId, byte ReadingIndex)> forms)
    {
        var matches = new List<FormMatch>();
        foreach (var sentence in sentences)
        {
            var tokens = ExampleSentenceTokens.Decode(sentence.Tokens);
            foreach (var (wordId, readingIndex) in forms)
            {
                if (ExampleSentenceTokens.FindForm(tokens, wordId, readingIndex) is { } token)
                    matches.Add(new FormMatch(sentence.SentenceId, wordId, readingIndex, token.Position, token.Length));
            }
        }

        return matches;
    }

    private static StudyExampleSentenceDto BuildStudyExampleSentence(
        FormMatch match,
        ExampleSentence sentence,
        Dictionary<int, DeckProjection> decks,
        Dictionary<int, DeckProjection> parentDecks)
    {
        var dto = new StudyExampleSentenceDto
        {
            SentenceId = sentence.SentenceId,
            Text = sentence.Text,
            WordPosition = match.Position,
            WordLength = match.Length
        };

        if (decks.TryGetValue(sentence.DeckId, out var deck))
        {
            dto.SourceDeck = new StudyExampleSourceDto
            {
                DeckId = deck.DeckId,
                OriginalTitle = deck.OriginalTitle,
                RomajiTitle = deck.RomajiTitle,
                EnglishTitle = deck.EnglishTitle,
                MediaType = (int)deck.MediaType
            };

            if (deck.ParentDeckId != null && parentDecks.TryGetValue(deck.ParentDeckId.Value, out var parent))
            {
                dto.SourceParent = new StudyExampleSourceDto
                {
                    DeckId = parent.DeckId,
                    OriginalTitle = parent.OriginalTitle,
                    RomajiTitle = parent.RomajiTitle,
                    EnglishTitle = parent.EnglishTitle,
                    MediaType = (int)parent.MediaType
                };
            }
        }

        return dto;
    }

    private static StudyExampleSentenceDto BuildCustomStudyExample(UserExampleSentence custom)
    {
        var plainText = custom.Text.Replace("**", "");

        return new StudyExampleSentenceDto
        {
            SentenceId = -custom.UserExampleSentenceId,
            Text = plainText,
            WordPosition = -1,
            WordLength = 0,
            IsCustom = true,
            CustomSource = custom.Source,
            CustomText = custom.Text
        };
    }

    private async Task<T> CountWithFactoryContext<T>(Func<JitenDbContext, UserDbContext, ICurrentUserService, Task<T>> query,
                                                     SemaphoreSlim gate)
    {
        await gate.WaitAsync();
        try
        {
            await using var ctx = await contextFactory.CreateDbContextAsync();
            await using var uCtx = await userContextFactory.CreateDbContextAsync();
            var userService = new CurrentUserService(httpContextAccessor, ctx, uCtx, wordFormCache, derivationCache,
                                                     memoryCache, wordSetCache);
            return await query(ctx, uCtx, userService);
        }
        finally
        {
            gate.Release();
        }
    }

    private Task<Dictionary<(int Min, int Max), HashSet<long>>> LoadGlobalFrequencyRanges(List<UserStudyDeck> studyDecks)
        => studyDeckReviewScope.LoadGlobalFrequencyRanges(studyDecks);

    /// <summary>Null when the requested frequency source is usable; otherwise the error to return.</summary>
    private Task<IResult?> ValidateFrequencySource(string userId, int? frequencyMediaType, long? frequencyListId)
        => FrequencySourceValidator.Validate(userContext, backgroundJobs, userId, frequencyMediaType, frequencyListId);

    /// <summary>Null when the group exists, the media types are known and every excluded deck sits in the group; otherwise the error to return.</summary>
    private async Task<IResult?> ValidateGroupFilter(MediaGroupRef group, List<int>? mediaTypes, List<int>? excludedDeckIds)
    {
        var members = await mediaGroupService.ResolveDeckIdsAsync(group);
        if (members == null)
            return Results.NotFound("Media group not found.");

        var unknownTypes = mediaTypes?.Where(t => !Enum.IsDefined((MediaType)t)).ToList();
        if (unknownTypes is { Count: > 0 })
            return Results.BadRequest($"Unknown media types: {string.Join(", ", unknownTypes)}.");

        if (excludedDeckIds is { Count: > 0 })
        {
            var memberSet = members.ToHashSet();
            var outside = excludedDeckIds.Where(id => !memberSet.Contains(id)).ToList();
            if (outside.Count > 0)
                return Results.BadRequest($"Decks {string.Join(", ", outside)} are not in this group.");
        }

        return null;
    }

    /// <summary>Null when the user may pick the sentence unlock order for this deck type; otherwise the error to return.</summary>
    private async Task<IResult?> ValidateSentenceUnlockOrder(string userId, StudyDeckType deckType)
    {
        if (deckType != StudyDeckType.MediaDeck)
            return Results.BadRequest("Sentence unlock order only applies to media decks.");

        var tier = await jitenPlusService.GetTierAsync(userId);
        if (tier >= JitenPlusTier.Trial) return null;

        return Results.Json(new
        {
            jitenPlus = true,
            feature = "sentence-order",
            requiredTier = "trial",
            currentTier = tier.ToString().ToLowerInvariant(),
            message = "This feature requires Jiten+."
        }, statusCode: StatusCodes.Status403Forbidden);
    }

    private static bool IsValidPosFilter(string? posFilter)
    {
        if (string.IsNullOrEmpty(posFilter)) return true;
        try
        {
            var arr = JsonSerializer.Deserialize<string[]>(posFilter);
            return arr != null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<HashSet<int>?> GetPosMatchedWordIds(
        JitenDbContext jitenContext,
        string? posFilter, Dictionary<(int, byte), (FsrsState, DateTime, DateTime?)> cardStateMap,
        IEnumerable<int>? additionalWordIds = null)
    {
        var wordIds = cardStateMap.Keys.Select(k => k.Item1).Distinct();
        if (additionalWordIds != null)
            wordIds = wordIds.Union(additionalWordIds);
        return await WordFormHelper.GetPosMatchedWordIds(jitenContext, posFilter, wordIds);
    }

    private static (int Tracked, int Learning, int Review, int Mastered, int Blacklisted, int Suspended, int Due, int Young, int Mature)
        CountCardStats(
            IEnumerable<(FsrsState State, DateTime Due, DateTime? LastReview)> cards,
            SrsDueWindow dueCutoff)
    {
        int learning = 0, review = 0, mastered = 0, blacklisted = 0, suspended = 0, dueCount = 0, tracked = 0, young = 0, mature = 0;
        foreach (var (state, due, lastReview) in cards)
        {
            tracked++;
            if (state is FsrsState.New or FsrsState.Learning or FsrsState.Relearning)
            {
                learning++;
                if (state is FsrsState.Learning or FsrsState.Relearning && dueCutoff.IsDue(state, due))
                    dueCount++;
            }
            else if (state == FsrsState.Review)
            {
                review++;
                if (dueCutoff.IsDue(state, due)) dueCount++;
                if (KnownWordRules.IsMatureInterval(due, lastReview)) mature++;
                else young++;
            }
            else if (state == FsrsState.Mastered) mastered++;
            else if (state == FsrsState.Blacklisted) blacklisted++;
            else if (state == FsrsState.Suspended) suspended++;
        }
        return (tracked, learning, review, mastered, blacklisted, suspended, dueCount, young, mature);
    }

    private static (int Tracked, int Learning, int Review, int Mastered, int Blacklisted, int Suspended, int Due, int Young, int Mature)
        ComputeGlobalDynamicCardStats(
            UserStudyDeck sd,
            Dictionary<(int, byte), (FsrsState State, DateTime Due, DateTime? LastReview)> cardStateMap,
            Dictionary<(int, byte), int> freqRanks,
            HashSet<long>? kanaFormKeys,
            HashSet<int>? posMatchedWordIds,
            SrsDueWindow dueCutoff,
            (int Mastered, int Blacklisted) setForms,
            IReadOnlyDictionary<VocabularyTier, int> setDrivenTierCounts,
            List<(long Key, VocabularyTier Tier)> sharedLayerShadows,
            IReadOnlyDictionary<long, VocabularyTier> cardDrivenTiers)
    {
        bool MatchesFreqRange((int wordId, byte ri) key)
        {
            if (!freqRanks.TryGetValue(key, out var freq)) return false;
            if (sd.MinGlobalFrequency.HasValue && freq < sd.MinGlobalFrequency.Value) return false;
            if (sd.MaxGlobalFrequency.HasValue && freq > sd.MaxGlobalFrequency.Value) return false;
            if (sd.ExcludeKana && kanaFormKeys != null && kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(key.wordId, key.ri))) return false;
            if (posMatchedWordIds != null && !posMatchedWordIds.Contains(key.wordId)) return false;
            return true;
        }

        var filtered = cardStateMap
            .Where(entry => MatchesFreqRange(entry.Key))
            .Select(e => e.Value);

        var stats = CountCardStats(filtered, dueCutoff);

        CountTier(ref stats, VocabularyTier.Mastered, setForms.Mastered);
        CountTier(ref stats, VocabularyTier.Blacklisted, setForms.Blacklisted);

        foreach (var (tier, count) in setDrivenTierCounts)
            CountTier(ref stats, tier, count);

        foreach (var (key, tier) in sharedLayerShadows)
            if (MatchesFreqRange(WordFormHelper.DecodeWordKey(key)))
                CountTier(ref stats, tier, -1);

        foreach (var (key, tier) in cardDrivenTiers)
            if (MatchesFreqRange(WordFormHelper.DecodeWordKey(key)))
                CountTier(ref stats, tier);

        return stats;
    }

    private static (int Tracked, int Learning, int Review, int Mastered, int Blacklisted, int Suspended, int Due, int Young, int Mature)
        ComputeCardStatsFromWordKeys(
            HashSet<long> wordKeys,
            Dictionary<long, (FsrsState State, DateTime Due, DateTime? LastReview)> cardStateByKey,
            SrsDueWindow dueCutoff,
            UserWordSets wordSets,
            RedundantTiers redundantTiers)
    {
        var filtered = wordKeys.Count < cardStateByKey.Count
            ? wordKeys.Where(cardStateByKey.ContainsKey).Select(k => cardStateByKey[k])
            : cardStateByKey.Where(e => wordKeys.Contains(e.Key)).Select(e => e.Value);

        var stats = CountCardStats(filtered, dueCutoff);
        if (!wordSets.IsEmpty || redundantTiers.CardDriven.Count > 0)
            EnrichStatsWithWordSetAndRedundant(ref stats, wordKeys, cardStateByKey, wordSets, redundantTiers);
        return stats;
    }

    /// <summary>A card-less form takes its set state before any redundant tier; carded forms were already counted from the card.</summary>
    private static void EnrichStatsWithWordSetAndRedundant(
        ref (int Tracked, int Learning, int Review, int Mastered, int Blacklisted, int Suspended, int Due, int Young, int Mature) stats,
        HashSet<long> deckKeys,
        Dictionary<long, (FsrsState State, DateTime Due, DateTime? LastReview)> cardStateByKey,
        UserWordSets wordSets,
        RedundantTiers redundantTiers)
    {
        foreach (var key in deckKeys)
        {
            if (cardStateByKey.ContainsKey(key)) continue;

            if (wordSets.TryGetState(key, out var setState))
                CountTier(ref stats, ToTier(setState));
            else if (redundantTiers.TryGetTier(key, out var tier))
            {
                CountTier(ref stats, tier);
            }
        }
    }

    /// <summary>A set or redundant form counts under its tier, the same collapse the vocabulary Display filter applies.</summary>
    private static void CountTier(
        ref (int Tracked, int Learning, int Review, int Mastered, int Blacklisted, int Suspended, int Due, int Young, int Mature) stats,
        VocabularyTier tier, int count = 1)
    {
        stats.Tracked += count;
        switch (tier)
        {
            case VocabularyTier.Blacklisted: stats.Blacklisted += count; break;
            case VocabularyTier.Mastered: stats.Mastered += count; break;
            case VocabularyTier.Mature: stats.Review += count; stats.Mature += count; break;
            case VocabularyTier.Young: stats.Review += count; stats.Young += count; break;
            default: stats.Learning += count; break;
        }
    }

    private static VocabularyTier ToTier(WordSetStateType state)
        => state == WordSetStateType.Mastered ? VocabularyTier.Mastered : VocabularyTier.Blacklisted;

    private Task<(UserStudyDeck? Deck, IResult? Error)> GetStaticDeckForUser(int id, string action)
        => GetOwnedStudyDeck(id, sd => sd.DeckType == StudyDeckType.StaticWordList, $"Words can only be {action} in static word list decks.");

    private async Task<(UserStudyDeck? Deck, IResult? Error)> GetOwnedStudyDeck(int id, Func<UserStudyDeck, bool> isAllowed, string wrongTypeMessage)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return (null, Results.Unauthorized());

        var studyDeck = await userContext.UserStudyDecks
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return (null, Results.NotFound());

        return isAllowed(studyDeck) ? (studyDeck, null) : (null, Results.BadRequest(wrongTypeMessage));
    }

    [HttpPost("study-decks/{id:int}/download")]
    [EnableRateLimiting("download")]
    [SwaggerOperation(Summary = "Download a study deck")]
    public async Task<IResult> DownloadStudyDeck(int id, [FromBody] DeckDownloadRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var studyDeck = await userContext.UserStudyDecks
            .AsNoTracking()
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);

        if (studyDeck == null) return Results.NotFound();

        if (request.Format == DeckFormat.Learn)
            return Results.BadRequest("Learn format is not supported for study decks.");

        List<(int WordId, byte ReadingIndex, int Occurrences)> deckWords;
        List<int>? sentenceDeckIds = null;
        string deckTitle;

        switch (studyDeck.DeckType)
        {
            case StudyDeckType.MediaDeck:
            {
                if (!studyDeck.DeckId.HasValue) return Results.BadRequest("Study deck has no linked media deck.");

                var deck = await context.Decks.AsNoTracking()
                    .Include(d => d.Children)
                    .FirstOrDefaultAsync(d => d.DeckId == studyDeck.DeckId.Value);
                if (deck == null) return Results.NotFound("Linked media deck not found.");

                if (request.Format == DeckFormat.Yomitan)
                {
                    var yomitanBytes = await YomitanHelper.GenerateYomitanFrequencyDeckFromDeck(contextFactory, deck);
                    return Results.File(yomitanBytes, "application/zip", $"freq_{deck.OriginalTitle}.zip");
                }

                var (words, error) = await deckWordResolver.ResolveDeckWords(new DeckWordResolveRequest(
                    DeckWordSource.ForDeck(deck.DeckId, deck.WordCount),
                    request.DownloadType, request.Order,
                    request.MinFrequency, request.MaxFrequency,
                    request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    request.TargetPercentage, request.MinOccurrences, request.MaxOccurrences,
                    studyDeck.PosFilter, studyDeck.StartFromKnown, request.FrequencySource,
                    DeckWordResolveRequest.OrderFor(request.FrequencySource)));
                if (error != null) return error;

                deckWords = words!.Select(dw => (dw.WordId, dw.ReadingIndex, dw.Occurrences)).ToList();
                if (request.Order == DeckOrder.SentenceUnlock)
                    deckWords = await sentenceUnlockOrder.OrderAsync(deck.DeckId, deckWords, w => (w.WordId, w.ReadingIndex));
                sentenceDeckIds = deck.Children.Count != 0
                    ? deck.Children.Select(c => c.DeckId).ToList()
                    : [studyDeck.DeckId.Value];
                deckTitle = deck.OriginalTitle;
                break;
            }
            case StudyDeckType.MediaGroup:
            {
                var source = await wordSources.ResolveAsync(studyDeck);
                if (source == null) return Results.NotFound("Linked media group not found.");

                var (words, error) = await deckWordResolver.ResolveDeckWords(new DeckWordResolveRequest(
                    source,
                    request.DownloadType, request.Order,
                    request.MinFrequency, request.MaxFrequency,
                    request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    request.TargetPercentage, request.MinOccurrences, request.MaxOccurrences,
                    studyDeck.PosFilter, studyDeck.StartFromKnown, request.FrequencySource,
                    DeckWordResolveRequest.OrderFor(request.FrequencySource)));
                if (error != null) return error;

                deckWords = words!.Select(dw => (dw.WordId, dw.ReadingIndex, dw.Occurrences)).ToList();
                deckTitle = source.Title ?? studyDeck.Name;

                if (request.Format == DeckFormat.Yomitan)
                {
                    var yomitanBytes = await YomitanHelper.GenerateYomitanFrequencyDeckFromWords(contextFactory, deckWords,
                                                                                                 deckTitle[..Math.Min(deckTitle.Length, 30)]);
                    return Results.File(yomitanBytes, "application/zip", $"freq_{deckTitle}.zip");
                }

                var memberChildren = await context.Decks.AsNoTracking()
                    .Where(d => d.ParentDeckId.HasValue && source.DeckIds.Contains(d.ParentDeckId.Value))
                    .Select(d => d.DeckId)
                    .ToListAsync();
                sentenceDeckIds = source.DeckIds.Union(memberChildren).ToList();
                break;
            }
            case StudyDeckType.GlobalDynamic:
            {
                if (request.Format == DeckFormat.Yomitan)
                    return Results.BadRequest("Yomitan format is not supported for global dynamic decks.");

                var result = await deckWordResolver.ResolveGlobalDynamicWords(
                    studyDeck.MinGlobalFrequency, studyDeck.MaxGlobalFrequency, studyDeck.PosFilter,
                    request.ExcludeKana, request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    FrequencyScope.From(studyDeck));
                deckWords = result.Words.Select(w => (w.WordId, w.ReadingIndex, Math.Max(1, w.Occurrences))).ToList();
                deckTitle = studyDeck.Name;
                break;
            }
            case StudyDeckType.StaticWordList:
            case StudyDeckType.Smart:
            {
                if (request.Format == DeckFormat.Yomitan)
                {
                    var allWords = await deckWordResolver.ResolveStaticDeckWords(id, (int)DeckOrder.ImportOrder);
                    var yomitanWords = allWords.Select(w => (w.WordId, w.ReadingIndex, Math.Max(1, w.Occurrences))).ToList();
                    var title = studyDeck.Name.Substring(0, Math.Min(studyDeck.Name.Length, 30));
                    var yomitanBytes = await YomitanHelper.GenerateYomitanFrequencyDeckFromWords(contextFactory, yomitanWords, title);
                    return Results.File(yomitanBytes, "application/zip", $"freq_{studyDeck.Name}.zip");
                }

                var downloadType = request.DownloadType == 0 ? DeckDownloadType.Full : request.DownloadType;
                if (downloadType == DeckDownloadType.TargetCoverage && request.TargetPercentage is null or < 1 or > 100)
                    return Results.BadRequest("Target percentage must be between 1 and 100");

                var words = await deckWordResolver.ResolveStaticDeckWords(id, (int)request.Order,
                    request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    downloadType, request.MinFrequency, request.MaxFrequency,
                    request.MinOccurrences, request.MaxOccurrences,
                    request.TargetPercentage, request.StartFromKnown);
                deckWords = words.Select(w => (w.WordId, w.ReadingIndex, Math.Max(1, w.Occurrences))).ToList();
                deckTitle = studyDeck.Name;
                break;
            }
            default:
                return Results.BadRequest("Unsupported deck type.");
        }

        var wordIds = deckWords.Select(dw => (long)dw.WordId).ToList();
        var bytes = await downloadService.GenerateDownload(request, wordIds, deckTitle, deckWords, sentenceDeckIds);

        if (bytes == null) return Results.BadRequest();

        logger.LogInformation(
            "User downloaded study deck: StudyDeckId={StudyDeckId}, DeckType={DeckType}, Format={Format}, WordCount={WordCount}",
            id, studyDeck.DeckType, request.Format, deckWords.Count);

        return request.Format switch
        {
            DeckFormat.Anki => Results.File(bytes, "application/x-binary", $"{deckTitle}.apkg"),
            DeckFormat.Csv => Results.File(bytes, "text/csv", $"{deckTitle}.csv"),
            DeckFormat.Txt or DeckFormat.TxtRepeated => Results.File(bytes, "text/plain", $"{deckTitle}.txt"),
            _ => Results.BadRequest()
        };
    }

    [HttpPost("study-decks/{id:int}/learn")]
    [EnableRateLimiting("download")]
    [SwaggerOperation(Summary = "Bulk mark study deck vocabulary as mastered or blacklisted",
                      Description = "Mark resolved vocabulary as mastered or blacklisted.")]
    public async Task<IResult> LearnStudyDeck(int id, [FromBody] DeckLearnRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var state = request.VocabularyState?.ToLowerInvariant();
        if (state is not ("mastered" or "blacklisted"))
            return Results.BadRequest("VocabularyState must be 'mastered' or 'blacklisted'.");

        var studyDeck = await userContext.UserStudyDecks
            .AsNoTracking()
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return Results.NotFound();

        List<DeckWord> resolvedWords;
        var kanaAlreadyExcluded = false;

        switch (studyDeck.DeckType)
        {
            case StudyDeckType.MediaDeck:
            case StudyDeckType.MediaGroup:
            {
                if (studyDeck.DeckType == StudyDeckType.MediaDeck && !studyDeck.DeckId.HasValue)
                    return Results.BadRequest("Study deck has no linked media deck.");

                var source = await wordSources.ResolveAsync(studyDeck);
                if (source == null)
                    return Results.NotFound(studyDeck.DeckType == StudyDeckType.MediaDeck ? "Linked media deck not found." : "Linked media group not found.");

                var (words, error) = await deckWordResolver.ResolveDeckWords(new DeckWordResolveRequest(
                    source,
                    request.DownloadType, request.Order,
                    request.MinFrequency, request.MaxFrequency,
                    request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    request.TargetPercentage, request.MinOccurrences, request.MaxOccurrences,
                    studyDeck.PosFilter, request.StartFromKnown, request.FrequencySource,
                    DeckWordResolveRequest.OrderFor(request.FrequencySource)));
                if (error != null) return error;

                resolvedWords = words!;
                break;
            }
            case StudyDeckType.GlobalDynamic:
            {
                var result = await deckWordResolver.ResolveGlobalDynamicWords(
                    studyDeck.MinGlobalFrequency, studyDeck.MaxGlobalFrequency, studyDeck.PosFilter,
                    request.ExcludeKana, request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    FrequencyScope.From(studyDeck));
                resolvedWords = result.Words.Select(w => new DeckWord { WordId = w.WordId, ReadingIndex = w.ReadingIndex }).ToList();
                kanaAlreadyExcluded = true;
                break;
            }
            case StudyDeckType.StaticWordList:
            case StudyDeckType.Smart:
            {
                var downloadType = request.DownloadType == 0 ? DeckDownloadType.Full : request.DownloadType;
                if (downloadType == DeckDownloadType.TargetCoverage && request.TargetPercentage is null or < 1 or > 100)
                    return Results.BadRequest("Target percentage must be between 1 and 100");

                var words = await deckWordResolver.ResolveStaticDeckWords(id, (int)request.Order,
                    request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    downloadType, request.MinFrequency, request.MaxFrequency,
                    request.MinOccurrences, request.MaxOccurrences,
                    request.TargetPercentage, request.StartFromKnown);
                resolvedWords = words.Select(w => new DeckWord { WordId = w.WordId, ReadingIndex = w.ReadingIndex }).ToList();
                break;
            }
            default:
                return Results.BadRequest("Unsupported deck type.");
        }

        if (request.ExcludeKana && !kanaAlreadyExcluded && resolvedWords.Count > 0)
        {
            var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(context, resolvedWords.Select(dw => dw.WordId));
            if (kanaFormKeys.Count > 0)
                resolvedWords = resolvedWords
                    .Where(dw => !kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(dw.WordId, dw.ReadingIndex)))
                    .ToList();
        }

        var applied = await cardBatches.LearnDeckWordsAsync(resolvedWords, state == "mastered", CardBatchDetails.Of(CardBatchKind.StudyDeck, studyDeck.Name), request.CountAsNewlyLearned);

        logger.LogInformation(
            "User applied learn to study deck: StudyDeckId={StudyDeckId}, DeckType={DeckType}, State={State}, WordCount={WordCount}",
            id, studyDeck.DeckType, state, applied);

        return Results.Ok(new { applied, state });
    }

    [HttpPost("study-decks/{id:int}/vocabulary-count")]
    [SwaggerOperation(Summary = "Count vocabulary for study deck download options")]
    public async Task<IResult> GetStudyDeckVocabularyCount(int id, [FromBody] DeckDownloadRequest request)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var studyDeck = await userContext.UserStudyDecks
            .AsNoTracking()
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return Results.NotFound();

        int count;
        switch (studyDeck.DeckType)
        {
            case StudyDeckType.MediaDeck:
            case StudyDeckType.MediaGroup:
            {
                if (studyDeck.DeckType == StudyDeckType.MediaDeck && !studyDeck.DeckId.HasValue) return Results.BadRequest();
                var source = await wordSources.ResolveAsync(studyDeck);
                if (source == null) return Results.NotFound();

                var (words, error) = await deckWordResolver.ResolveDeckWords(new DeckWordResolveRequest(
                    source,
                    request.DownloadType, DeckOrder.DeckFrequency,
                    request.MinFrequency, request.MaxFrequency,
                    request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    request.TargetPercentage, request.MinOccurrences, request.MaxOccurrences,
                    studyDeck.PosFilter, studyDeck.StartFromKnown, request.FrequencySource));
                if (error != null) return error;
                if (words == null || words.Count == 0) return Results.Ok(0);

                if (request.ExcludeKana)
                {
                    var wordIds = words.Select(dw => dw.WordId).Distinct().ToList();
                    var forms = await WordFormHelper.LoadWordForms(context, wordIds);
                    words = words.Where(dw =>
                    {
                        var form = forms.GetValueOrDefault((dw.WordId, (short)dw.ReadingIndex));
                        return form == null || !WanaKana.IsKana(form.Text);
                    }).ToList();
                }

                count = words.Count;
                break;
            }
            case StudyDeckType.GlobalDynamic:
            {
                var result = await deckWordResolver.ResolveGlobalDynamicWords(
                    studyDeck.MinGlobalFrequency, studyDeck.MaxGlobalFrequency, studyDeck.PosFilter,
                    request.ExcludeKana, request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    FrequencyScope.From(studyDeck));
                count = result.Words.Count;
                break;
            }
            case StudyDeckType.StaticWordList:
            case StudyDeckType.Smart:
            {
                var downloadType = request.DownloadType == 0 ? DeckDownloadType.Full : request.DownloadType;
                if (downloadType == DeckDownloadType.TargetCoverage && request.TargetPercentage is null or < 1 or > 100)
                    return Results.BadRequest("Target percentage must be between 1 and 100");

                var words = await deckWordResolver.ResolveStaticDeckWords(id, (int)DeckOrder.ImportOrder,
                    request.ExcludeMatureMasteredBlacklisted, request.ExcludeAllTrackedWords,
                    downloadType, request.MinFrequency, request.MaxFrequency,
                    request.MinOccurrences, request.MaxOccurrences,
                    request.TargetPercentage, request.StartFromKnown);

                if (request.ExcludeKana && words.Count > 0)
                {
                    var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(context, words.Select(w => w.WordId));
                    if (kanaFormKeys.Count > 0)
                        words = words.Where(w => !kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex))).ToList();
                }

                count = words.Count;
                break;
            }
            default:
                return Results.BadRequest();
        }

        return Results.Ok(count);
    }

    [HttpGet("study-decks/{id:int}/vocabulary-count-frequency")]
    [SwaggerOperation(Summary = "Count study deck vocabulary in frequency range")]
    public async Task<IResult> GetStudyDeckVocabularyCountByFrequency(int id, int minFrequency, int maxFrequency)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var studyDeck = await userContext.UserStudyDecks
            .AsNoTracking()
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return Results.NotFound();

        if (studyDeck.DeckType.HasMaterialisedWords())
        {
            var pairs = await userContext.UserStudyDeckWords.AsNoTracking()
                .Where(w => w.UserStudyDeckId == id)
                .Select(w => new { w.WordId, w.ReadingIndex })
                .ToListAsync();
            if (pairs.Count == 0) return Results.Ok(0);

            var freqMap = await WordFormHelper.LoadWordFormFrequencies(context, pairs.Select(p => p.WordId).Distinct().ToList());
            var staticCount = pairs.Count(p => freqMap.TryGetValue((p.WordId, p.ReadingIndex), out var f) &&
                                               f.FrequencyRank >= minFrequency && f.FrequencyRank <= maxFrequency);
            return Results.Ok(staticCount);
        }

        var source = studyDeck.DeckType.DrawsFromDecks() ? await wordSources.ResolveAsync(studyDeck) : null;
        if (source == null)
        {
            var totalWords = await userContext.UserStudyDeckWords
                .CountAsync(w => w.UserStudyDeckId == id);
            return Results.Ok(totalWords);
        }

        var count = await deckWordResolver.QuerySource(source)
            .Where(dw => context.WordFormFrequencies
                             .Any(wff => wff.WordId == dw.WordId &&
                                         wff.ReadingIndex == (short)dw.ReadingIndex &&
                                         wff.FrequencyRank >= minFrequency &&
                                         wff.FrequencyRank <= maxFrequency))
            .CountAsync();

        return Results.Ok(count);
    }

    [HttpGet("study-decks/{id:int}/vocabulary-count-occurrences")]
    [SwaggerOperation(Summary = "Count study deck vocabulary by occurrence count")]
    public async Task<IResult> GetStudyDeckVocabularyCountByOccurrences(int id, int? minOccurrences = null, int? maxOccurrences = null)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var studyDeck = await userContext.UserStudyDecks
            .AsNoTracking()
            .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return Results.NotFound();

        if (studyDeck.DeckType.HasMaterialisedWords())
        {
            var staticQuery = userContext.UserStudyDeckWords.AsNoTracking().Where(w => w.UserStudyDeckId == id);
            if (minOccurrences.HasValue)
                staticQuery = staticQuery.Where(w => w.Occurrences >= minOccurrences.Value);
            if (maxOccurrences.HasValue)
                staticQuery = staticQuery.Where(w => w.Occurrences <= maxOccurrences.Value);
            return Results.Ok(await staticQuery.CountAsync());
        }

        var source = studyDeck.DeckType.DrawsFromDecks() ? await wordSources.ResolveAsync(studyDeck) : null;
        if (source == null)
        {
            var totalWords = await userContext.UserStudyDeckWords
                .CountAsync(w => w.UserStudyDeckId == id);
            return Results.Ok(totalWords);
        }

        var query = deckWordResolver.QuerySource(source);
        if (minOccurrences.HasValue)
            query = query.Where(dw => dw.Occurrences >= minOccurrences.Value);
        if (maxOccurrences.HasValue)
            query = query.Where(dw => dw.Occurrences <= maxOccurrences.Value);

        return Results.Ok(await query.CountAsync());
    }

    private Task<List<UserStudyDeck>> LoadActiveStudyDecks(string userId, StudySettingsDto settings)
        => studyDeckReviewScope.LoadActiveStudyDecks(userId, settings);

    private Task<HashSet<long>> GetStudyDeckBaseKeys(List<UserStudyDeck> activeStudyDecks)
        => studyDeckReviewScope.GetStudyDeckBaseKeys(activeStudyDecks);

    private Task<HashSet<long>> BuildDeckReviewFilter(
        string userId,
        StudySettingsDto settings,
        List<(int WordId, byte ReadingIndex)>? cardKeys = null,
        List<UserStudyDeck>? activeStudyDecks = null,
        HashSet<long>? baseKeys = null)
        => studyDeckReviewScope.BuildDeckReviewFilter(userId, settings, cardKeys, activeStudyDecks, baseKeys);

    private Task<HashSet<long>> GetFilteredMediaWordKeys(List<UserStudyDeck> mediaStudyDecks)
        => studyDeckReviewScope.GetFilteredMediaWordKeys(mediaStudyDecks);

    private async Task<string?> ValidateWordLimits(string userId, int deckId, int wordsToAdd)
    {
        var userDeckIds = await userContext.UserStudyDecks
            .Where(sd => sd.UserId == userId && sd.DeckType != StudyDeckType.Smart)
            .Select(sd => sd.UserStudyDeckId)
            .ToListAsync();
        var totalUserWords = await userContext.UserStudyDeckWords
            .CountAsync(w => userDeckIds.Contains(w.UserStudyDeckId));
        var limits = await userLimits.GetLimitsAsync(userId);
        if (totalUserWords + wordsToAdd > limits.StudyDeckWords)
            return LimitMessages.StudyDeckWordsTotal(limits, wordsToAdd);

        return null;
    }
}

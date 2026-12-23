using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

public sealed record RoadmapCandidateSet(
    List<RoadmapCandidate> Candidates,
    Dictionary<int, DeckSummary> Summaries,
    Dictionary<int, int[]> Prerequisites,
    HashSet<int> CompletedDeckIds,
    HashSet<int> UnavailableDeckIds,
    List<int> ReadPerTaste,
    RoadmapCandidate? Goal);

/// <summary>Builder estimate from precomputed per-deck coverage, not the live known-word walk a run does.</summary>
public sealed record RoadmapPreview(
    int MatchingFilters,
    int Candidates,
    int AboveFloor,
    int AboveComfort,
    bool HasCoverageData,
    double? GoalCoverage);

public sealed record DeckSummary(
    int DeckId,
    string Title,
    string? RomajiTitle,
    string? EnglishTitle,
    string? CoverName,
    int MediaType,
    List<int> Genres,
    double Difficulty,
    long WordCount,
    int CharacterCount,
    long SpeechDuration);

public interface IRoadmapDataLoader
{
    Task<HashSet<long>> LoadKnownWordsAsync(string userId, bool includeLearningWords, CancellationToken ct = default);

    Task<RoadmapCandidateSet> LoadCandidatesAsync(string userId, RoadmapDefinition definition, int? goalDeckId,
                                                  int maxCandidates, HashSet<long> known, CancellationToken ct = default);

    Task<RoadmapPreview> PreviewAsync(string userId, RoadmapDefinition definition, int maxCandidates,
                                      int? goalDeckId = null, CancellationToken ct = default);

    Task<Dictionary<long, int>> LoadFrequencyRanksAsync(IReadOnlyCollection<long> wordKeys, CancellationToken ct = default);

    Task<Dictionary<long, (string Text, string Reading)>> LoadWordTextsAsync(IReadOnlyCollection<long> wordKeys,
                                                                            CancellationToken ct = default);

    Task<(double? ShowsMin, double? ShowsMax, double? NovelsMin, double? NovelsMax)> SuggestDifficultyBandsAsync(
        string userId, CancellationToken ct = default);
}

/// <summary>Loads everything <see cref="RoadmapEngine"/> needs, once per run; separate so the search stays unit-testable.</summary>
public class RoadmapDataLoader(
    IDbContextFactory<JitenDbContext> jitenFactory,
    IDbContextFactory<UserDbContext> userFactory,
    DeckVectorService vectorService,
    IWordFormSiblingCache siblingCache,
    IDerivationLinkCache derivationCache,
    ILogger<RoadmapDataLoader> logger) : IRoadmapDataLoader
{
    /// <summary>Stub decks' tiny denominators make the gap walk report absurdly cheap unlocks; excludes ~1% of parent decks.</summary>
    public const int MinDeckWordCount = 2000;

    /// <summary>Media types scored by the novels difficulty model; matches <c>DifficultyComputationJob.GetApiMediaType</c>.</summary>
    private static readonly MediaType[] NovelFamilyTypes =
    {
        MediaType.Novel, MediaType.NonFiction, MediaType.VideoGame,
        MediaType.VisualNovel, MediaType.Manga, MediaType.WebNovel
    };

    /// <summary>Matches <c>DifficultyComputationJob.GetApiMediaType</c>; comfort bands are derived per family.</summary>
    public static DifficultyFamily FamilyOf(MediaType mediaType) =>
        NovelFamilyTypes.Contains(mediaType) ? DifficultyFamily.Novels : DifficultyFamily.Shows;

    /// <summary>Must mirror <c>CoverageComputeService.CreateKnownWordsTempTablesAsync</c> (mature + optional young, kana- and sibling-expanded, word sets) so roadmap figures match deck-page coverage; in process because it must also run on SQLite.</summary>
    public async Task<HashSet<long>> LoadKnownWordsAsync(string userId, bool includeLearningWords,
                                                         CancellationToken ct = default)
    {
        await using var userContext = await userFactory.CreateDbContextAsync(ct);
        await using var jiten = await jitenFactory.CreateDbContextAsync(ct);

        var cards = await userContext.WordCards.AsNoTracking()
                                     .Where(c => c.UserId == userId)
                                     .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.State, c.Due, c.LastReview })
                                     .ToListAsync(ct);

        var direct = cards
                     .Where(c => KnownWordRules.CardTier(c.State, c.Due, c.LastReview) switch
                     {
                         KnownState.Mastered or KnownState.Blacklisted or KnownState.Mature => true,
                         KnownState.Young => includeLearningWords,
                         _ => false
                     })
                     .Select(c => (c.WordId, c.ReadingIndex))
                     .ToList();

        var cardedForms = cards.Select(c => (c.WordId, c.ReadingIndex)).ToHashSet();
        var derivationCategoryIds = await CoverageComputeService.LoadDerivationCategoryIds(userContext, userId);
        var expansion = await KnownFormExpansion.LoadAsync(
                            jiten, siblingCache, derivationCache, direct.Select(d => d.WordId).Distinct().ToList(), derivationCategoryIds, ct);

        var known = new HashSet<(int WordId, byte ReadingIndex)>(direct.Count * 2);
        foreach (var form in direct)
        {
            known.Add(form);
            known.UnionWith(expansion.SiblingsCoveredBy(form, cardedForms));
        }

        var setIds = await userContext.UserWordSetStates.AsNoTracking()
                                      .Where(s => s.UserId == userId)
                                      .Select(s => s.SetId)
                                      .ToListAsync(ct);

        if (setIds.Count > 0)
        {
            var members = await jiten.WordSetMembers.AsNoTracking()
                                     .Where(m => setIds.Contains(m.SetId))
                                     .Select(m => new { m.WordId, m.ReadingIndex })
                                     .ToListAsync(ct);

            foreach (var member in members)
            {
                var form = (member.WordId, (byte)member.ReadingIndex);
                if (!cardedForms.Contains(form))
                    known.Add(form);
            }
        }

        if (expansion.HasDerivations)
            foreach (var form in known.ToArray())
                known.UnionWith(expansion.DerivationsCoveredBy(form, cardedForms));

        return known.Select(k => RoadmapEngine.PackKey(k.WordId, k.ReadingIndex)).ToHashSet();
    }

    public async Task<RoadmapCandidateSet> LoadCandidatesAsync(string userId, RoadmapDefinition definition,
                                                               int? goalDeckId, int maxCandidates, HashSet<long> known,
                                                               CancellationToken ct = default)
    {
        await using var jiten = await jitenFactory.CreateDbContextAsync(ct);
        await using var userContext = await userFactory.CreateDbContextAsync(ct);

        var history = await LoadHistoryAsync(userContext, userId, definition.CandidateMode, ct);
        var taste = await LoadTasteProfileAsync(jiten, history.TasteSeeds, ct);
        var (input, tasteGroups, readPerTaste) = await BuildPoolInputAsync(jiten, userContext, userId, definition, history, taste, goalDeckId, maxCandidates, ct);
        if (goalDeckId.HasValue && RoadmapPoolSelector.Scope(input).Count > maxCandidates)
            input.GoalYield = await LoadGoalYieldAsync(jiten, goalDeckId.Value, known, definition.AcquisitionThreshold, ct);

        var deckIds = RoadmapPoolSelector.Select(input).ToHashSet();
        var prequels = await LoadPrequelsAsync(jiten, ct);

        // Only a prequel the plan knows of can hold its sequel back, so one the cap or the source left out comes along.
        if (definition.CandidateMode != RoadmapCandidateMode.ListOnly)
        {
            var available = input.Available.Select(d => d.DeckId).ToHashSet();
            deckIds.UnionWith(deckIds.SelectMany(id => AllPrequels(id, prequels, history.Completed)).Where(available.Contains).ToList());
        }

        if (goalDeckId.HasValue)
            deckIds.Add(goalDeckId.Value);

        // A pin lost to filtering would silently drop steps the user approved.
        deckIds.UnionWith(definition.PinnedDeckIds);

        var ordered = deckIds.ToList();

        var summaries = await jiten.Decks.AsNoTracking()
                                  .Where(d => ordered.Contains(d.DeckId))
                                  .Select(d => new DeckSummary(
                                              d.DeckId,
                                              d.OriginalTitle,
                                              d.RomajiTitle,
                                              d.EnglishTitle,
                                              d.CoverName,
                                              (int)d.MediaType,
                                              d.DeckGenres.Select(g => (int)g.Genre).ToList(),
                                              (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                                              + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0),
                                              d.WordCount,
                                              d.CharacterCount,
                                              d.SpeechDuration))
                                  .ToDictionaryAsync(d => d.DeckId, ct);

        var words = await LoadDeckWordsAsync(jiten, ordered, ct);

        var candidates = new List<RoadmapCandidate>(ordered.Count);
        RoadmapCandidate? goal = null;

        foreach (var deckId in ordered)
        {
            if (!summaries.TryGetValue(deckId, out var summary) || summary.WordCount <= 0)
                continue;
            if (!words.TryGetValue(deckId, out var deckWords) || deckWords.Length == 0)
                continue;

            var candidate = new RoadmapCandidate
            {
                DeckId = deckId,
                WordCount = summary.WordCount,
                LengthHours = RoadmapLength.Hours(summary.CharacterCount, summary.SpeechDuration),
                Words = deckWords,
                Taste = RoadmapPoolSelector.TasteOf(input, deckId),
                TasteGroup = tasteGroups.GetValueOrDefault(deckId, -1)
            };

            if (goalDeckId.HasValue && deckId == goalDeckId.Value)
                goal = candidate;
            else
                candidates.Add(candidate);
        }

        var prerequisites = ordered.Select(id => (DeckId: id, Prequels: AllPrequels(id, prequels, history.Completed)))
                                   .Where(d => d.Prequels.Length > 0)
                                   .ToDictionary(d => d.DeckId, d => d.Prequels);

        logger.LogInformation("Roadmap: user {UserId} candidate set = {Count} decks ({Seeds} taste seeds, goal={Goal})",
                              userId, candidates.Count, history.TasteSeeds.Count, goalDeckId);

        return new RoadmapCandidateSet(candidates, summaries, prerequisites, history.Completed, history.Unavailable, readPerTaste, goal);
    }

    /// <summary>Counts what a definition would offer so the builder can warn before a near-empty generation; chunk-based coverage, so counts can drift by a title or two.</summary>
    public async Task<RoadmapPreview> PreviewAsync(string userId, RoadmapDefinition definition, int maxCandidates,
                                                    int? goalDeckId = null, CancellationToken ct = default)
    {
        await using var jiten = await jitenFactory.CreateDbContextAsync(ct);
        await using var userContext = await userFactory.CreateDbContextAsync(ct);

        var history = await LoadHistoryAsync(userContext, userId, definition.CandidateMode, ct);
        var taste = RoadmapPoolSelector.ScopeFollowsTaste(definition)
            ? await LoadTasteProfileAsync(jiten, history.TasteSeeds, ct)
            : new TasteProfile([], []);
        var (input, _, _) = await BuildPoolInputAsync(jiten, userContext, userId, definition, history, taste, goalDeckId, maxCandidates, ct);
        var scope = RoadmapPoolSelector.Scope(input);

        var aboveFloor = 0;
        var aboveComfort = 0;
        double? goalCoverage = null;

        if (input.Coverage is { } coverage)
        {
            foreach (var deck in scope)
            {
                var share = coverage(deck.DeckId);
                if (share >= definition.ComprehensionFloor) aboveFloor++;
                if (share >= definition.ComfortTarget) aboveComfort++;
            }

            if (goalDeckId.HasValue)
                goalCoverage = coverage(goalDeckId.Value);
        }

        return new RoadmapPreview(input.Available.Count, scope.Count, aboveFloor, aboveComfort, input.Coverage is not null,
                                  goalCoverage);
    }

    private sealed record UserHistory(HashSet<int> Completed, HashSet<int> TasteSeeds, HashSet<int> Planning, HashSet<int> Unavailable);

    private static async Task<UserHistory> LoadHistoryAsync(UserDbContext userContext, string userId, RoadmapCandidateMode mode, CancellationToken ct)
    {
        var preferences = await userContext.UserDeckPreferences.AsNoTracking()
                                           .Where(p => p.UserId == userId)
                                           .Select(p => new { p.DeckId, p.Status, p.IsIgnored })
                                           .ToListAsync(ct);

        var completed = (await MediaListEntryHelper.CompletedDeckIds(userContext, userId).ToListAsync(ct)).ToHashSet();
        var ongoing = preferences.Where(p => p.Status.IsInProgress()).Select(p => p.DeckId);
        var rejected = preferences.Where(p => p.Status == DeckStatus.Dropped || p.IsIgnored).Select(p => p.DeckId);
        var planning = preferences.Where(p => p.Status == DeckStatus.Planning).Select(p => p.DeckId).ToHashSet();

        // Titles in progress, paused or not, steer taste like completed ones, but neither is ever suggested.
        var read = new HashSet<int>(completed);
        read.UnionWith(ongoing);

        var unavailable = new HashSet<int>(read);
        unavailable.UnionWith(rejected);

        // The list stands in for a missing history, except when it is all the plan picks from: it would be measured against itself.
        var seeds = read.Count > 0 || mode == RoadmapCandidateMode.ListOnly ? read : planning;
        return new UserHistory(completed, seeds, planning, unavailable);
    }

    /// <summary>Shared by the preview and the run, so the counts the builder shows describe the pool the run draws from.</summary>
    private async Task<(RoadmapPoolInput Input, Dictionary<int, int> TasteGroups, List<int> ReadPerTaste)> BuildPoolInputAsync(
        JitenDbContext jiten, UserDbContext userContext, string userId, RoadmapDefinition definition, UserHistory history,
        TasteProfile taste, int? goalDeckId, int maxCandidates, CancellationToken ct)
    {
        var available = (await LoadFilteredDecksAsync(jiten, definition, ct))
                        .Where(d => d.DeckId != goalDeckId && !history.Unavailable.Contains(d.DeckId))
                        .ToList();
        var availableIds = available.Select(d => d.DeckId).ToHashSet();

        var titles = available.Select(d => taste.Title(d.DeckId, d.MediaType)).ToList();
        var tastes = RoadmapTaste.Groups(taste.Read, taste.Catalogue, (a, b) => vectorService.TryGetVector(a, out var first) && vectorService.TryGetVector(b, out var second)
                                             ? DeckVectorService.Cosine(first, second)
                                             : 0);
        var fits = RoadmapTaste.Fit(titles, tastes, readIds => vectorService.ScoreAgainstSet(readIds, availableIds));

        var input = new RoadmapPoolInput
        {
            Settings = definition,
            Available = available,
            Planning = history.Planning,
            Taste = fits.ToDictionary(f => f.Key, f => f.Value.Taste),
            GoalSimilarity = goalDeckId.HasValue ? vectorService.ScoreAgainstSet([goalDeckId.Value], availableIds) : new Dictionary<int, float>(),
            Coverage = await LoadStoredCoverageAsync(userContext, userId, definition.IncludeLearningWords, ct),
            Cap = maxCandidates
        };

        return (input, fits.ToDictionary(f => f.Key, f => f.Value.Group), tastes.Select(t => t.Count).ToList());
    }

    /// <param name="Read">The titles taste is judged by.</param>
    private sealed record TasteProfile(List<RoadmapTasteTitle> Read, Dictionary<int, int[]> Labels)
    {
        /// <summary>Every labelled title, whatever the plan's filters.</summary>
        public List<RoadmapTasteTitle> Catalogue => Labels.Select(l => new RoadmapTasteTitle(l.Key, default, l.Value)).ToList();

        public RoadmapTasteTitle Title(int deckId, MediaType mediaType) => new(deckId, mediaType, Labels.GetValueOrDefault(deckId, []));
    }

    private static async Task<TasteProfile> LoadTasteProfileAsync(JitenDbContext jiten, HashSet<int> seedIds, CancellationToken ct)
    {
        var profile = new TasteProfile([], []);
        if (seedIds.Count == 0)
            return profile;

        var genres = await jiten.DeckGenres.AsNoTracking().Select(g => new { g.DeckId, g.Genre }).ToListAsync(ct);
        var tags = await jiten.DeckTags.AsNoTracking().Select(t => new { t.DeckId, t.TagId }).ToListAsync(ct);
        profile = new TasteProfile([], genres.Select(g => (g.DeckId, Label: RoadmapTaste.GenreKey((int)g.Genre)))
                                             .Concat(tags.Select(t => (t.DeckId, Label: RoadmapTaste.TagKey(t.TagId))))
                                             .GroupBy(l => l.DeckId, l => l.Label)
                                             .ToDictionary(g => g.Key, g => g.ToArray()));

        var seeds = await jiten.Decks.AsNoTracking()
                               .Where(d => seedIds.Contains(d.DeckId) && d.ParentDeckId == null)
                               .OrderBy(d => d.DeckId)
                               .Select(d => new { d.DeckId, d.MediaType })
                               .ToListAsync(ct);
        profile.Read.AddRange(seeds.Select(d => profile.Title(d.DeckId, d.MediaType)));
        return profile;
    }

    /// <summary>The goal's missing words worth looking up, most used first; the ones beyond it barely move its coverage.</summary>
    private const int MaxGoalYieldWords = 1500;

    /// <summary>How much of the goal's text each title would teach. Known words are left out before the query, not after:
    /// they are the common ones, and make up nearly all of the rows.</summary>
    private async Task<Dictionary<int, long>> LoadGoalYieldAsync(JitenDbContext jiten, int goalDeckId, HashSet<long> known,
                                                                 int threshold, CancellationToken ct)
    {
        var goalWords = await jiten.DeckWords.AsNoTracking()
                                   .Where(w => w.DeckId == goalDeckId)
                                   .OrderByDescending(w => w.Occurrences)
                                   .Select(w => new { w.WordId, w.ReadingIndex, w.Occurrences })
                                   .ToListAsync(ct);

        var missing = goalWords.Where(w => !known.Contains(RoadmapEngine.PackKey(w.WordId, w.ReadingIndex)))
                               .Take(MaxGoalYieldWords)
                               .ToList();

        if (jiten.Database.IsNpgsql())
            return await WordParentDeckIndexService.SumWeightsByParentAsync(
                       jiten, missing.Select(w => (w.WordId, w.ReadingIndex, w.Occurrences)).ToList(), threshold, logger, ct);

        var missingWords = missing.Select(w => w.WordId).Distinct().ToArray();
        var missingForms = missing.Select(w => RoadmapEngine.PackKey(w.WordId, w.ReadingIndex)).ToArray();

        return await (from goal in jiten.DeckWords
                      where goal.DeckId == goalDeckId && missingWords.Contains(goal.WordId)
                            && missingForms.Contains(goal.WordId * 256L + goal.ReadingIndex)
                      join word in jiten.DeckWords on new { goal.WordId, goal.ReadingIndex } equals new { word.WordId, word.ReadingIndex }
                      where word.Occurrences >= threshold
                      group goal.Occurrences by word.DeckId
                      into deck
                      select new { DeckId = deck.Key, Occurrences = deck.Sum(o => (long)o) })
            .ToDictionaryAsync(d => d.DeckId, d => d.Occurrences, ct);
    }

    /// <summary>Null when the user's coverage was never computed: that reads as 0% everywhere, which would pass for "nothing readable".</summary>
    private static async Task<Func<int, double>?> LoadStoredCoverageAsync(UserDbContext userContext, string userId,
                                                                           bool includeLearningWords, CancellationToken ct)
    {
        if (!await userContext.UserCoverageChunks.AsNoTracking().AnyAsync(c => c.UserId == userId, ct))
            return null;

        var basisPoints = await UserCoverageChunkHelper.LoadAllBasisPointsAsync(userContext, userId);
        return deckId =>
        {
            var (mature, young) = basisPoints(deckId);
            return Math.Min(1.0, (includeLearningWords ? mature + young : mature) / 10000.0);
        };
    }

    private static async Task<List<RoadmapPoolDeck>> LoadFilteredDecksAsync(JitenDbContext jiten, RoadmapDefinition definition,
                                                                            CancellationToken ct)
    {
        var filter = ToFilterDefinition(definition);
        var query = DeckFilterHelper.BuildQuery(jiten, filter, FrequencyListMode.Filters)
                                    .Where(d => d.WordCount >= MinDeckWordCount);

        // Bands are per model family, so they can't use the filter helper's single min/max pair.
        query = ApplyDifficultyBands(query, definition);

        query = ApplyAdultFilter(query, definition);

        var rows = await query.Select(d => new
                              {
                                  d.DeckId,
                                  d.MediaType,
                                  Difficulty = (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                                               + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0),
                                  d.CharacterCount,
                                  d.SpeechDuration
                              })
                              .ToListAsync(ct);

        return rows.Where(d => definition.MaxHoursPerTitle is not { } limit
                               || RoadmapLength.Hours(d.CharacterCount, d.SpeechDuration, d.Difficulty, definition.ReadingSpeeds) <= limit)
                   .Select(d => new RoadmapPoolDeck(d.DeckId, d.MediaType, FamilyOf(d.MediaType), d.Difficulty,
                                                    RoadmapLength.Hours(d.CharacterCount, d.SpeechDuration)))
                   .ToList();
    }

    /// <summary>Must match <c>DeckFilterHelper</c>/<c>DifficultyMapper</c>: a band selects the same decks here as in browse.</summary>
    private static IQueryable<Deck> ApplyDifficultyBands(IQueryable<Deck> query, RoadmapDefinition definition)
    {
        var showsMin = (float?)definition.ShowsDifficultyMin;
        var showsMax = (float?)definition.ShowsDifficultyMax;
        var novelsMin = (float?)definition.NovelsDifficultyMin;
        var novelsMax = (float?)definition.NovelsDifficultyMax;

        if (showsMin is null && showsMax is null && novelsMin is null && novelsMax is null)
            return query;

        return query.Where(d =>
            NovelFamilyTypes.Contains(d.MediaType)
                ? (novelsMin == null || (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                   + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0) >= novelsMin)
                  && (novelsMax == null || (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                      + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0) <= novelsMax)
                : (showsMin == null || (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                   + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0) >= showsMin)
                  && (showsMax == null || (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                      + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0) <= showsMax));
    }

    private static IQueryable<Deck> ApplyAdultFilter(IQueryable<Deck> query, RoadmapDefinition definition)
    {
        if (!definition.IncludeAdultOnly)
            return query.Where(d => !d.DeckGenres.Any(dg => dg.Genre == Genre.AdultOnly));

        if (definition.AdultOnlyExclusive)
            return query.Where(d => d.DeckGenres.Any(dg => dg.Genre == Genre.AdultOnly));

        return query;
    }

    private static FrequencyListDefinition ToFilterDefinition(RoadmapDefinition definition) => new()
    {
        MediaTypes = definition.MediaTypes,
        YearFrom = definition.YearFrom,
        YearTo = definition.YearTo,
        GenresInclude = definition.GenresInclude,
        GenresExclude = definition.GenresExclude,
        TagsInclude = definition.TagsInclude,
        TagsExclude = definition.TagsExclude
    };

    private static async Task<Dictionary<int, RoadmapWord[]>> LoadDeckWordsAsync(JitenDbContext jiten,
                                                                                 List<int> deckIds,
                                                                                 CancellationToken ct)
    {
        // Descending occurrences is a contract of RoadmapCandidate.Words; consumers don't re-sort.
        // Streamed: materialising ~10M rows as projection objects costs hundreds of MB the arrays don't.
        var rows = jiten.DeckWords.AsNoTracking()
                        .Where(dw => deckIds.Contains(dw.DeckId))
                        .OrderBy(dw => dw.DeckId)
                        .ThenByDescending(dw => dw.Occurrences)
                        .Select(dw => new { dw.DeckId, dw.WordId, dw.ReadingIndex, dw.Occurrences })
                        .AsAsyncEnumerable();

        var result = new Dictionary<int, RoadmapWord[]>(deckIds.Count);
        var current = new List<RoadmapWord>();
        var currentDeckId = -1;

        await foreach (var row in rows.WithCancellation(ct))
        {
            if (row.DeckId != currentDeckId)
            {
                if (currentDeckId >= 0)
                    result[currentDeckId] = current.ToArray();
                current = new List<RoadmapWord>();
                currentDeckId = row.DeckId;
            }

            current.Add(new RoadmapWord(RoadmapEngine.PackKey(row.WordId, row.ReadingIndex), row.Occurrences));
        }

        if (currentDeckId >= 0)
            result[currentDeckId] = current.ToArray();

        return result;
    }

    /// <summary>Story-continuity only — a sequel never precedes its prequel; the objective already anti-selects sequels.</summary>
    private static async Task<Dictionary<int, int[]>> LoadPrequelsAsync(JitenDbContext jiten, CancellationToken ct)
    {
        // Only primary rows are persisted (no Prequel rows); `source --Sequel--> target` makes the target the prerequisite.
        var relationships = await jiten.DeckRelationships.AsNoTracking()
                                       .Where(r => r.RelationshipType == DeckRelationshipType.Sequel)
                                       .Select(r => new { r.SourceDeckId, r.TargetDeckId })
                                       .ToListAsync(ct);

        return relationships
               .GroupBy(r => r.SourceDeckId)
               .ToDictionary(g => g.Key, g => g.Select(r => r.TargetDeckId).Distinct().ToArray());
    }

    /// <summary>Every earlier title of a series, not just the one before: a missing middle title must not cut the link. Stops at a completed one, since the user is past whatever precedes it.</summary>
    private static int[] AllPrequels(int deckId, IReadOnlyDictionary<int, int[]> prequels, IReadOnlySet<int> completed)
    {
        var found = new HashSet<int>();
        var open = new Stack<int>([deckId]);
        while (open.TryPop(out var current))
        {
            foreach (var prequel in prequels.GetValueOrDefault(current, []))
            {
                if (prequel != deckId && !completed.Contains(prequel) && found.Add(prequel))
                    open.Push(prequel);
            }
        }

        return found.ToArray();
    }

    public async Task<Dictionary<long, int>> LoadFrequencyRanksAsync(IReadOnlyCollection<long> wordKeys,
                                                                     CancellationToken ct = default)
    {
        if (wordKeys.Count == 0)
            return new Dictionary<long, int>();

        await using var jiten = await jitenFactory.CreateDbContextAsync(ct);

        var wordIds = wordKeys.Select(RoadmapEngine.UnpackWordId).Distinct().ToArray();

        // Filtering by WordId (a pair-wise IN would not translate) returns every reading; keep only the requested forms.
        var wanted = wordKeys as HashSet<long> ?? wordKeys.ToHashSet();

        var rows = jiten.WordFormFrequencies.AsNoTracking()
                        .Where(f => wordIds.Contains(f.WordId))
                        .Select(f => new { f.WordId, f.ReadingIndex, f.FrequencyRank })
                        .AsAsyncEnumerable();

        var ranks = new Dictionary<long, int>(wanted.Count);
        await foreach (var row in rows.WithCancellation(ct))
        {
            var key = RoadmapEngine.PackKey(row.WordId, row.ReadingIndex);
            if (wanted.Contains(key))
                ranks[key] = row.FrequencyRank;
        }

        return ranks;
    }

    public async Task<Dictionary<long, (string Text, string Reading)>> LoadWordTextsAsync(
        IReadOnlyCollection<long> wordKeys, CancellationToken ct = default)
    {
        var result = new Dictionary<long, (string, string)>();
        if (wordKeys.Count == 0)
            return result;

        await using var jiten = await jitenFactory.CreateDbContextAsync(ct);

        var wordIds = wordKeys.Select(RoadmapEngine.UnpackWordId).Distinct().ToArray();

        var forms = await jiten.WordForms.AsNoTracking()
                               .Where(f => wordIds.Contains(f.WordId))
                               .Select(f => new JmDictWordForm
                               {
                                   WordId = f.WordId, ReadingIndex = f.ReadingIndex, Text = f.Text, RubyText = f.RubyText, FormType = f.FormType
                               })
                               .ToListAsync(ct);
        RubyTextHelper.EnrichForms(forms);

        var byWord = forms.GroupBy(f => f.WordId).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var key in wordKeys)
        {
            var wordId = RoadmapEngine.UnpackWordId(key);
            var readingIndex = RoadmapEngine.UnpackReadingIndex(key);

            if (!byWord.TryGetValue(wordId, out var wordForms) || wordForms.Count == 0)
                continue;

            var form = wordForms.FirstOrDefault(f => f.ReadingIndex == readingIndex) ?? wordForms.MinBy(f => f.ReadingIndex)!;

            result[key] = (form.Text, RubyTextHelper.FormReading(form, wordForms));
        }

        return result;
    }

    /// <summary>Suggests a band per model family from completed titles; comfort in audio-visual media doesn't transfer to text.</summary>
    public async Task<(double? ShowsMin, double? ShowsMax, double? NovelsMin, double? NovelsMax)>
        SuggestDifficultyBandsAsync(string userId, CancellationToken ct = default)
    {
        await using var userContext = await userFactory.CreateDbContextAsync(ct);
        await using var jiten = await jitenFactory.CreateDbContextAsync(ct);

        var completedIds = await MediaListEntryHelper.CompletedDeckIds(userContext, userId).ToListAsync(ct);

        if (completedIds.Count == 0)
            return (null, null, null, null);

        var rows = await jiten.Decks.AsNoTracking()
                              .Where(d => completedIds.Contains(d.DeckId))
                              .Select(d => new
                              {
                                  d.MediaType,
                                  Difficulty = (d.DifficultyOverride > -1 ? d.DifficultyOverride : d.Difficulty)
                                               + (float)(d.DeckDifficulty != null ? d.DeckDifficulty.UserAdjustment : 0)
                              })
                              .ToListAsync(ct);

        var shows = rows.Where(r => FamilyOf(r.MediaType) == DifficultyFamily.Shows).Select(r => (double)r.Difficulty).ToList();
        var novels = rows.Where(r => FamilyOf(r.MediaType) == DifficultyFamily.Novels).Select(r => (double)r.Difficulty).ToList();

        var (showsMin, showsMax) = BandFrom(shows);
        var (novelsMin, novelsMax) = BandFrom(novels);

        return (showsMin, showsMax, novelsMin, novelsMax);
    }

    private static (double? Min, double? Max) BandFrom(List<double> difficulties)
    {
        if (difficulties.Count == 0)
            return (null, null);

        difficulties.Sort();
        var median = difficulties[difficulties.Count / 2];

        // Reach slightly above what they have finished — a roadmap that never stretches is not a roadmap.
        var min = Math.Max(0, median - 0.75);
        var max = Math.Min(5, median + 1.0);

        // Snap outward to the frontend slider's 0.1 steps so rounding can only widen the band, never narrow it.
        return (Math.Floor(min * 10) / 10, Math.Ceiling(max * 10) / 10);
    }
}

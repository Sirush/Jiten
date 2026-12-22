using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services;

/// <summary>The cards of one type that "review from study decks only" keeps.</summary>
public sealed class ReviewScopeFilter
{
    private readonly HashSet<long>? _words;
    private readonly HashSet<string>? _kanji;

    private ReviewScopeFilter(HashSet<long>? words, HashSet<string>? kanji)
    {
        _words = words;
        _kanji = kanji;
    }

    public static ReviewScopeFilter ForWords(HashSet<long> wordKeys) => new(wordKeys, null);

    public static ReviewScopeFilter ForKanji(HashSet<string> characters) => new(null, characters);

    public bool Contains(int? wordId, byte readingIndex, string? kanjiCharacter)
        => wordId is { } id
            ? _words != null && _words.Contains(WordFormHelper.EncodeWordKey(id, readingIndex))
            : kanjiCharacter != null && _kanji != null && _kanji.Contains(kanjiCharacter);
}

/// <summary>Which cards a user's active study decks cover, for "review from study decks only".</summary>
public interface IStudyDeckReviewScope
{
    Task<List<UserStudyDeck>> LoadActiveStudyDecks(string userId, StudySettingsDto settings);

    /// <summary>Word keys of the active media, media group and static decks; global-dynamic membership is matched per caller.</summary>
    Task<HashSet<long>> GetStudyDeckBaseKeys(List<UserStudyDeck> activeStudyDecks);

    /// <summary>Base keys plus the global-dynamic matches among <paramref name="cardKeys"/> and, while the component gate is on, those of them below its tier that a deck word still waits for.</summary>
    Task<HashSet<long>> BuildDeckReviewFilter(string userId, StudySettingsDto settings, List<(int WordId, byte ReadingIndex)>? cardKeys = null,
                                              List<UserStudyDeck>? activeStudyDecks = null, HashSet<long>? baseKeys = null);

    /// <summary>The kanji of the active kanji decks, their components where a deck includes them, and the kanji below the kanji gate's tier that still lock a deck word.</summary>
    Task<HashSet<string>> BuildKanjiReviewFilter(string userId, StudySettingsDto settings, List<UserStudyDeck>? activeStudyDecks = null);

    /// <param name="wordCards">The word cards to decide on; unused for kanji.</param>
    Task<ReviewScopeFilter> BuildReviewFilter(string userId, StudySettingsDto settings, CardType cardType,
                                              List<(int WordId, byte ReadingIndex)> wordCards, List<UserStudyDeck>? activeStudyDecks = null,
                                              HashSet<long>? baseKeys = null);

    /// <summary>Every word the decks could offer as new: the base keys plus the whole range of each global-dynamic deck.</summary>
    Task<HashSet<long>> GetNewWordCandidateKeys(List<UserStudyDeck> studyDecks, HashSet<long>? baseKeys = null);

    Task<HashSet<long>> GetFilteredMediaWordKeys(List<UserStudyDeck> mediaStudyDecks);

    /// <summary>Resolves each distinct frequency range once; a range wider than the hoist cap is left out, so those decks keep the in-query filter.</summary>
    Task<Dictionary<(int Min, int Max), HashSet<long>>> LoadGlobalFrequencyRanges(List<UserStudyDeck> studyDecks);

    /// <summary>Runs the query on contexts of its own, so queries may overlap; the gate bounds how many run at once.</summary>
    Task<T> CountWithFactoryContext<T>(Func<JitenDbContext, UserDbContext, ICurrentUserService, Task<T>> query, SemaphoreSlim gate);
}

public class StudyDeckReviewScope(
    JitenDbContext context,
    UserDbContext userContext,
    IDbContextFactory<JitenDbContext> contextFactory,
    IDbContextFactory<UserDbContext> userContextFactory,
    IHttpContextAccessor httpContextAccessor,
    IDeckWordResolver deckWordResolver,
    IStudyDeckWordSources wordSources,
    IStudyDeckMembershipService deckMembership,
    IWordFormSiblingCache wordFormCache,
    IDerivationLinkCache derivationCache,
    IMemoryCache memoryCache,
    IWordSetMemberCache wordSetCache,
    ITrackedWordsLoader trackedWords,
    IComponentGateService componentGate,
    IKanjiGateService kanjiGate,
    IKanjiDeckResolver kanjiDeckResolver) : IStudyDeckReviewScope
{
    private static readonly IReadOnlySet<string> NoKanji = new HashSet<string>();

    private const int MaxConcurrentDeckQueries = 6;
    private const int MaxHoistedFrequencyKeys = 400_000;

    public static bool ReviewsLimitedToStudyDecks(StudySettingsDto settings) => settings.ReviewFrom == StudyReviewFrom.StudyDecksOnly;

    /// <summary>Kanji decks stay out of every study surface while kanji study is off; switching it off hides them without deleting them.</summary>
    public static int RemoveHiddenKanjiDecks(List<UserStudyDeck> decks, StudySettingsDto settings)
        => settings.KanjiStudyEnabled == true ? 0 : decks.RemoveAll(sd => sd.DeckType == StudyDeckType.KanjiDynamic);

    public async Task<List<UserStudyDeck>> LoadActiveStudyDecks(string userId, StudySettingsDto settings)
    {
        var decks = await userContext.UserStudyDecks
                                     .AsNoTracking()
                                     .Where(sd => sd.UserId == userId && sd.IsActive)
                                     .OrderBy(sd => sd.SortOrder)
                                     .ToListAsync();
        RemoveHiddenKanjiDecks(decks, settings);
        return decks;
    }

    public async Task<HashSet<long>> GetStudyDeckBaseKeys(List<UserStudyDeck> activeStudyDecks)
    {
        var mediaDecks = activeStudyDecks
            .Where(sd => sd.DeckType.DrawsFromDecks())
            .ToList();
        var wordKeys = await GetFilteredMediaWordKeys(mediaDecks);

        var staticDeckIds = activeStudyDecks
            .Where(sd => sd.DeckType.HasMaterialisedWords())
            .Select(sd => sd.UserStudyDeckId).ToList();
        if (staticDeckIds.Count > 0)
            wordKeys.UnionWith(await deckWordResolver.GetStaticDeckWordKeys(staticDeckIds));

        return wordKeys;
    }

    public async Task<HashSet<long>> BuildDeckReviewFilter(
        string userId,
        StudySettingsDto settings,
        List<(int WordId, byte ReadingIndex)>? cardKeys = null,
        List<UserStudyDeck>? activeStudyDecks = null,
        HashSet<long>? baseKeys = null)
    {
        var studyDecks = activeStudyDecks ?? await LoadActiveStudyDecks(userId, settings);
        var wordKeys = baseKeys != null ? new HashSet<long>(baseKeys) : await GetStudyDeckBaseKeys(studyDecks);

        if (cardKeys != null)
        {
            var globalDynamicDecks = studyDecks.Where(sd => sd.DeckType == StudyDeckType.GlobalDynamic).ToList();
            if (globalDynamicDecks.Count > 0)
            {
                var unmatchedWordIds = cardKeys
                    .Where(k => !wordKeys.Contains(WordFormHelper.EncodeWordKey(k.WordId, k.ReadingIndex)))
                    .Select(k => k.WordId)
                    .Distinct()
                    .ToList();

                if (unmatchedWordIds.Count > 0)
                {
                    foreach (var gd in globalDynamicDecks)
                    {
                        wordKeys.UnionWith(await deckWordResolver.GetGlobalDynamicWordKeysForWordIds(
                            gd.MinGlobalFrequency, gd.MaxGlobalFrequency, gd.PosFilter, unmatchedWordIds, gd.ExcludeKana,
                                FrequencyScope.From(gd)));
                    }
                }
            }

            await AddLockingComponents(userId, settings, cardKeys, studyDecks, wordKeys);
        }

        return wordKeys;
    }

    /// <summary>A component leaves the scope at the gate's tier: it is covered only while a deck word that has no card yet waits for it.</summary>
    private async Task AddLockingComponents(string userId, StudySettingsDto settings, List<(int WordId, byte ReadingIndex)> cardKeys,
                                            List<UserStudyDeck> studyDecks, HashSet<long> wordKeys)
    {
        if (ComponentGateService.Effective(settings) == ComponentGate.Off) return;

        var tracked = await trackedWords.Load(userId, settings);
        var gate = await componentGate.For(settings, tracked);
        if (gate == null) return;

        var waiting = new Dictionary<long, List<long>>();
        foreach (var card in cardKeys)
        {
            var key = WordFormHelper.EncodeWordKey(card.WordId, card.ReadingIndex);
            if (wordKeys.Contains(key) || tracked.PassedGate(key)) continue;

            foreach (var compound in gate.CompoundsOf(key))
            {
                if (tracked.Has(compound) || !gate.WaitsFor(compound, key)) continue;

                if (!waiting.TryGetValue(key, out var compounds))
                    waiting[key] = compounds = [];
                compounds.Add(compound);
            }
        }

        if (waiting.Count == 0) return;

        var deckKeys = wordKeys;
        var globalDynamicDecks = studyDecks.Where(sd => sd.DeckType == StudyDeckType.GlobalDynamic).ToList();
        if (globalDynamicDecks.Count > 0)
        {
            var compoundWordIds = waiting.Values.SelectMany(c => c)
                                         .Where(c => !wordKeys.Contains(c))
                                         .Select(c => WordFormHelper.DecodeWordKey(c).WordId)
                                         .Distinct()
                                         .ToList();
            if (compoundWordIds.Count > 0)
            {
                deckKeys = new HashSet<long>(wordKeys);
                foreach (var gd in globalDynamicDecks)
                {
                    deckKeys.UnionWith(await deckWordResolver.GetGlobalDynamicWordKeysForWordIds(
                        gd.MinGlobalFrequency, gd.MaxGlobalFrequency, gd.PosFilter, compoundWordIds, gd.ExcludeKana, FrequencyScope.From(gd)));
                }
            }
        }

        wordKeys.UnionWith(waiting.Where(w => w.Value.Any(deckKeys.Contains)).Select(w => w.Key).ToList());
    }

    public async Task<HashSet<string>> BuildKanjiReviewFilter(string userId, StudySettingsDto settings, List<UserStudyDeck>? activeStudyDecks = null)
    {
        var studyDecks = activeStudyDecks ?? await LoadActiveStudyDecks(userId, settings);
        var characters = new HashSet<string>(StringComparer.Ordinal);

        var kanjiDecks = studyDecks.Where(sd => sd.DeckType == StudyDeckType.KanjiDynamic).ToList();
        if (kanjiDecks.Count > 0)
        {
            var specs = await kanjiDeckResolver.SpecsOf(kanjiDecks);
            foreach (var deck in kanjiDecks)
                characters.UnionWith((await kanjiDeckResolver.ResolveKanjiCandidates(specs[deck.UserStudyDeckId] with { IncludeRare = true }, NoKanji)).Kanji);
        }

        var gate = await kanjiGate.ForUser(userId, settings);
        if (gate == null) return characters;

        var learning = new bool[gate.Map.Characters.Count];
        var anyLearning = false;
        for (var id = 0; id < learning.Length; id++)
        {
            learning[id] = gate.Learning((ushort)id) && !characters.Contains(gate.Map.Characters[id]);
            anyLearning |= learning[id];
        }

        if (!anyLearning) return characters;

        var tracked = await trackedWords.Load(userId, settings);
        var components = await componentGate.For(settings, tracked);
        var unpassed = new List<long>();
        var wordDecks = studyDecks.Where(sd => sd.DeckType != StudyDeckType.KanjiDynamic).ToList();
        foreach (var key in await GetNewWordCandidateKeys(wordDecks))
        {
            if (tracked.Has(key)) continue;

            AddLearningKanji(key);
            if (components == null) continue;

            components.Unpassed(key, unpassed);
            foreach (var component in unpassed)
                if (!tracked.Has(component))
                    AddLearningKanji(component);
        }

        return characters;

        void AddLearningKanji(long wordKey)
        {
            foreach (var id in gate.Map.KanjiOf(wordKey))
                if (learning[id])
                    characters.Add(gate.Map.Characters[id]);
        }
    }

    public async Task<ReviewScopeFilter> BuildReviewFilter(string userId, StudySettingsDto settings, CardType cardType,
                                                           List<(int WordId, byte ReadingIndex)> wordCards,
                                                           List<UserStudyDeck>? activeStudyDecks = null, HashSet<long>? baseKeys = null)
        => cardType switch
        {
            CardType.Word => ReviewScopeFilter.ForWords(await BuildDeckReviewFilter(userId, settings, wordCards, activeStudyDecks, baseKeys)),
            CardType.Kanji => ReviewScopeFilter.ForKanji(await BuildKanjiReviewFilter(userId, settings, activeStudyDecks)),
            _ => throw new ArgumentOutOfRangeException(nameof(cardType), cardType, "Unknown card type.")
        };

    public async Task<HashSet<long>> GetNewWordCandidateKeys(List<UserStudyDeck> studyDecks, HashSet<long>? baseKeys = null)
    {
        var candidateKeys = new HashSet<long>(baseKeys ?? await GetStudyDeckBaseKeys(studyDecks));

        foreach (var sd in studyDecks.Where(sd => sd.DeckType == StudyDeckType.GlobalDynamic))
            candidateKeys.UnionWith(await deckWordResolver.GetGlobalDynamicWordKeys(sd.MinGlobalFrequency, sd.MaxGlobalFrequency, sd.PosFilter,
                                                                                    sd.ExcludeKana, FrequencyScope.From(sd)));
        return candidateKeys;
    }

    public async Task<HashSet<long>> GetFilteredMediaWordKeys(List<UserStudyDeck> mediaStudyDecks)
    {
        var wordKeys = new HashSet<long>();
        if (mediaStudyDecks.Count == 0) return wordKeys;

        // Group decks merge every member deck per query; their known-word-independent sets come from the membership cache instead.
        var cached = mediaStudyDecks.Where(sd => sd.DeckType == StudyDeckType.MediaGroup && !DependsOnKnownWords(sd)).ToList();
        foreach (var sd in cached)
            wordKeys.UnionWith(await deckMembership.GetDeckSet(sd));

        var live = mediaStudyDecks.Except(cached).ToList();
        var sources = await wordSources.ResolveAsync(live);

        var globalFrequencyKeysByRange = await LoadGlobalFrequencyRanges(live);
        var deckQueryGate = new SemaphoreSlim(MaxConcurrentDeckQueries);
        var countTasks = new List<Task<(int Count, HashSet<long> WordKeys)>>();

        foreach (var sd in live)
        {
            if (!sources.TryGetValue(sd.UserStudyDeckId, out var source)) continue;

            if ((DeckDownloadType)sd.DownloadType == DeckDownloadType.TargetCoverage && sd.TargetPercentage.HasValue)
            {
                countTasks.Add(CountWithFactoryContext((ctx, uCtx, us) => new DeckWordResolver(ctx, uCtx, us, wordFormCache, memoryCache)
                    .CountTargetCoverageWords(source, sd.TargetPercentage.Value, sd.ExcludeKana, sd.PosFilter, sd.StartFromKnown),
                    deckQueryGate));
            }
            else
            {
                var request = DeckWordResolveRequest.ForStudyDeck(sd, source);
                globalFrequencyKeysByRange.TryGetValue((sd.MinFrequency, sd.MaxFrequency), out var frequencyKeys);
                countTasks.Add(CountWithFactoryContext((ctx, uCtx, us) => new DeckWordResolver(ctx, uCtx, us, wordFormCache, memoryCache)
                    .CountDeckWords(request, sd.ExcludeKana, frequencyKeys),
                    deckQueryGate));
            }
        }

        foreach (var (_, keys) in await Task.WhenAll(countTasks))
            wordKeys.UnionWith(keys);

        return wordKeys;
    }

    private static bool DependsOnKnownWords(UserStudyDeck sd) =>
        (DeckDownloadType)sd.DownloadType == DeckDownloadType.TargetCoverage && sd.TargetPercentage.HasValue && sd.StartFromKnown;

    public async Task<Dictionary<(int Min, int Max), HashSet<long>>> LoadGlobalFrequencyRanges(List<UserStudyDeck> studyDecks)
    {
        var ranges = studyDecks
            .Where(sd => sd.DeckType.DrawsFromDecks()
                         && (DeckDownloadType)sd.DownloadType == DeckDownloadType.TopGlobalFrequency)
            .Select(sd => (Min: sd.MinFrequency, Max: sd.MaxFrequency))
            .Distinct()
            .ToList();

        var result = new Dictionary<(int Min, int Max), HashSet<long>>();
        if (ranges.Count == 0) return result;

        foreach (var range in ranges)
        {
            var rows = await context.WordFormFrequencies
                .AsNoTracking()
                .Where(wff => wff.FrequencyRank >= range.Min && wff.FrequencyRank <= range.Max)
                .Select(wff => new { wff.WordId, wff.ReadingIndex })
                .Take(MaxHoistedFrequencyKeys + 1)
                .ToListAsync();

            if (rows.Count > MaxHoistedFrequencyKeys) continue;

            result[range] = rows.Select(r => WordFormHelper.EncodeWordKey(r.WordId, r.ReadingIndex)).ToHashSet();
        }

        return result;
    }

    public async Task<T> CountWithFactoryContext<T>(Func<JitenDbContext, UserDbContext, ICurrentUserService, Task<T>> query,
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
}

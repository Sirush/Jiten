using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

/// <summary>Forms that are never offered as new: carded forms, the forms those make redundant, and word set members.</summary>
/// <param name="PassedKeys">Carded forms that reached the component gate's tier, and the forms those make redundant; null while that gate is off.</param>
public sealed record TrackedWords(HashSet<long> Keys, UserWordSets Covered, HashSet<long>? PassedKeys)
{
    public bool Has(long key) => Keys.Contains(key) || Covered.Covers(key);

    /// <summary>A word set member passes like a card at the tier.</summary>
    public bool PassedGate(long key) => Covered.Covers(key) || PassedKeys!.Contains(key);
}

public interface ITrackedWordsLoader
{
    Task<TrackedWords> Load(string userId, StudySettingsDto settings);
}

public sealed class TrackedWordsLoader(
    UserDbContext userContext,
    IWordSetMemberCache wordSetCache,
    IWordFormSiblingCache wordFormCache,
    IDerivationLinkCache derivationCache) : ITrackedWordsLoader
{
    public async Task<TrackedWords> Load(string userId, StudySettingsDto settings)
    {
        var gate = ComponentGateService.Effective(settings);
        var keys = new HashSet<long>();
        var derivationCategories = DerivationSettingsHelper.Parse(settings.DerivationalRedundancyCategories);
        var cardKeys = new List<(int WordId, byte ReadingIndex)>();
        var passedCards = gate == ComponentGate.Off ? null : new List<(int WordId, byte ReadingIndex)>();

        var cards = userContext.WordCards.AsNoTracking().Where(c => c.UserId == userId);
        if (passedCards == null)
        {
            await foreach (var c in cards.Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex }).AsAsyncEnumerable())
                cardKeys.Add((c.WordId, c.ReadingIndex));
        }
        else
        {
            await foreach (var c in cards.Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex, c.State, c.Due, c.LastReview })
                                         .AsAsyncEnumerable())
            {
                cardKeys.Add((c.WordId, c.ReadingIndex));
                if (ComponentGateService.Passes(gate, c.State, c.Due, c.LastReview))
                    passedCards.Add((c.WordId, c.ReadingIndex));
            }
        }

        foreach (var c in cardKeys)
            keys.Add(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex));

        var covered = await wordSetCache.LoadForUserAsync(userContext, userId, withKanaRedundancy: true, derivationCategories: derivationCategories);

        // Pair-level covers only: a form is skipped when one of its own covering siblings is known,
        // which is the same rule the deck counter and vocabulary page apply.
        WordFormHelper.ExpandKanaRedundancyKeys(wordFormCache, cardKeys, keys);
        WordFormHelper.ExpandDerivationRedundancyKeys(derivationCache, derivationCategories, cardKeys, keys);

        HashSet<long>? passedKeys = null;
        if (passedCards != null)
        {
            passedKeys = passedCards.Select(c => WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex)).ToHashSet();
            WordFormHelper.ExpandKanaRedundancyKeys(wordFormCache, passedCards, passedKeys);
            WordFormHelper.ExpandDerivationRedundancyKeys(derivationCache, derivationCategories, passedCards, passedKeys);
        }

        return new TrackedWords(keys, covered, passedKeys);
    }
}

/// <param name="Tracked">The word is already tracked below the gate's tier, so nothing is left to add for it.</param>
/// <param name="Words">The first locked words that need the component, in the order they were scanned.</param>
public sealed record GateComponent(long Key, bool Tracked, List<long> Words)
{
    public const int WordSampleSize = 3;

    public int WordCount { get; set; }
}

/// <summary>Collects the component words that lock the words it is given, in the order they are first needed.</summary>
public sealed class ComponentGateScan(ComponentGateFilter gate, TrackedWords tracked)
{
    private readonly Dictionary<long, GateComponent> _byKey = new();
    private readonly List<long> _unpassed = [];

    public List<GateComponent> Components { get; } = [];

    public int LockedWords { get; private set; }

    public void Add(long wordKey)
    {
        gate.Unpassed(wordKey, _unpassed);
        foreach (var component in _unpassed)
        {
            if (!_byKey.TryGetValue(component, out var entry))
            {
                entry = new GateComponent(component, tracked.Has(component), []);
                _byKey[component] = entry;
                Components.Add(entry);
            }

            entry.WordCount++;
            if (entry.Words.Count < GateComponent.WordSampleSize)
                entry.Words.Add(wordKey);
        }

        if (_unpassed.Count > 0) LockedWords++;
    }
}

/// <summary>One user's component gate: a new word is locked while any of its component words has not passed. Not thread-safe: one request owns it.</summary>
public sealed class ComponentGateFilter(WordComponentMap map, TrackedWords tracked, int maxComponentRank)
{
    private readonly Predicate<long> _passed = tracked.PassedGate;
    private readonly List<long> _buffer = [];

    /// <summary>The components the word still waits for under the user's rank limit, replacing the contents of <paramref name="into"/>.</summary>
    public void Unpassed(long wordKey, List<long> into)
    {
        into.Clear();
        map.ComponentsOf(wordKey, maxComponentRank, into);
        if (into.Count > 0)
            into.RemoveAll(_passed);
    }

    public bool Locks(long wordKey)
    {
        Unpassed(wordKey, _buffer);
        return _buffer.Count > 0;
    }

    /// <summary>The compounds the component could lock, before any check on the compound itself.</summary>
    public ReadOnlySpan<long> CompoundsOf(long componentKey) => map.CompoundsOf(componentKey);

    public bool WaitsFor(long compoundKey, long componentKey)
    {
        Unpassed(compoundKey, _buffer);
        return _buffer.Contains(componentKey);
    }
}

public interface IComponentGateService
{
    /// <summary>Null while the gate is off.</summary>
    Task<ComponentGateFilter?> For(StudySettingsDto settings, TrackedWords tracked);
}

public sealed class ComponentGateService(IWordComponentCache wordComponents) : IComponentGateService
{
    public static ComponentGate Effective(StudySettingsDto settings) => settings.ComponentGate ?? ComponentGate.Off;

    /// <summary>0 lifts the limit.</summary>
    public static int MaxComponentRank(StudySettingsDto settings)
        => Math.Max(0, settings.ComponentGateMaxRank ?? WordComponentMap.DefaultMaxComponentRank);

    /// <summary>A mastered, blacklisted or suspended card passes at every tier: the user took the word out of study.</summary>
    public static bool Passes(ComponentGate gate, FsrsState state, DateTime due, DateTime? lastReview) => state switch
    {
        FsrsState.Mastered or FsrsState.Blacklisted or FsrsState.Suspended => true,
        FsrsState.Review => gate == ComponentGate.Young || KnownWordRules.IsMatureInterval(due, lastReview),
        _ => false
    };

    public async Task<ComponentGateFilter?> For(StudySettingsDto settings, TrackedWords tracked)
        => tracked.PassedKeys == null || Effective(settings) == ComponentGate.Off
            ? null
            : new ComponentGateFilter(await wordComponents.GetAsync(), tracked, MaxComponentRank(settings));
}

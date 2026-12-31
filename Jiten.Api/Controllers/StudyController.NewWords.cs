using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

public partial class StudyController
{
    private const int MaxGateKanjiListed = 300;
    private const int MaxComponentGateRank = 1_000_000;

    private Task<TrackedWords> LoadTrackedWords(string userId, StudySettingsDto settings) => trackedWordsLoader.Load(userId, settings);

    /// <summary>The gates on new words; a held word is skipped, and what it waits for is taught first.</summary>
    private sealed record NewWordGates(KanjiGateFilter? Kanji, ComponentGateFilter? Components)
    {
        /// <summary>The components to teach before a held word: those that have not passed and have no card yet.</summary>
        public void MissingComponents(long wordKey, TrackedWords tracked, List<long> into)
        {
            into.Clear();
            if (Components == null) return;

            Components.Unpassed(wordKey, into);
            if (into.Count > 0)
                into.RemoveAll(tracked.Has);
        }
    }

    private static bool AnyGateOn(StudySettingsDto settings)
        => KanjiGateService.Effective(settings) != KanjiGate.Off || ComponentGateService.Effective(settings) != ComponentGate.Off;

    /// <summary>Null while both gates are off.</summary>
    private async Task<NewWordGates?> LoadNewWordGates(string userId, StudySettingsDto settings, TrackedWords tracked)
    {
        var kanji = await kanjiGate.ForUser(userId, settings);
        var components = await componentGate.For(settings, tracked);
        return kanji == null && components == null ? null : new NewWordGates(kanji, components);
    }

    /// <summary>The active decks that feed new words, with each deck's ordered candidates resolved once per request.</summary>
    private sealed class NewWordSources(List<UserStudyDeck> decks, Dictionary<int, DeckWordSource> deckSources, FrequencyScope frequencyOrder)
    {
        public List<UserStudyDeck> Decks => decks;
        public Dictionary<int, DeckWordSource> DeckSources => deckSources;
        public FrequencyScope FrequencyOrder => frequencyOrder;
        public Dictionary<int, List<(int WordId, byte ReadingIndex)>?> Candidates { get; } = new();
    }

    private async Task<NewWordSources> LoadNewWordSources(string userId, List<UserStudyDeck> activeDecks)
        => new(activeDecks, await wordSources.ResolveAsync(activeDecks), await frequencySource.Resolve(userId));

    /// <summary>A deck's words in its own order, before tracked words are taken out; null for a deck that holds no words.</summary>
    private async Task<List<(int WordId, byte ReadingIndex)>?> ResolveNewWordCandidates(NewWordSources sources, UserStudyDeck studyDeck)
    {
        if (sources.Candidates.TryGetValue(studyDeck.UserStudyDeckId, out var resolved))
            return resolved;

        List<(int WordId, byte ReadingIndex)>? wordPairs = null;

        if (studyDeck.DeckType.DrawsFromDecks())
        {
            if (sources.DeckSources.TryGetValue(studyDeck.UserStudyDeckId, out var source))
            {
                var (words, error) = await deckWordResolver.ResolveDeckWords(
                    DeckWordResolveRequest.ForStudyDeck(studyDeck, source, sources.FrequencyOrder));

                if (error == null && words != null)
                {
                    wordPairs = words.Select(w => (w.WordId, w.ReadingIndex)).ToList();
                    if (studyDeck.Order == (int)DeckOrder.SentenceUnlock && studyDeck.DeckId.HasValue)
                        wordPairs = await sentenceUnlockOrder.OrderAsync(studyDeck.DeckId.Value, wordPairs, w => w);
                }
            }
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
            var staticWords = await deckWordResolver.ResolveStaticDeckWords(studyDeck.UserStudyDeckId, studyDeck.Order,
                                                                            orderSource: StaticOrderSource(studyDeck, sources.FrequencyOrder));
            wordPairs = staticWords.Select(w => (w.WordId, w.ReadingIndex)).ToList();
        }

        if (wordPairs != null && studyDeck.ExcludeKana)
        {
            var kanaFormKeys = await WordFormHelper.GetKanaFormKeys(context, wordPairs.Select(w => w.WordId).Distinct());
            if (kanaFormKeys.Count > 0)
                wordPairs = wordPairs.Where(w => !kanaFormKeys.Contains(WordFormHelper.EncodeWordKey(w.WordId, w.ReadingIndex))).ToList();
        }

        sources.Candidates[studyDeck.UserStudyDeckId] = wordPairs;
        return wordPairs;
    }

    /// <param name="Candidates">New words in serving order, each with the index of its lane; the caller takes its budget from the front.</param>
    /// <param name="LaneSources">Deck name by lane deck id, for the gatherings that name a word by the lane it was drawn from.</param>
    /// <param name="MergedLaneDeckIds">The media decks behind the one ranked lane of cross-deck frequency; empty otherwise.</param>
    /// <param name="NeededFor">For a component the gate added, the held word it stands in for; such a word comes from no deck.</param>
    private sealed record NewWordSelection(List<(int WordId, byte ReadingIndex, int Lane)> Candidates,
                                           List<NewCardLane<(int WordId, byte ReadingIndex)>> Lanes,
                                           bool Rotates,
                                           Dictionary<long, string> SourceDeckNames,
                                           HashSet<long> SmartDeckKeys,
                                           Dictionary<int, (string Name, bool IsSmart)> LaneSources,
                                           List<int> MergedLaneDeckIds,
                                           Dictionary<long, long> NeededFor)
    {
        public HashSet<int> FeedingDeckIds(int budget)
        {
            var ids = new HashSet<int>();
            foreach (var c in Candidates.Take(budget))
            {
                if (MergedLaneDeckIds.Count > 0 && c.Lane == 0)
                    ids.UnionWith(MergedLaneDeckIds);
                else
                    ids.Add(Lanes[c.Lane].UserStudyDeckId);
            }

            return ids;
        }
    }

    /// <summary>Claims the words it picks in <paramref name="tracked"/>, so the same form is never offered by two decks. A word the component gate holds gives its place to its missing components, one level deep: a component is never held by its own components, only by the kanji gate.</summary>
    private async Task<NewWordSelection> SelectNewWords(NewWordSources sources, TrackedWords tracked, NewWordGates? gates,
                                                        StudySettingsDto settings, int? cursorDeckId, List<UserStudyDeck> studyDecks,
                                                        int newCardBudget)
    {
        var existingKeys = tracked.Keys;
        var sourceDeckNames = new Dictionary<long, string>();
        var smartDeckKeys = new HashSet<long>();
        var deckSources = sources.DeckSources;

        var isCrossDeck = settings.NewCardGathering == StudyNewCardGathering.CrossDeckFrequency;
        var isRoundRobin = settings.NewCardGathering == StudyNewCardGathering.RoundRobin;
        var lanes = new List<NewCardLane<(int WordId, byte ReadingIndex)>>();
        var laneSources = new Dictionary<int, (string Name, bool IsSmart)>();
        var mergedLaneDeckIds = new List<int>();
        var totalCandidates = 0;
        var allEligibleMediaKeys = isCrossDeck ? new HashSet<long>() : null;

        var components = gates?.Components;
        var neededFor = new Dictionary<long, long>();
        var missing = new List<long>();
        var heldMediaKeys = isCrossDeck && components != null ? new HashSet<long>() : null;

        void OfferComponents(long heldKey, List<(int WordId, byte ReadingIndex)> into, HashSet<long> offered, bool claim)
        {
            gates!.MissingComponents(heldKey, tracked, missing);
            foreach (var component in missing)
            {
                if (gates.Kanji?.Locks(component) == true || !offered.Add(component)) continue;

                if (claim)
                    existingKeys.Add(component);
                into.Add(WordFormHelper.DecodeWordKey(component));
                neededFor.TryAdd(component, heldKey);
            }
        }

        foreach (var studyDeck in sources.Decks)
        {
            var wordPairs = await ResolveNewWordCandidates(sources, studyDeck);
            if (wordPairs == null) continue;

            var deckName = deckSources.GetValueOrDefault(studyDeck.UserStudyDeckId)?.Title ?? studyDeck.Name;

            var claimsOnScan = !isRoundRobin && !isCrossDeck;
            var namesOnScan = claimsOnScan || (isCrossDeck && studyDeck.DeckType.DrawsFromDecks());
            var ranksAcrossDecks = isCrossDeck && studyDeck.DeckType.DrawsFromDecks();
            var deckCandidates = new List<(int WordId, byte ReadingIndex)>();
            var offered = components != null ? new HashSet<long>() : null;
            var holdsMediaWords = false;
            foreach (var word in wordPairs)
            {
                var key = WordFormHelper.EncodeWordKey(word.WordId, word.ReadingIndex);
                if (tracked.Has(key)) continue;
                if (components != null && components.Locks(key))
                {
                    if (ranksAcrossDecks)
                    {
                        heldMediaKeys!.Add(key);
                        holdsMediaWords = true;
                    }
                    else
                    {
                        OfferComponents(key, deckCandidates, offered!, claimsOnScan);
                    }

                    continue;
                }

                if (gates?.Kanji != null && gates.Kanji.Locks(key)) continue;
                if (offered != null && !offered.Add(key)) continue;
                if (claimsOnScan)
                    existingKeys.Add(key);
                deckCandidates.Add((word.WordId, word.ReadingIndex));
                if (namesOnScan && sourceDeckNames.TryAdd(key, deckName) && studyDeck.DeckType == StudyDeckType.Smart)
                    smartDeckKeys.Add(key);
            }
            if (!namesOnScan)
                laneSources[studyDeck.UserStudyDeckId] = (deckName, studyDeck.DeckType == StudyDeckType.Smart);

            if (ranksAcrossDecks)
            {
                foreach (var c in deckCandidates)
                    allEligibleMediaKeys!.Add(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex));
                if (deckCandidates.Count > 0 || holdsMediaWords)
                    mergedLaneDeckIds.Add(studyDeck.UserStudyDeckId);
                continue;
            }

            if (deckCandidates.Count > 0)
                lanes.Add(new NewCardLane<(int WordId, byte ReadingIndex)>(studyDeck.UserStudyDeckId, studyDeck.SortOrder, deckCandidates));

            totalCandidates += deckCandidates.Count;

            if (!isRoundRobin && !isCrossDeck && totalCandidates >= newCardBudget)
                break;
        }

        var ranked = new List<(int WordId, byte ReadingIndex)>();
        if (isCrossDeck && (allEligibleMediaKeys!.Count > 0 || heldMediaKeys is { Count: > 0 }))
        {
            var sourceDeckIds = deckSources.Values.SelectMany(src => src.DeckIds).Distinct().ToList();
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

            var offered = new HashSet<long>();
            foreach (var item in crossDeckOccurrences)
            {
                var key = WordFormHelper.EncodeWordKey(item.WordId, (byte)item.ReadingIndex);
                if (heldMediaKeys != null && heldMediaKeys.Contains(key))
                    OfferComponents(key, ranked, offered, claim: false);
                else if (allEligibleMediaKeys.Contains(key) && offered.Add(key))
                    ranked.Add((item.WordId, (byte)item.ReadingIndex));
            }
        }

        if (ranked.Count > 0)
        {
            // Every media and media group deck shares one ranked lane; the first of them by sort order identifies it for the cursor.
            var firstMedia = sources.Decks.First(sd => sd.DeckType.DrawsFromDecks() && deckSources.ContainsKey(sd.UserStudyDeckId));
            lanes.Insert(0, new NewCardLane<(int WordId, byte ReadingIndex)>(firstMedia.UserStudyDeckId, firstMedia.SortOrder, ranked));
        }
        else
        {
            mergedLaneDeckIds.Clear();
        }

        var rotates = (isRoundRobin || isCrossDeck) && lanes.Count > 1;
        List<(int WordId, byte ReadingIndex, int Lane)> candidates;
        if (rotates)
        {
            var startLane = ResolveCursorLane(lanes, cursorDeckId, studyDecks);
            candidates = InterleaveLanes(lanes, startLane, existingKeys, c => WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex))
                         .Select(c => (c.Item.WordId, c.Item.ReadingIndex, c.Lane))
                         .ToList();
        }
        else if (isRoundRobin || isCrossDeck)
        {
            candidates = lanes.SelectMany((lane, i) => lane.Candidates.Select(c => (c.WordId, c.ReadingIndex, i)))
                .Where(c => existingKeys.Add(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex)))
                .ToList();
        }
        else
        {
            candidates = lanes.SelectMany((lane, i) => lane.Candidates.Select(c => (c.WordId, c.ReadingIndex, i))).ToList();
        }

        return new NewWordSelection(candidates, lanes, rotates, sourceDeckNames, smartDeckKeys, laneSources, mergedLaneDeckIds, neededFor);
    }

    /// <summary>Walks the word decks in study order, so the kanji come out in the order the locked words would have been served; a held word's missing components count as words too.</summary>
    /// <param name="stopAtMissing">Stops once this many kanji without a card are found; null walks every deck.</param>
    /// <param name="resolvedDecksOnly">Stops at the first deck whose order this request has not resolved yet, so the walk costs no query.</param>
    private async Task<KanjiGateScan> ScanGateKanji(NewWordSources sources, TrackedWords tracked, NewWordGates gates, int? stopAtMissing,
                                                    bool resolvedDecksOnly = false)
    {
        var scan = new KanjiGateScan(gates.Kanji!);
        var walked = new HashSet<long>();
        var scanned = new HashSet<long>();
        var missing = new List<long>();
        foreach (var studyDeck in sources.Decks)
        {
            if (resolvedDecksOnly && !sources.Candidates.ContainsKey(studyDeck.UserStudyDeckId)) break;

            var candidates = await ResolveNewWordCandidates(sources, studyDeck);
            if (candidates == null) continue;

            foreach (var word in candidates)
            {
                var key = WordFormHelper.EncodeWordKey(word.WordId, word.ReadingIndex);
                if (tracked.Has(key) || !walked.Add(key)) continue;

                gates.MissingComponents(key, tracked, missing);
                foreach (var component in missing)
                    if (scanned.Add(component))
                        scan.Add(component);

                if (scanned.Add(key)) scan.Add(key);
                if (scan.Missing >= stopAtMissing) return scan;
            }
        }

        return scan;
    }

    /// <summary>Walks the word decks in study order, so the components come out in the order the locked words would have been served.</summary>
    private async Task<ComponentGateScan> ScanGateComponents(NewWordSources sources, TrackedWords tracked, ComponentGateFilter gate)
    {
        var scan = new ComponentGateScan(gate, tracked);
        var seen = new HashSet<long>();
        foreach (var studyDeck in sources.Decks)
        {
            var candidates = await ResolveNewWordCandidates(sources, studyDeck);
            if (candidates == null) continue;

            foreach (var word in candidates)
            {
                var key = WordFormHelper.EncodeWordKey(word.WordId, word.ReadingIndex);
                if (!tracked.Has(key) && seen.Add(key))
                    scan.Add(key);
            }
        }

        return scan;
    }

    private async Task<Dictionary<long, string>> LoadWordTexts(IEnumerable<long> wordKeys)
    {
        var keys = wordKeys.ToHashSet();
        var wordIds = keys.Select(k => WordFormHelper.DecodeWordKey(k).WordId).Distinct().ToList();
        if (wordIds.Count == 0) return [];

        var forms = await context.WordForms.AsNoTracking()
                                 .Where(wf => wordIds.Contains(wf.WordId))
                                 .Select(wf => new { wf.WordId, wf.ReadingIndex, wf.Text })
                                 .ToListAsync();
        return forms.Select(f => (Key: WordFormHelper.EncodeWordKey(f.WordId, f.ReadingIndex), f.Text))
                    .Where(f => keys.Contains(f.Key))
                    .ToDictionary(f => f.Key, f => f.Text);
    }

    /// <summary>Walks every word the active decks could offer, in no order: cheap next to the ordered walk, which resolves each deck's order.</summary>
    /// <param name="Kanji">Null while the kanji gate is off.</param>
    /// <param name="Components">Null while the component gate is off.</param>
    /// <param name="OpenWords">Words that can be served now: deck words no gate holds, and the missing components the kanji gate lets through.</param>
    /// <param name="OpenDeckIds">Decks that can still feed a word; null unless asked for.</param>
    private sealed record UnorderedGateScan(KanjiGateScan? Kanji, ComponentGateScan? Components, int OpenWords, List<int>? OpenDeckIds);

    /// <param name="perDeck">Loads the decks one at a time to tell which are open, which is slower than loading them together.</param>
    private async Task<UnorderedGateScan> ScanGatesUnordered(List<UserStudyDeck> activeStudyDecks, TrackedWords tracked, NewWordGates gates,
                                                             bool perDeck = false)
    {
        var kanjiScan = gates.Kanji != null ? new KanjiGateScan(gates.Kanji) : null;
        var componentScan = gates.Components != null ? new ComponentGateScan(gates.Components, tracked) : null;
        var heldWords = new HashSet<long>();
        var kanjiLocked = new HashSet<long>();
        var open = new HashSet<long>();
        var missing = new List<long>();
        var openDeckIds = perDeck ? new List<int>() : null;
        var wordDecks = activeStudyDecks.Where(sd => sd.DeckType != StudyDeckType.KanjiDynamic).ToList();
        foreach (var decks in perDeck ? wordDecks.Select(d => new List<UserStudyDeck> { d }) : [wordDecks])
        {
            var isOpen = false;
            foreach (var key in await NewWordCandidateKeys(decks, null))
            {
                if (tracked.Has(key)) continue;

                var held = gates.Components != null && gates.Components.Locks(key);
                if (held)
                {
                    if (heldWords.Add(key)) componentScan!.Add(key);

                    gates.MissingComponents(key, tracked, missing);
                    foreach (var component in missing)
                    {
                        if (gates.Kanji != null && gates.Kanji.Locks(component))
                        {
                            if (kanjiLocked.Add(component)) kanjiScan!.Add(component);
                        }
                        else
                        {
                            isOpen = true;
                            open.Add(component);
                        }
                    }
                }

                if (gates.Kanji != null && gates.Kanji.Locks(key))
                {
                    if (kanjiLocked.Add(key)) kanjiScan!.Add(key);
                }
                else if (!held)
                {
                    isOpen = true;
                    open.Add(key);
                }
            }

            if (isOpen) openDeckIds?.Add(decks[0].UserStudyDeckId);
        }

        return new UnorderedGateScan(kanjiScan, componentScan, open.Count, openDeckIds);
    }

    /// <summary>Walks every deck in order only when more kanji are missing than the limit; with few left that walk would read each deck to its end.</summary>
    private async Task<List<(string Character, string? NeededFor)>> GateKanjiLane(NewWordSources sources, TrackedWords tracked, NewWordGates gates,
                                                                                  int limit)
    {
        var scan = await ScanGateKanji(sources, tracked, gates, limit, resolvedDecksOnly: true);
        if (scan.Missing < limit)
        {
            scan = (await ScanGatesUnordered(sources.Decks, tracked, gates)).Kanji!;
            if (scan.Missing > limit)
                scan = await ScanGateKanji(sources, tracked, gates, limit);
        }

        var missing = scan.Kanji.Where(k => !k.Tracked).Take(limit).ToList();
        var texts = await LoadWordTexts(missing.Select(k => k.Words[0]));
        return missing.Select(k => (k.Character, texts.GetValueOrDefault(k.Words[0]))).ToList();
    }

    /// <param name="LockedWords">Words the kanji gate holds.</param>
    /// <param name="MissingKanji">Kanji without a card that lock a word.</param>
    /// <param name="ComponentLockedWords">Words the component gate holds.</param>
    /// <param name="BlockingComponents">Component words those wait for, whether or not they have a card yet.</param>
    private sealed record GateOverview(NewWordGates Gates, TrackedWords Tracked, int LockedWords, int BlockingKanji, HashSet<string> MissingKanji,
                                       int ComponentLockedWords, int BlockingComponents, int OpenWords, List<int>? OpenDeckIds);

    private Task<GateOverview?>? _gateOverview;

    /// <summary>Counted over every word the active decks could offer, in no order; null while both gates are off.</summary>
    private Task<GateOverview?> LoadGateOverview(string userId, StudySettingsDto settings, Func<Task<List<UserStudyDeck>>> activeStudyDecks)
        => _gateOverview ??= ComputeGateOverview(userId, settings, activeStudyDecks);

    private async Task<GateOverview?> ComputeGateOverview(string userId, StudySettingsDto settings, Func<Task<List<UserStudyDeck>>> activeStudyDecks)
    {
        if (!AnyGateOn(settings)) return null;

        var tracked = await LoadTrackedWords(userId, settings);
        var gates = await LoadNewWordGates(userId, settings, tracked);
        if (gates == null) return null;

        var scan = await ScanGatesUnordered(await activeStudyDecks(), tracked, gates,
                                            perDeck: settings.NewCardGathering != StudyNewCardGathering.TopDeck);

        return new GateOverview(gates, tracked, scan.Kanji?.LockedWords ?? 0, scan.Kanji?.Kanji.Count ?? 0,
                                (scan.Kanji?.Kanji ?? []).Where(k => !k.Tracked).Select(k => k.Character).ToHashSet(StringComparer.Ordinal),
                                scan.Components?.LockedWords ?? 0, scan.Components?.Components.Count ?? 0,
                                scan.OpenWords, scan.OpenDeckIds);
    }

    private Task<HashSet<long>> NewWordCandidateKeys(List<UserStudyDeck> studyDecks, HashSet<long>? studyDeckBaseKeys)
        => studyDeckReviewScope.GetNewWordCandidateKeys(studyDecks, studyDeckBaseKeys);

    /// <summary>One count per user at a time: with many large decks each takes seconds, and parallel ones exhaust the database connections.</summary>
    [HttpGet("study-decks/unknown-words")]
    [EnableRateLimiting("unknown-words")]
    [SwaggerOperation(Summary = "Count the unknown words across the active study decks",
                      Description = "Counts each word once, even when several decks contain it. Deck filters apply; kanji decks are left out.")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IResult> GetUnknownWordTotal()
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var settings = await LoadStudySettings(userId);
        var decks = await LoadActiveStudyDecks(userId, settings);
        var kanaFilteredLists = decks.Where(sd => sd.DeckType.HasMaterialisedWords() && sd.ExcludeKana).ToList();

        var keys = await NewWordCandidateKeys(decks.Except(kanaFilteredLists).ToList(), null);
        if (kanaFilteredLists.Count > 0)
        {
            var listKeys = await deckWordResolver.GetStaticDeckWordKeys(kanaFilteredLists.Select(sd => sd.UserStudyDeckId).ToList());
            listKeys.ExceptWith(await WordFormHelper.GetKanaFormKeys(context, listKeys.Select(k => WordFormHelper.DecodeWordKey(k).WordId).Distinct()));
            keys.UnionWith(listKeys);
        }

        var tracked = await LoadTrackedWords(userId, settings);
        return Results.Ok(new { unknownWords = keys.Count(k => !tracked.Has(k)) });
    }

    [HttpGet("component-gate")]
    [SwaggerOperation(Summary = "List the component words that lock new words",
                      Description = "Only when the component gate is on. Components come in the order their words would be studied, each with up to three of the words waiting for it. A component in state 'learning' is already tracked below the gate's tier; one in state 'new' has no card and is added to the new words. The list stops at 300 components; totalComponents counts all of them.")]
    [ProducesResponseType(typeof(ComponentGateListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IResult> GetComponentGate()
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var settings = await LoadStudySettings(userId);
        var tracked = await LoadTrackedWords(userId, settings);
        var gate = await componentGate.For(settings, tracked);
        if (gate == null) return Results.Ok(new ComponentGateListDto());

        var sources = await LoadNewWordSources(userId, await LoadActiveStudyDecks(userId, settings));
        var scan = await ScanGateComponents(sources, tracked, gate);
        var listed = scan.Components.Take(MaxGateKanjiListed).ToList();
        var texts = await LoadWordTexts(listed.SelectMany(c => c.Words.Append(c.Key)));

        return Results.Ok(new ComponentGateListDto
                          {
                              Gate = ComponentGateService.Effective(settings),
                              LockedWords = scan.LockedWords,
                              TotalComponents = scan.Components.Count,
                              Components = listed.Select(c =>
                                                 {
                                                     var (wordId, readingIndex) = WordFormHelper.DecodeWordKey(c.Key);
                                                     return new ComponentGateEntryDto
                                                            {
                                                                WordId = wordId,
                                                                ReadingIndex = readingIndex,
                                                                Text = texts.GetValueOrDefault(c.Key) ?? "",
                                                                State = c.Tracked ? "learning" : "new",
                                                                WordCount = c.WordCount,
                                                                Words = c.Words.Select(texts.GetValueOrDefault).OfType<string>().ToList()
                                                            };
                                                 })
                                                 .ToList()
                          });
    }

    [HttpGet("kanji-gate")]
    [SwaggerOperation(Summary = "List the kanji that lock new words",
                      Description = "Only when the kanji gate is on. Kanji come in the order their words would be studied, each with up to three of the words waiting for it. A kanji in state 'learning' already has a card below the gate's tier; one in state 'new' has no card and is added to the new kanji. The list stops at 300 kanji; totalKanji counts all of them.")]
    [ProducesResponseType(typeof(KanjiGateListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IResult> GetKanjiGate()
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var settings = await LoadStudySettings(userId);
        if (KanjiGateService.Effective(settings) == KanjiGate.Off) return Results.Ok(new KanjiGateListDto());

        var tracked = await LoadTrackedWords(userId, settings);
        var gates = await LoadNewWordGates(userId, settings, tracked);
        if (gates?.Kanji == null) return Results.Ok(new KanjiGateListDto());

        var sources = await LoadNewWordSources(userId, await LoadActiveStudyDecks(userId, settings));
        var scan = await ScanGateKanji(sources, tracked, gates, null);
        var listed = scan.Kanji.Take(MaxGateKanjiListed).ToList();
        var texts = await LoadWordTexts(listed.SelectMany(k => k.Words));

        return Results.Ok(new KanjiGateListDto
                          {
                              Gate = KanjiGateService.Effective(settings),
                              LockedWords = scan.LockedWords,
                              TotalKanji = scan.Kanji.Count,
                              Kanji = listed.Select(k => new KanjiGateEntryDto
                                                         {
                                                             Character = k.Character,
                                                             State = k.Tracked ? "learning" : "new",
                                                             WordCount = k.WordCount,
                                                             Words = k.Words.Select(texts.GetValueOrDefault).OfType<string>().ToList()
                                                         })
                                            .ToList()
                          });
    }
}

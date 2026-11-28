using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

public partial class StudyController
{
    private const int MaxGateKanjiListed = 300;

    /// <summary>Forms that are never offered as new: carded forms, the forms those make redundant, and word set members.</summary>
    private sealed record TrackedWords(HashSet<long> Keys, UserWordSets Covered)
    {
        public bool Has(long key) => Keys.Contains(key) || Covered.Covers(key);
    }

    private async Task<TrackedWords> LoadTrackedWords(string userId, StudySettingsDto settings)
    {
        var keys = new HashSet<long>();
        var derivationCategories = DerivationSettingsHelper.Parse(settings.DerivationalRedundancyCategories);
        var cardKeys = new List<(int WordId, byte ReadingIndex)>();

        await foreach (var c in userContext.WordCards
                                           .AsNoTracking()
                                           .Where(c => c.UserId == userId)
                                           .Select(c => new { WordId = c.WordId!.Value, c.ReadingIndex })
                                           .AsAsyncEnumerable())
        {
            keys.Add(WordFormHelper.EncodeWordKey(c.WordId, c.ReadingIndex));
            cardKeys.Add((c.WordId, c.ReadingIndex));
        }

        var covered = await wordSetCache.LoadForUserAsync(userContext, userId, withKanaRedundancy: true, derivationCategories: derivationCategories);

        // Pair-level covers only: a form is skipped when one of its own covering siblings is known,
        // which is the same rule the deck counter and vocabulary page apply.
        WordFormHelper.ExpandKanaRedundancyKeys(wordFormCache, cardKeys, keys);
        WordFormHelper.ExpandDerivationRedundancyKeys(derivationCache, derivationCategories, cardKeys, keys);
        return new TrackedWords(keys, covered);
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
    private sealed record NewWordSelection(List<(int WordId, byte ReadingIndex, int Lane)> Candidates,
                                           List<NewCardLane<(int WordId, byte ReadingIndex)>> Lanes,
                                           bool Rotates,
                                           Dictionary<long, string> SourceDeckNames,
                                           HashSet<long> SmartDeckKeys,
                                           Dictionary<int, (string Name, bool IsSmart)> LaneSources,
                                           List<int> MergedLaneDeckIds)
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

    /// <summary>Claims the words it picks in <paramref name="tracked"/>, so the same form is never offered by two decks.</summary>
    private async Task<NewWordSelection> SelectNewWords(NewWordSources sources, TrackedWords tracked, KanjiGateFilter? gate,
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

        foreach (var studyDeck in sources.Decks)
        {
            var wordPairs = await ResolveNewWordCandidates(sources, studyDeck);
            if (wordPairs == null) continue;

            var deckName = deckSources.GetValueOrDefault(studyDeck.UserStudyDeckId)?.Title ?? studyDeck.Name;

            var claimsOnScan = !isRoundRobin && !isCrossDeck;
            var namesOnScan = claimsOnScan || (isCrossDeck && studyDeck.DeckType.DrawsFromDecks());
            var deckCandidates = new List<(int WordId, byte ReadingIndex)>();
            foreach (var word in wordPairs)
            {
                var key = WordFormHelper.EncodeWordKey(word.WordId, word.ReadingIndex);
                if (tracked.Has(key)) continue;
                if (gate != null && gate.Locks(key)) continue;
                if (claimsOnScan)
                    existingKeys.Add(key);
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
                if (deckCandidates.Count > 0)
                    mergedLaneDeckIds.Add(studyDeck.UserStudyDeckId);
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

            var ranked = new List<(int WordId, byte ReadingIndex)>();
            foreach (var item in crossDeckOccurrences)
            {
                var key = WordFormHelper.EncodeWordKey(item.WordId, (byte)item.ReadingIndex);
                if (allEligibleMediaKeys.Contains(key))
                    ranked.Add((item.WordId, (byte)item.ReadingIndex));
            }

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

        return new NewWordSelection(candidates, lanes, rotates, sourceDeckNames, smartDeckKeys, laneSources, mergedLaneDeckIds);
    }

    /// <summary>Walks the word decks in study order, so the kanji come out in the order the locked words would have been served.</summary>
    /// <param name="stopAtMissing">Stops once this many kanji without a card are found; null walks every deck.</param>
    /// <param name="resolvedDecksOnly">Stops at the first deck whose order this request has not resolved yet, so the walk costs no query.</param>
    private async Task<KanjiGateScan> ScanGateKanji(NewWordSources sources, TrackedWords tracked, KanjiGateFilter gate, int? stopAtMissing,
                                                    bool resolvedDecksOnly = false)
    {
        var scan = new KanjiGateScan(gate);
        var seen = new HashSet<long>();
        foreach (var studyDeck in sources.Decks)
        {
            if (resolvedDecksOnly && !sources.Candidates.ContainsKey(studyDeck.UserStudyDeckId)) break;

            var candidates = await ResolveNewWordCandidates(sources, studyDeck);
            if (candidates == null) continue;

            foreach (var word in candidates)
            {
                var key = WordFormHelper.EncodeWordKey(word.WordId, word.ReadingIndex);
                if (tracked.Has(key) || !seen.Add(key)) continue;

                scan.Add(key);
                if (scan.Missing >= stopAtMissing) return scan;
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
    /// <param name="OpenWords">Words that are neither tracked nor locked.</param>
    /// <param name="OpenDeckIds">Decks that still hold an open word; null unless asked for.</param>
    private sealed record UnorderedGateScan(KanjiGateScan Scan, int OpenWords, List<int>? OpenDeckIds);

    /// <param name="perDeck">Loads the decks one at a time to tell which are open, which is slower than loading them together.</param>
    private async Task<UnorderedGateScan> ScanGateKanjiUnordered(List<UserStudyDeck> activeStudyDecks, TrackedWords tracked, KanjiGateFilter gate,
                                                                 bool perDeck = false)
    {
        var scan = new KanjiGateScan(gate);
        var seen = new HashSet<long>();
        var openWords = 0;
        var openDeckIds = perDeck ? new List<int>() : null;
        var wordDecks = activeStudyDecks.Where(sd => sd.DeckType != StudyDeckType.KanjiDynamic).ToList();
        foreach (var decks in perDeck ? wordDecks.Select(d => new List<UserStudyDeck> { d }) : [wordDecks])
        {
            var isOpen = false;
            foreach (var key in await NewWordCandidateKeys(decks, null))
            {
                if (tracked.Has(key)) continue;

                var open = !gate.Locks(key);
                isOpen |= open;
                if (!seen.Add(key)) continue;

                if (open) openWords++;
                else scan.Add(key);
            }

            if (isOpen) openDeckIds?.Add(decks[0].UserStudyDeckId);
        }

        return new UnorderedGateScan(scan, openWords, openDeckIds);
    }

    /// <summary>Walks every deck in order only when more kanji are missing than the limit; with few left that walk would read each deck to its end.</summary>
    private async Task<List<(string Character, string? NeededFor)>> GateKanjiLane(NewWordSources sources, TrackedWords tracked, KanjiGateFilter gate,
                                                                                  int limit)
    {
        var scan = await ScanGateKanji(sources, tracked, gate, limit, resolvedDecksOnly: true);
        if (scan.Missing < limit)
        {
            scan = (await ScanGateKanjiUnordered(sources.Decks, tracked, gate)).Scan;
            if (scan.Missing > limit)
                scan = await ScanGateKanji(sources, tracked, gate, limit);
        }

        var missing = scan.Kanji.Where(k => !k.Tracked).Take(limit).ToList();
        var texts = await LoadWordTexts(missing.Select(k => k.Words[0]));
        return missing.Select(k => (k.Character, texts.GetValueOrDefault(k.Words[0]))).ToList();
    }

    /// <param name="MissingKanji">Kanji without a card that lock a word.</param>
    private sealed record GateOverview(KanjiGateFilter Gate, TrackedWords Tracked, int LockedWords, int BlockingKanji, HashSet<string> MissingKanji,
                                       int OpenWords, List<int>? OpenDeckIds);

    private Task<GateOverview?>? _gateOverview;

    /// <summary>Counted over every word the active decks could offer, in no order; null while the gate is off.</summary>
    private Task<GateOverview?> LoadGateOverview(string userId, StudySettingsDto settings, Func<Task<List<UserStudyDeck>>> activeStudyDecks)
        => _gateOverview ??= ComputeGateOverview(userId, settings, activeStudyDecks);

    private async Task<GateOverview?> ComputeGateOverview(string userId, StudySettingsDto settings, Func<Task<List<UserStudyDeck>>> activeStudyDecks)
    {
        var gate = await kanjiGate.ForUser(userId, settings);
        if (gate == null) return null;

        var tracked = await LoadTrackedWords(userId, settings);
        var (scan, openWords, openDeckIds) = await ScanGateKanjiUnordered(await activeStudyDecks(), tracked, gate,
                                                                          perDeck: settings.NewCardGathering != StudyNewCardGathering.TopDeck);

        return new GateOverview(gate, tracked, scan.LockedWords, scan.Kanji.Count,
                                scan.Kanji.Where(k => !k.Tracked).Select(k => k.Character).ToHashSet(StringComparer.Ordinal),
                                openWords, openDeckIds);
    }

    private async Task<HashSet<long>> NewWordCandidateKeys(List<UserStudyDeck> studyDecks, HashSet<long>? studyDeckBaseKeys)
    {
        var candidateKeys = new HashSet<long>(studyDeckBaseKeys ?? await GetStudyDeckBaseKeys(studyDecks));

        foreach (var sd in studyDecks.Where(sd => sd.DeckType == StudyDeckType.GlobalDynamic))
            candidateKeys.UnionWith(await deckWordResolver.GetGlobalDynamicWordKeys(sd.MinGlobalFrequency, sd.MaxGlobalFrequency, sd.PosFilter,
                                                                                    FrequencyScope.From(sd)));
        return candidateKeys;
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
        var gate = await kanjiGate.ForUser(userId, settings);
        if (gate == null) return Results.Ok(new KanjiGateListDto());

        var sources = await LoadNewWordSources(userId, await LoadActiveStudyDecks(userId, settings));
        var scan = await ScanGateKanji(sources, await LoadTrackedWords(userId, settings), gate, null);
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

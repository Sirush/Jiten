using System.Globalization;
using System.Text.Json;
using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

public partial class StudyController
{
    private const int MaxExcludedDrawSentences = 100;

    /// <param name="NextDeckId">The kanji deck the round-robin cursor moves to once this kanji is first reviewed; null outside rotation.</param>
    /// <param name="DeckName">Null for a kanji the gate added, which no deck offers.</param>
    /// <param name="ComponentOf">The deck kanji this one was added for as a component; null for a kanji of the deck's own source.</param>
    /// <param name="NeededFor">The first locked word that waits for this kanji; null for a kanji that comes from a deck.</param>
    private sealed record KanjiCandidate(string Character, string? DeckName, int? NextDeckId, string? ComponentOf, string? NeededFor = null);

    /// <summary>The kanji the gate adds, in the order to teach them, at most <paramref name="limit"/> of them.</summary>
    private delegate Task<List<(string Character, string? NeededFor)>> GateKanjiSource(int limit);

    private sealed record KanjiBatchSelection(List<FsrsCard> DueCards, List<KanjiCandidate> NewCards, int TotalDue, FsrsScheduler Scheduler);

    /// <summary>New kanji are candidates from the active isolated-card kanji decks, made into cards by their first review.</summary>
    private async Task<KanjiBatchSelection> SelectKanjiBatch(string userId, UserFsrsSettings? userSettingsRow, StudySettingsDto settings,
                                                             List<UserStudyDeck> studyDecks, StudyBudget budget, DateTime now, DateTime todayStart,
                                                             DateTime dueCutoff, DateTime learnAheadCutoff, int? mistakeDays, DateTimeOffset? reviewedBefore,
                                                             GateKanjiSource? gateKanji)
    {
        var scheduler = FsrsSettingsHelper.CreateScheduler(userSettingsRow, await FsrsSettingsHelper.LoadParameterBlockAsync(userContext, userId, CardType.Kanji),
                                                           enableFuzzing: false);
        var (totalDue, dueCards) = await SelectReviews(userId, CardType.Kanji, settings, budget.ReviewBudget, mistakeDays, reviewedBefore, now,
                                                       todayStart, dueCutoff, learnAheadCutoff, studyDecks.Where(sd => sd.IsActive).ToList());
        var newCards = await GatherKanjiCandidates(userId, studyDecks, settings.NewCardGathering, budget.NewCardBudget,
                                                   userSettingsRow?.KanjiNewCardCursorStudyDeckId, gateKanji);
        return new KanjiBatchSelection(dueCards, newCards, totalDue, scheduler);
    }

    /// <summary>Gate kanji come first, since they are what releases locked words. Then top deck fills from the first kanji deck by sort order, and the rotating settings alternate kanji decks from the stored kanji cursor, which a candidate's first review moves to the deck after its own, since kanji have no occurrences to rank one merged lane by.</summary>
    private async Task<List<KanjiCandidate>> GatherKanjiCandidates(string userId, List<UserStudyDeck> studyDecks,
                                                                   StudyNewCardGathering gathering, int budget, int? cursorDeckId,
                                                                   GateKanjiSource? gateKanji)
    {
        if (budget <= 0)
            return [];

        var gathered = gateKanji == null
            ? []
            : (await gateKanji(budget)).Take(budget).Select(k => new KanjiCandidate(k.Character, null, null, null, k.NeededFor)).ToList();
        var left = budget - gathered.Count;
        if (left <= 0)
            return gathered;

        var taken = gathered.Select(k => k.Character).ToHashSet(StringComparer.Ordinal);
        var topDeck = gathering == StudyNewCardGathering.TopDeck;
        var lanes = await ResolveKanjiLanes(userId, studyDecks, topDeck ? budget : null);

        if (topDeck || lanes.Count <= 1)
        {
            gathered.AddRange(lanes.SelectMany(l => l.Candidates.Kanji.Select(character => (Character: character, Lane: l)))
                                   .Where(c => taken.Add(c.Character))
                                   .Take(left)
                                   .Select(c => new KanjiCandidate(c.Character, c.Lane.Deck.Name, null,
                                                                   c.Lane.Candidates.ComponentOf.GetValueOrDefault(c.Character))));
            return gathered;
        }

        var cardLanes = lanes.Select(l => new NewCardLane<string>(l.Deck.UserStudyDeckId, l.Deck.SortOrder, l.Candidates.Kanji)).ToList();
        var start = ResolveCursorLane(cardLanes, cursorDeckId, studyDecks);
        gathered.AddRange(InterleaveLanes(cardLanes, start, taken, k => k, left)
                              .Select(c => new KanjiCandidate(c.Item, lanes[c.Lane].Deck.Name, lanes[(c.Lane + 1) % lanes.Count].Deck.UserStudyDeckId,
                                                              lanes[c.Lane].Candidates.ComponentOf.GetValueOrDefault(c.Item))));
        return gathered;
    }

    /// <summary>Counts in no particular order: the gate's kanji, then the kanji decks up to the budget.</summary>
    private async Task<int> CountKanjiCandidates(string userId, List<UserStudyDeck> studyDecks, int budget, GateOverview? gate)
    {
        GateKanjiSource? gateKanji = gate == null
            ? null
            : limit => Task.FromResult(gate.MissingKanji.Take(limit).Select(c => (c, (string?)null)).ToList());
        return (await GatherKanjiCandidates(userId, studyDecks, StudyNewCardGathering.TopDeck, budget, null, gateKanji)).Count;
    }

    /// <param name="stopAt">Stops resolving decks once this many kanji are gathered, repeats included; null resolves every deck.</param>
    private async Task<List<(UserStudyDeck Deck, KanjiCandidates Candidates)>> ResolveKanjiLanes(string userId, List<UserStudyDeck> studyDecks, int? stopAt)
    {
        var decks = studyDecks.Where(sd => sd.IsActive && sd.DeckType == StudyDeckType.KanjiDynamic).OrderBy(sd => sd.SortOrder).ToList();
        if (decks.Count == 0)
            return [];

        var tracked = await TrackedKanji(userId);
        var specs = await kanjiDeckResolver.SpecsOf(decks);
        var lanes = new List<(UserStudyDeck Deck, KanjiCandidates Candidates)>();
        var gathered = 0;
        foreach (var deck in decks)
        {
            var candidates = await kanjiDeckResolver.ResolveKanjiCandidates(specs[deck.UserStudyDeckId], tracked);
            if (candidates.Kanji.Count == 0) continue;

            lanes.Add((deck, candidates));
            gathered += candidates.Kanji.Count;
            if (gathered >= stopAt) break;
        }

        return lanes;
    }

    /// <summary>Keyed by character: a new kanji has no card yet, and a batch never holds one kanji twice.</summary>
    private async Task<Dictionary<string, StudyKanjiCardDto>> BuildKanjiStudyCards(string userId, KanjiBatchSelection kanji, HashSet<string> served,
                                                                                    StudySettingsDto settings, DateTime now)
    {
        var due = kanji.DueCards.Where(c => served.Contains(c.KanjiCharacter!)).ToList();
        var fresh = kanji.NewCards.Where(c => served.Contains(c.Character)).ToList();
        var content = await kanjiCardContent.GetContent(due.Select(c => c.KanjiCharacter!).Concat(fresh.Select(c => c.Character)).ToList(),
                                                       KanjiCardContentService.SectionsFor(settings.KanjiCardLayout));
        KanjiCardContentDto ContentOf(string character) => content.GetValueOrDefault(character) ?? new KanjiCardContentDto { Character = character };

        var cardNotes = served.Count == 0
            ? new Dictionary<string, string?>()
            : await userContext.UserKanjiNotes
                               .AsNoTracking()
                               .Where(n => n.UserId == userId && n.CardNote != null && served.Contains(n.KanjiCharacter))
                               .Select(n => new { n.KanjiCharacter, n.CardNote })
                               .ToDictionaryAsync(n => n.KanjiCharacter, n => n.CardNote);

        var cards = new Dictionary<string, StudyKanjiCardDto>(StringComparer.Ordinal);
        foreach (var c in due)
        {
            cards[c.KanjiCharacter!] = new StudyKanjiCardDto
                                       {
                                           CardId = c.CardId,
                                           Character = c.KanjiCharacter!,
                                           State = (int)c.State,
                                           Due = c.Due,
                                           LastReview = c.LastReview,
                                           Lapses = c.Lapses,
                                           IsLeech = LeechHelper.IsLeech(c.Lapses, kanji.Scheduler.GetStabilityDays(c), settings.LeechThreshold),
                                           Kanji = ContentOf(c.KanjiCharacter!),
                                           CardNote = cardNotes.GetValueOrDefault(c.KanjiCharacter!),
                                           IntervalPreview = IntervalPreviewDto.From(kanji.Scheduler.PreviewOutcomes(c, now))
                                       };
        }

        foreach (var c in fresh)
        {
            cards[c.Character] = new StudyKanjiCardDto
                                 {
                                     Character = c.Character,
                                     State = (int)FsrsState.New,
                                     IsNewCard = true,
                                     Kanji = ContentOf(c.Character),
                                     CardNote = cardNotes.GetValueOrDefault(c.Character),
                                     SourceDeckName = c.DeckName,
                                     ComponentOf = c.ComponentOf,
                                     NeededFor = c.NeededFor,
                                     IntervalPreview = IntervalPreviewDto.From(kanji.Scheduler.PreviewOutcomes(FsrsCard.ForKanji(userId, c.Character), now))
                                 };
        }

        return cards;
    }

    private async Task<(int Total, int Unseen, int Learning, int Review, int Mastered, int Blacklisted, int Suspended, int Due, int Young, int Mature, bool WasTruncated)>
        ComputeKanjiDeckStats(UserStudyDeck deck, KanjiDeckOverview overview, SrsDueWindow dueCutoff)
    {
        var spec = overview.Specs[deck.UserStudyDeckId];
        var kanji = await kanjiDeckResolver.GetDeckKanji(spec);
        var total = kanji.Count;
        var inDeck = kanji.ToHashSet(StringComparer.Ordinal);
        var stats = CountCardStats(overview.Cards.Where(c => inDeck.Contains(c.Character)).Select(c => (c.State, c.Due, c.LastReview)), dueCutoff);

        var components = 0;
        if (spec.IncludeComponents)
        {
            components = (await kanjiDeckResolver.ResolveKanjiCandidates(spec, overview.Tracked)).ComponentOf.Count;
            overview.ComponentCounts[deck.UserStudyDeckId] = components;
        }

        return (total, Math.Max(0, total - stats.Tracked) + components, stats.Learning, stats.Review, stats.Mastered, stats.Blacklisted, stats.Suspended,
                stats.Due, stats.Young, stats.Mature, false);
    }

    /// <param name="ComponentCounts">By study deck id, filled as each deck's stats are computed.</param>
    private sealed record KanjiDeckOverview(Dictionary<int, KanjiDeckSpec> Specs,
                                            List<(string Character, FsrsState State, DateTime Due, DateTime? LastReview)> Cards,
                                            IReadOnlySet<string> Tracked,
                                            Dictionary<int, int> ComponentCounts);

    private async Task<KanjiDeckOverview> LoadKanjiDeckOverview(string userId, List<UserStudyDeck> studyDecks)
    {
        var kanjiDecks = studyDecks.Where(sd => sd.DeckType == StudyDeckType.KanjiDynamic).ToList();
        var cards = kanjiDecks.Count > 0
            ? (await userContext.KanjiCards.AsNoTracking()
                                .Where(c => c.UserId == userId)
                                .Select(c => new { Character = c.KanjiCharacter!, c.State, c.Due, c.LastReview })
                                .ToListAsync())
              .Select(c => (c.Character, c.State, c.Due, c.LastReview))
              .ToList()
            : [];
        return new KanjiDeckOverview(await kanjiDeckResolver.SpecsOf(kanjiDecks), cards,
                                     cards.Select(c => c.Character).ToHashSet(StringComparer.Ordinal), []);
    }

    /// <summary>The kanji settings of a create or update request; a null field keeps the deck's value.</summary>
    private sealed record KanjiDeckChange(KanjiDeckOrder? Order, KanjiDeckSource? Source, short? RangeFrom, short? RangeTo,
                                          bool? IncludeRare, bool? IncludeComponents, int? MinOccurrences, List<int>? SourceDeckIds)
    {
        public static KanjiDeckChange Of(AddStudyDeckRequest r)
            => new(r.KanjiOrder, r.KanjiSource, r.KanjiRangeFrom, r.KanjiRangeTo, r.KanjiIncludeRare, r.KanjiIncludeComponents, r.MinOccurrences,
                   r.KanjiSourceDeckIds);

        public static KanjiDeckChange Of(UpdateStudyDeckRequest r)
            => new(r.KanjiOrder, r.KanjiSource, r.KanjiRangeFrom, r.KanjiRangeTo, r.KanjiIncludeRare, r.KanjiIncludeComponents, r.MinOccurrences,
                   r.KanjiSourceDeckIds);
    }

    /// <summary>A changed source without an order takes that source's default order; list rows and media decks stay when the source changes, so switching back loses nothing.</summary>
    private static void ApplyKanjiDeckChange(UserStudyDeck deck, KanjiDeckChange change)
    {
        var sourceChanged = change.Source is { } source && source != deck.KanjiSource;
        deck.KanjiSource = change.Source ?? deck.KanjiSource;
        deck.KanjiOrder = change.Order ?? (sourceChanged ? KanjiDeckResolver.DefaultOrder(deck.KanjiSource!.Value) : deck.KanjiOrder);
        deck.KanjiIncludeRare = change.IncludeRare ?? deck.KanjiIncludeRare;
        deck.KanjiIncludeComponents = change.IncludeComponents ?? deck.KanjiIncludeComponents;
        deck.MinOccurrences = change.MinOccurrences ?? deck.MinOccurrences;

        var ranged = deck.KanjiSource is { } current && KanjiDeckResolver.IsRanged(current);
        deck.KanjiRangeFrom = ranged ? change.RangeFrom ?? deck.KanjiRangeFrom : null;
        deck.KanjiRangeTo = ranged ? change.RangeTo ?? deck.KanjiRangeTo : null;

        if (change.SourceDeckIds != null && deck.KanjiSource == KanjiDeckSource.Media)
            deck.KanjiSourceDeckIds = StudyDeckGroupFilter.Serialize(change.SourceDeckIds);
    }

    private static List<int> KanjiSourceDeckIds(UserStudyDeck deck) => StudyDeckGroupFilter.ParseIds(deck.KanjiSourceDeckIds) ?? [];

    private async Task<IResult> PreviewKanjiDeckCount(string userId, AddStudyDeckRequest request)
    {
        var deck = CreateStudyDeck(userId, request, 0);
        var error = await ValidateKanjiDeck(deck);
        if (error != null) return error;

        var spec = KanjiDeckSpec.Of(deck, KanjiSourceDeckIds(deck), []);
        var candidates = await kanjiDeckResolver.ResolveKanjiCandidates(spec, await TrackedKanji(userId));
        return Results.Ok(new
                          {
                              total = (await kanjiDeckResolver.GetDeckKanji(spec)).Count,
                              unlearned = candidates.Kanji.Count,
                              components = candidates.ComponentOf.Count
                          });
    }

    /// <summary>Ranges follow the kanji practice page's group selector for every scale it offers.</summary>
    private async Task<IResult?> ValidateKanjiDeck(UserStudyDeck deck)
    {
        if (deck.KanjiSource is not { } source || !Enum.IsDefined(source))
            return Results.BadRequest("KanjiSource is required for kanji decks.");
        if (deck.KanjiOrder is { } order)
        {
            if (!Enum.IsDefined(order))
                return Results.BadRequest("Invalid kanji order.");
            if (order == KanjiDeckOrder.ListOrder && source != KanjiDeckSource.List)
                return Results.BadRequest("List order only applies to kanji list decks.");
            if (order == KanjiDeckOrder.Occurrences && source != KanjiDeckSource.Media)
                return Results.BadRequest("Occurrence order only applies to kanji decks drawn from media.");
            if (order == KanjiDeckOrder.Curriculum && KanjiDeckResolver.ScaleOf(source) == null)
                return Results.BadRequest("Curriculum order only applies to kanji decks drawn from a kanji scale.");
        }

        switch (source)
        {
            case var ranged when KanjiDeckResolver.IsRanged(ranged):
            {
                var values = KanjiDeckResolver.GroupValues(ranged);
                if (deck.KanjiRangeFrom is not { } from || !values.Contains(from) || deck.KanjiRangeTo is { } to && !values.Contains(to))
                    return Results.BadRequest($"KanjiRangeFrom is required for this source, and both bounds must be between {values.Min()} and {values.Max()}.");
                break;
            }

            case KanjiDeckSource.Media:
            {
                var ids = KanjiSourceDeckIds(deck);
                if (ids.Count == 0)
                    return Results.BadRequest("KanjiSourceDeckIds is required for the media source.");
                if (ids.Count > 1)
                    return Results.BadRequest("A kanji deck draws from one media deck.");
                if (deck.MinOccurrences is < 1)
                    return Results.BadRequest("MinOccurrences must be at least 1.");

                if (await context.Decks.CountAsync(d => ids.Contains(d.DeckId)) != ids.Count)
                    return Results.NotFound("Deck not found.");
                break;
            }
        }

        return null;
    }

    private async Task<IReadOnlySet<string>> TrackedKanji(string userId)
        => await HttpContext.RequestServices.GetRequiredService<IKanjiKnowledgeService>().GetTrackedKanji(userId);

    /// <summary>What a request that names no mode covers.</summary>
    private static StudySessionMode DefaultSessionMode(StudySettingsDto settings)
        => settings.KanjiStudyEnabled == true ? StudySessionMode.Interleaved : StudySessionMode.Words;

    /// <summary>Null when the mode covers both card types.</summary>
    private static CardType? SessionCardType(StudySessionMode mode) => mode switch
    {
        StudySessionMode.Words => CardType.Word,
        StudySessionMode.Kanji => CardType.Kanji,
        _ => null
    };

    /// <summary>Changes stored settings in place without the full PUT's validation; the caller saves.</summary>
    private async Task EditStoredSettings(string userId, Action<StudySettingsDto> edit)
    {
        var fsrsSettings = (UserFsrsSettings)(await FsrsSettingsHelper.FindParameterBlockAsync(userContext, userId, CardType.Word)
                                              ?? FsrsSettingsHelper.AddParameterBlock(userContext, userId, CardType.Word));
        var stored = DeserializeStoredSettings(fsrsSettings.SettingsJson) ?? new StudySettingsDto();
        edit(stored);
        fsrsSettings.SettingsJson = JsonSerializer.Serialize(stored);
    }

    private static DueSummaryDto CombineDueSummaries(DueSummaryDto words, DueSummaryDto kanji)
    {
        var reviewsDue = words.ReviewsDue + kanji.ReviewsDue;
        return new DueSummaryDto
               {
                   ReviewsDue = reviewsDue,
                   NewCardsAvailable = words.NewCardsAvailable + kanji.NewCardsAvailable,
                   ReviewsToday = words.ReviewsToday + kanji.ReviewsToday,
                   NewCardsToday = words.NewCardsToday + kanji.NewCardsToday,
                   ReviewBudgetLeft = words.ReviewBudgetLeft + kanji.ReviewBudgetLeft,
                   LockedWords = words.LockedWords,
                   LockedBehindKanji = words.LockedBehindKanji,
                   ComponentLockedWords = words.ComponentLockedWords,
                   LockedBehindWords = words.LockedBehindWords,
                   GateKanji = kanji.GateKanji,
                   NextReviewAt = reviewsDue > 0
                       ? null
                       : new[] { words.NextReviewAt, kanji.NextReviewAt }.Where(d => d != null).Min(),
                   Words = words,
                   Kanji = kanji,
               };
    }

    [HttpGet("kanji/{character}/draw-sentences")]
    [EnableRateLimiting("fixed")]
    [SwaggerOperation(Summary = "Get sentences for drawing a kanji",
                      Description = "Returns up to five sentences, each with the position of the word, its reading in kana as inflected there and the word it asks for. The caller's saved sentences whose marked word holds the kanji come first. The others are short sentences that use the given form, or the kanji's example word when no form is given, study decks first unless the sentence origin setting is Random. A sentence is left out when the kanji appears outside the word. Pass the ids already shown in 'exclude' (comma separated) to get others.")]
    [ProducesResponseType(typeof(List<KanjiCardSentenceDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IResult> GetDrawSentences(string character, [FromServices] IKanjiWritingWordService writingWords,
                                                [FromQuery] int? wordId = null, [FromQuery] byte readingIndex = 0,
                                                [FromQuery] string exclude = "")
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!KanjiCharacters.IsSingle(character))
            return Results.BadRequest(new { message = KanjiCharacters.SingleRequiredError });

        var excluded = IdListParser.ParseCapped(exclude, NumberStyles.AllowLeadingSign, MaxExcludedDrawSentences);
        if (excluded == null)
            return Results.BadRequest(new { message = $"Exclude takes up to {MaxExcludedDrawSentences} sentence ids." });

        (int WordId, byte ReadingIndex)? form = wordId is { } askedWordId
            ? (askedWordId, readingIndex)
            : (await writingWords.GetExampleWords([character])).GetValueOrDefault(character) is { } example
                ? (example.WordId, example.ReadingIndex)
                : null;
        var preferredDeckIds = form == null || (await LoadStudySettings(userId)).ExampleSentenceSource == ExampleSentenceSource.Random
            ? []
            : await ActiveStudyDeckSentenceSources(userId);

        return Results.Ok(await writingWords.GetCardSentences(userId, character, form, preferredDeckIds, excluded));
    }
}

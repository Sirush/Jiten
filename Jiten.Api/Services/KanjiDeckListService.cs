using System.Collections.Frozen;
using Jiten.Api.Enums;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services;

/// <summary>SortBy is frequency, occurrences, jlpt, grade or kanken (level 10 first), anything else deck order; Status and Jlpt are comma-separated, JLPT 5 = N5.</summary>
public sealed record KanjiDeckListQuery(int Offset, int Limit, string? Search, string SortBy, SortOrder SortOrder, string? Status, string? Jlpt,
                                        KanjiJouyouFilter? Jouyou);

/// <summary>Occurrences is null for every source but media; State is null without a card; ComponentOf is the deck kanji a component was added for.</summary>
public sealed record KanjiDeckListItem(string Character, IReadOnlyList<string> Meanings, short? Grade, short? JlptLevel,
                                       int? FrequencyRank, long? Occurrences, string Status, int? State, string? ComponentOf = null);

/// <summary>Total counts the kanji matching the search and filters, DeckTotal the whole deck.</summary>
public sealed record KanjiDeckListPage(int Total, int DeckTotal, int Offset, List<KanjiDeckListItem> Kanji);

public interface IKanjiDeckListService
{
    /// <summary>A page of the spec's kanji; without a user every kanji has the new status and only kanji, meanings and readings are searched.</summary>
    Task<KanjiDeckListPage> GetPage(KanjiDeckSpec spec, string? userId, KanjiDeckListQuery query);
}

public class KanjiDeckListService(UserDbContext userContext, IKanjiDeckResolver kanjiDeckResolver, IKanjiKnowledgeService kanjiKnowledge)
    : IKanjiDeckListService
{
    private const int MaxPageSize = 1000;

    private const string NewStatus = "new";

    public async Task<KanjiDeckListPage> GetPage(KanjiDeckSpec spec, string? userId, KanjiDeckListQuery query)
    {
        var offset = Math.Max(0, query.Offset);
        var limit = Math.Clamp(query.Limit, 1, MaxPageSize);
        IReadOnlySet<string> tracked = spec.IncludeComponents && userId != null ? await kanjiKnowledge.GetTrackedKanji(userId) : FrozenSet<string>.Empty;
        var listed = await kanjiDeckResolver.ResolveKanjiList(spec, tracked);
        var deckKanji = listed.Kanji;
        var occurrences = await kanjiDeckResolver.GetOccurrences(spec);
        var details = await kanjiDeckResolver.Describe(deckKanji);

        var wantedStatuses = (query.Status ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        var cardStates = wantedStatuses.Count > 0 ? await CardStates(userId, null) : [];

        var position = new Dictionary<string, int>(deckKanji.Count, StringComparer.Ordinal);
        foreach (var character in deckKanji)
            position[character] = position.Count + 1;

        IEnumerable<string> matching = deckKanji;
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var typed = KanjiCharacters.In(query.Search).ToHashSet(StringComparer.Ordinal);
            matching = typed.Count > 0
                ? deckKanji.Where(typed.Contains)
                : await kanjiDeckResolver.MatchText(deckKanji, query.Search.Trim(), userId);
        }

        if (wantedStatuses.Count > 0)
            matching = matching.Where(c => wantedStatuses.Contains(cardStates.TryGetValue(c, out var card) ? card.Status : NewStatus));

        var wantedLevels = ParseIntList(query.Jlpt).ToHashSet();
        if (wantedLevels.Count > 0)
            matching = matching.Where(c => details.GetValueOrDefault(c)?.JlptLevel is { } level && wantedLevels.Contains(level));

        if (query.Jouyou is { } jouyou)
        {
            var wantJouyou = jouyou == KanjiJouyouFilter.Only;
            matching = matching.Where(c => (details.GetValueOrDefault(c)?.IsJouyou ?? false) == wantJouyou);
        }

        Func<string, long?>? sortKey = query.SortBy switch
        {
            "frequency" => c => details.GetValueOrDefault(c)?.FrequencyRank,
            "occurrences" when occurrences != null => c => occurrences.TryGetValue(c, out var count) ? count : null,
            "jlpt" => c => details.GetValueOrDefault(c)?.JlptLevel is { } level ? -level : null,
            "grade" => c => details.GetValueOrDefault(c)?.Grade,
            "kanken" when KanjiScaleGroups.GroupIndexes(KanjiScaleGroups.Kanken) is var kanken => c => kanken.TryGetValue(c, out var group) ? group : null,
            _ => null
        };

        var descending = query.SortOrder == SortOrder.Descending;
        List<string> sorted;
        if (sortKey == null)
        {
            sorted = matching.ToList();
            if (descending) sorted.Reverse();
        }
        else
        {
            var keyed = matching.Select(c => (Character: c, Key: sortKey(c))).ToList();
            var ranked = keyed.Where(k => k.Key != null);
            sorted = (descending ? ranked.OrderByDescending(k => k.Key) : ranked.OrderBy(k => k.Key))
                     .ThenBy(k => position[k.Character])
                     .Concat(keyed.Where(k => k.Key == null))
                     .Select(k => k.Character)
                     .ToList();
        }

        var pageCharacters = sorted.Skip(offset).Take(limit).ToList();
        if (wantedStatuses.Count == 0)
            cardStates = await CardStates(userId, pageCharacters);

        var kanji = pageCharacters.Select(c =>
        {
            var detail = details.GetValueOrDefault(c);
            var hasCard = cardStates.TryGetValue(c, out var card);
            return new KanjiDeckListItem(c, detail?.RowMeanings ?? [], detail?.Grade, detail?.JlptLevel, detail?.FrequencyRank,
                                         occurrences != null && occurrences.TryGetValue(c, out var count) ? count : null,
                                         hasCard ? card.Status : NewStatus, hasCard ? (int)card.State : null,
                                         listed.ComponentOf.GetValueOrDefault(c));
        }).ToList();
        return new KanjiDeckListPage(sorted.Count, deckKanji.Count, offset, kanji);
    }

    /// <summary>The user's kanji cards, limited to <paramref name="characters"/> when given.</summary>
    private async Task<Dictionary<string, (FsrsState State, string Status)>> CardStates(string? userId, IReadOnlyCollection<string>? characters)
    {
        if (userId == null || characters is { Count: 0 }) return [];

        var cards = userContext.KanjiCards.AsNoTracking().Where(c => c.UserId == userId);
        if (characters != null)
            cards = cards.Where(c => characters.Contains(c.KanjiCharacter!));
        return await cards.Select(c => new { Character = c.KanjiCharacter!, c.State, c.Due, c.LastReview })
                          .ToDictionaryAsync(c => c.Character, c => (c.State, StatusOf(c.State, c.Due, c.LastReview)));
    }

    private static string StatusOf(FsrsState state, DateTime due, DateTime? lastReview) => state switch
    {
        FsrsState.Learning or FsrsState.Relearning => "learning",
        FsrsState.Review => KnownWordRules.IsMatureInterval(due, lastReview) ? "mature" : "young",
        FsrsState.Mastered => "mastered",
        FsrsState.Suspended => "suspended",
        FsrsState.Blacklisted => "blacklisted",
        _ => NewStatus
    };

    private static IEnumerable<int> ParseIntList(string? value)
        => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(part => int.TryParse(part, out var number) ? number : (int?)null)
                        .OfType<int>();
}

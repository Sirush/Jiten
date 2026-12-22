using System.Collections.Frozen;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Api.Dtos;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services;

public interface IKanjiKnowledgeService
{
    /// <summary>Kanji whose own kanji card is in review or mastered; the kanji grid score never counts.</summary>
    Task<FrozenSet<string>> GetKnownKanji(string userId);

    /// <summary>Kanji whose own kanji card is learned by the rule the words-known count uses, so a reviewed card still in learning or suspended counts.</summary>
    Task<FrozenSet<string>> GetLearnedKanji(string userId);

    /// <summary>Every kanji the user has a kanji card for, in any state.</summary>
    Task<FrozenSet<string>> GetTrackedKanji(string userId);

    /// <summary>Kanji that no longer lock words at this gate tier. A mastered, blacklisted or suspended kanji card passes at every tier: the user took the kanji out of study.</summary>
    Task<FrozenSet<string>> GetGatePassedKanji(string userId, KanjiGate gate);

    Task<FrozenDictionary<string, (int WordId, byte ReadingIndex)>> GetAnchorWordsByKanji();

    /// <summary>Drops what the user's kanji cards decide, after any kanji card change.</summary>
    void Invalidate(string userId);

    void InvalidateAnchorWords();
}

public class KanjiKnowledgeService(
    IDbContextFactory<JitenDbContext> contextFactory,
    IDbContextFactory<UserDbContext> userContextFactory,
    IMemoryCache memoryCache) : IKanjiKnowledgeService
{
    /// <summary>The kanji card states that make the kanji known.</summary>
    private static bool CountsAsKnown(FsrsState state) => state is FsrsState.Review or FsrsState.Mastered;

    private const string AnchorWordsCacheKey = "kanji-knowledge:anchors";
    private static readonly TimeSpan UserLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AnchorWordsLifetime = TimeSpan.FromHours(6);

    private static string CardsCacheKey(string userId) => $"kanji-knowledge:cards:{userId}";

    private sealed record Part<T>(T Value, DateTimeOffset Expires);

    private sealed record KanjiCardKnowledge(FrozenSet<string> Tracked, FrozenSet<string> Known, FrozenSet<string> Learned, FrozenSet<string> PassedYoung,
                                             FrozenSet<string> PassedMature);

    private static bool OutOfStudy(FsrsState state) => state is FsrsState.Mastered or FsrsState.Blacklisted or FsrsState.Suspended;

    public async Task<FrozenSet<string>> GetKnownKanji(string userId) => (await GetKanjiCardKnowledge(userId)).Value.Known;

    public async Task<FrozenSet<string>> GetLearnedKanji(string userId) => (await GetKanjiCardKnowledge(userId)).Value.Learned;

    public async Task<FrozenSet<string>> GetTrackedKanji(string userId) => (await GetKanjiCardKnowledge(userId)).Value.Tracked;

    public async Task<FrozenSet<string>> GetGatePassedKanji(string userId, KanjiGate gate)
    {
        var cards = (await GetKanjiCardKnowledge(userId)).Value;
        return gate switch
        {
            KanjiGate.Young => cards.PassedYoung,
            KanjiGate.Mature => cards.PassedMature,
            _ => throw new ArgumentOutOfRangeException(nameof(gate), gate, "The gate is off.")
        };
    }

    public void Invalidate(string userId) => memoryCache.Remove(CardsCacheKey(userId));

    public void InvalidateAnchorWords() => memoryCache.Remove(AnchorWordsCacheKey);

    private async Task<Part<KanjiCardKnowledge>> GetKanjiCardKnowledge(string userId)
    {
        if (memoryCache.TryGetValue(CardsCacheKey(userId), out Part<KanjiCardKnowledge>? cached) && cached != null)
            return cached;

        await using var userContext = await userContextFactory.CreateDbContextAsync();
        var cards = await userContext.KanjiCards.AsNoTracking()
                                     .Where(c => c.UserId == userId)
                                     .Select(c => new { Character = c.KanjiCharacter!, c.State, c.Due, c.LastReview })
                                     .ToListAsync();

        var part = new Part<KanjiCardKnowledge>(new KanjiCardKnowledge(cards.Select(c => c.Character).ToFrozenSet(StringComparer.Ordinal),
                                                                       cards.Where(c => CountsAsKnown(c.State)).Select(c => c.Character).ToFrozenSet(StringComparer.Ordinal),
                                                                       cards.Where(c => KnownWordRules.IsLearned(KnownWordRules.CardTier(c.State, c.Due, c.LastReview)))
                                                                            .Select(c => c.Character).ToFrozenSet(StringComparer.Ordinal),
                                                                       cards.Where(c => OutOfStudy(c.State) || c.State == FsrsState.Review)
                                                                            .Select(c => c.Character).ToFrozenSet(StringComparer.Ordinal),
                                                                       cards.Where(c => OutOfStudy(c.State)
                                                                                        || c.State == FsrsState.Review
                                                                                        && KnownWordRules.IsMatureInterval(c.Due, c.LastReview))
                                                                            .Select(c => c.Character).ToFrozenSet(StringComparer.Ordinal)),
                                                DateTimeOffset.UtcNow + UserLifetime);
        memoryCache.Set(CardsCacheKey(userId), part, part.Expires);
        return part;
    }

    public async Task<FrozenDictionary<string, (int WordId, byte ReadingIndex)>> GetAnchorWordsByKanji()
    {
        if (memoryCache.TryGetValue(AnchorWordsCacheKey, out FrozenDictionary<string, (int WordId, byte ReadingIndex)>? cached) && cached != null)
            return cached;

        await using var context = await contextFactory.CreateDbContextAsync();
        var rows = await context.KanjiAnchorWords.AsNoTracking()
                                .Select(a => new { a.KanjiCharacter, a.WordId, a.ReadingIndex })
                                .ToListAsync();

        var byKanji = rows.ToFrozenDictionary(a => a.KanjiCharacter, a => (a.WordId, a.ReadingIndex));
        memoryCache.Set(AnchorWordsCacheKey, byKanji, AnchorWordsLifetime);
        return byKanji;
    }
}

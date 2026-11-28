using System.Collections.Frozen;
using System.Globalization;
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
    /// <summary>Kanji the user knows: known vocabulary already carries the kanji, or its own kanji card is in review or mastered.</summary>
    Task<FrozenSet<string>> GetKnownKanji(string userId);

    /// <summary>Every kanji the user has a kanji card for, in any state.</summary>
    Task<FrozenSet<string>> GetTrackedKanji(string userId);

    /// <summary>Kanji that no longer lock words at this gate tier. A mastered, blacklisted or suspended kanji card passes at every tier: the user took the kanji out of study.</summary>
    Task<FrozenSet<string>> GetGatePassedKanji(string userId, KanjiGate gate);

    Task<FrozenDictionary<string, (int WordId, byte ReadingIndex)>> GetAnchorWordsByKanji();

    /// <summary>Drops what the user's kanji cards decide, after any kanji card change; the grid part keeps its own lifetime.</summary>
    void Invalidate(string userId);

    /// <summary>Drops the grid part too, after the kanji grid is recomputed.</summary>
    void InvalidateAll(string userId);

    void InvalidateAnchorWords();
}

public class KanjiKnowledgeService(
    IDbContextFactory<JitenDbContext> contextFactory,
    IDbContextFactory<UserDbContext> userContextFactory,
    IMemoryCache memoryCache,
    IConfiguration configuration) : IKanjiKnowledgeService
{
    /// <summary>Kept well under the grid's own 0.9 "mastered" line, yet high enough that a single known word never counts.</summary>
    public const double DefaultKnownGridScore = 0.5;

    /// <summary>The kanji card states that make the kanji known.</summary>
    private static bool CountsAsKnown(FsrsState state) => state is FsrsState.Review or FsrsState.Mastered;

    public static double KnownGridScore(IConfiguration configuration)
        => double.Parse(configuration["KanjiStudy:KnownGridScore"] ?? DefaultKnownGridScore.ToString(CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture);

    private const string AnchorWordsCacheKey = "kanji-knowledge:anchors";
    private static readonly TimeSpan UserLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AnchorWordsLifetime = TimeSpan.FromHours(6);

    private static string KnownCacheKey(string userId) => $"kanji-knowledge:user:{userId}";
    private static string VocabularyCacheKey(string userId) => $"kanji-knowledge:vocabulary:{userId}";
    private static string CardsCacheKey(string userId) => $"kanji-knowledge:cards:{userId}";

    private sealed record Part<T>(T Value, DateTimeOffset Expires);

    private sealed record KanjiCardKnowledge(FrozenSet<string> Tracked, FrozenSet<string> Known, FrozenSet<string> PassedYoung,
                                             FrozenSet<string> PassedMature);

    private static bool OutOfStudy(FsrsState state) => state is FsrsState.Mastered or FsrsState.Blacklisted or FsrsState.Suspended;

    public async Task<FrozenSet<string>> GetKnownKanji(string userId)
    {
        if (memoryCache.TryGetValue(KnownCacheKey(userId), out FrozenSet<string>? cached) && cached != null)
            return cached;

        var vocabulary = await GetVocabularyKnowledge(userId);
        var cards = await GetKanjiCardKnowledge(userId);
        var result = vocabulary.Value.Union(cards.Value.Known).ToFrozenSet();
        memoryCache.Set(KnownCacheKey(userId), result, vocabulary.Expires < cards.Expires ? vocabulary.Expires : cards.Expires);
        return result;
    }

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

    public void Invalidate(string userId)
    {
        memoryCache.Remove(CardsCacheKey(userId));
        memoryCache.Remove(KnownCacheKey(userId));
    }

    public void InvalidateAll(string userId)
    {
        memoryCache.Remove(VocabularyCacheKey(userId));
        Invalidate(userId);
    }

    public void InvalidateAnchorWords() => memoryCache.Remove(AnchorWordsCacheKey);

    /// <summary>Kanji known through the grid score, which kanji card changes never move.</summary>
    private async Task<Part<FrozenSet<string>>> GetVocabularyKnowledge(string userId)
    {
        if (memoryCache.TryGetValue(VocabularyCacheKey(userId), out Part<FrozenSet<string>>? cached) && cached != null)
            return cached;

        var known = new HashSet<string>();
        await using var userContext = await userContextFactory.CreateDbContextAsync();

        var grid = await userContext.UserKanjiGrids.AsNoTracking().SingleOrDefaultAsync(g => g.UserId == userId);
        if (grid != null)
        {
            var threshold = KnownGridScore(configuration);
            foreach (var (character, entry) in grid.KanjiScores)
            {
                if (entry.Score >= threshold)
                    known.Add(character);
            }
        }

        var part = new Part<FrozenSet<string>>(known.ToFrozenSet(), DateTimeOffset.UtcNow + UserLifetime);
        memoryCache.Set(VocabularyCacheKey(userId), part, part.Expires);
        return part;
    }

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
                                                                       cards.Where(c => CountsAsKnown(c.State)).Select(c => c.Character).ToFrozenSet(),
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

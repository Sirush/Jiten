using System.Collections.Frozen;
using System.Globalization;
using Jiten.Core;
using Jiten.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jiten.Api.Services;

public interface IKanjiKnowledgeService
{
    /// <summary>Kanji the user knows: the anchor word is learned, or known vocabulary already carries the kanji.</summary>
    Task<FrozenSet<string>> GetKnownKanji(string userId);

    void Invalidate(string userId);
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

    private const string AnchorWordsCacheKey = "kanji-knowledge:anchors";
    private static readonly TimeSpan UserLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AnchorWordsLifetime = TimeSpan.FromHours(6);

    private static string UserCacheKey(string userId) => $"kanji-knowledge:user:{userId}";

    public async Task<FrozenSet<string>> GetKnownKanji(string userId)
    {
        if (memoryCache.TryGetValue(UserCacheKey(userId), out FrozenSet<string>? cached) && cached != null)
            return cached;

        var known = new HashSet<string>();
        await using var userContext = await userContextFactory.CreateDbContextAsync();

        var anchors = await GetAnchorWords();
        if (anchors.Count > 0)
        {
            var anchorWordIds = anchors.Keys.Select(k => k.WordId).Distinct().ToList();
            var cards = await userContext.FsrsCards.AsNoTracking()
                                         .Where(c => c.UserId == userId && anchorWordIds.Contains(c.WordId))
                                         .Select(c => new { c.WordId, c.ReadingIndex, c.State, c.Due, c.LastReview })
                                         .ToListAsync();

            foreach (var card in cards)
            {
                if (KnownWordRules.IsLearned(KnownWordRules.CardTier(card.State, card.Due, card.LastReview)) &&
                    anchors.TryGetValue((card.WordId, card.ReadingIndex), out var characters))
                    known.UnionWith(characters);
            }
        }

        var grid = await userContext.UserKanjiGrids.AsNoTracking().SingleOrDefaultAsync(g => g.UserId == userId);
        if (grid != null)
        {
            var threshold = double.Parse(configuration["KanjiStudy:KnownGridScore"] ??
                                         DefaultKnownGridScore.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            foreach (var (character, entry) in grid.KanjiScores)
            {
                if (entry.Score >= threshold)
                    known.Add(character);
            }
        }

        var result = known.ToFrozenSet();
        memoryCache.Set(UserCacheKey(userId), result, UserLifetime);
        return result;
    }

    public void Invalidate(string userId) => memoryCache.Remove(UserCacheKey(userId));

    public void InvalidateAnchorWords() => memoryCache.Remove(AnchorWordsCacheKey);

    private async Task<FrozenDictionary<(int WordId, byte ReadingIndex), string[]>> GetAnchorWords()
    {
        if (memoryCache.TryGetValue(AnchorWordsCacheKey, out FrozenDictionary<(int, byte), string[]>? cached) && cached != null)
            return cached;

        await using var context = await contextFactory.CreateDbContextAsync();
        var rows = await context.KanjiAnchorWords.AsNoTracking()
                                .Select(a => new { a.KanjiCharacter, a.WordId, a.ReadingIndex })
                                .ToListAsync();

        var anchors = rows.GroupBy(a => (a.WordId, a.ReadingIndex))
                          .ToFrozenDictionary(g => g.Key, g => g.Select(a => a.KanjiCharacter).ToArray());
        memoryCache.Set(AnchorWordsCacheKey, anchors, AnchorWordsLifetime);
        return anchors;
    }
}

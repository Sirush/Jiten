using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class KanjiKnowledgeTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<JitenDbContext>().KanjiAnchorWords.ExecuteDeleteAsync();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.FsrsCards.ExecuteDeleteAsync();
        await userDb.UserKanjiGrids.ExecuteDeleteAsync();
        var service = scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>();
        service.InvalidateAnchorWords();
        service.Invalidate(TestUsers.UserA);
        service.Invalidate(TestUsers.UserB);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<IReadOnlySet<string>> Known(string userId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().GetKnownKanji(userId);
    }

    private async Task SeedAnchors(params (string Kanji, int WordId, byte ReadingIndex)[] anchors)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        db.KanjiAnchorWords.AddRange(anchors.Select(a => new KanjiAnchorWord
                                                         { KanjiCharacter = a.Kanji, WordId = a.WordId, ReadingIndex = a.ReadingIndex }));
        await db.SaveChangesAsync();
    }

    private async Task SeedCard(string userId, int wordId, byte readingIndex, FsrsState state, int intervalDays = 3, bool reviewed = true)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var lastReview = DateTime.UtcNow.AddDays(-1);
        userDb.FsrsCards.Add(new FsrsCard(userId, wordId, readingIndex, state: state, stability: 5, difficulty: 5,
                                          due: lastReview.AddDays(intervalDays), lastReview: reviewed ? lastReview : null));
        await userDb.SaveChangesAsync();
    }

    private async Task SeedGrid(string userId, params (string Kanji, double Score)[] scores)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserKanjiGrids.Add(new UserKanjiGrid
                                  {
                                      UserId = userId,
                                      KanjiScores = scores.ToDictionary(s => s.Kanji, s => new KanjiScoreEntry { Score = s.Score, WordCount = 1 }),
                                      LastComputedAt = DateTimeOffset.UtcNow
                                  });
        await userDb.SaveChangesAsync();
    }

    [Fact]
    public async Task AnchorWordCountsOnceItsCardIsYoungOrBetter()
    {
        await SeedAnchors(("時", 100, 0), ("寺", 101, 0), ("食", 102, 1), ("日", 103, 0), ("休", 104, 0));
        await SeedCard(TestUsers.UserA, 100, 0, FsrsState.Review);
        await SeedCard(TestUsers.UserA, 101, 0, FsrsState.Learning, reviewed: false);
        await SeedCard(TestUsers.UserA, 102, 0, FsrsState.Review);
        await SeedCard(TestUsers.UserA, 103, 0, FsrsState.Mastered);
        await SeedCard(TestUsers.UserA, 104, 0, FsrsState.Blacklisted);

        (await Known(TestUsers.UserA)).Should().BeEquivalentTo(["時", "日"]);
        (await Known(TestUsers.UserB)).Should().BeEmpty();
    }

    [Fact]
    public async Task OneAnchorWordSharedByTwoKanjiMarksBoth()
    {
        await SeedAnchors(("挨", 200, 0), ("拶", 200, 0));
        await SeedCard(TestUsers.UserA, 200, 0, FsrsState.Review, intervalDays: 40);

        (await Known(TestUsers.UserA)).Should().BeEquivalentTo(["挨", "拶"]);
    }

    [Fact]
    public async Task GridScoreAtTheThresholdCountsWithoutAnAnchorCard()
    {
        await SeedGrid(TestUsers.UserA, ("語", KanjiKnowledgeService.DefaultKnownGridScore), ("漢", 0.49), ("字", 0.95));

        (await Known(TestUsers.UserA)).Should().BeEquivalentTo(["語", "字"]);
    }

    [Fact]
    public async Task ResultIsCachedUntilInvalidated()
    {
        await SeedAnchors(("時", 100, 0));
        (await Known(TestUsers.UserA)).Should().BeEmpty();

        await SeedCard(TestUsers.UserA, 100, 0, FsrsState.Review);
        (await Known(TestUsers.UserA)).Should().BeEmpty();

        using (var scope = factory.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().Invalidate(TestUsers.UserA);
        (await Known(TestUsers.UserA)).Should().BeEquivalentTo(["時"]);
    }
}

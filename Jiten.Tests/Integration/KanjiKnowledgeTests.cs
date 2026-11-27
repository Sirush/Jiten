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
        service.InvalidateAll(TestUsers.UserA);
        service.InvalidateAll(TestUsers.UserB);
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
    public async Task ALearnedAnchorWordAloneDoesNotMakeItsKanjiKnown()
    {
        await SeedAnchors(("時", 100, 0), ("寺", 101, 0), ("食", 102, 1), ("日", 103, 0), ("休", 104, 0));
        await SeedCard(TestUsers.UserA, 100, 0, FsrsState.Review);
        await SeedCard(TestUsers.UserA, 101, 0, FsrsState.Learning, reviewed: false);
        await SeedCard(TestUsers.UserA, 102, 0, FsrsState.Review);
        await SeedCard(TestUsers.UserA, 103, 0, FsrsState.Mastered);
        await SeedCard(TestUsers.UserA, 104, 0, FsrsState.Blacklisted);

        (await Known(TestUsers.UserA)).Should().BeEmpty("word cards count through the grid score only");
    }

    [Fact]
    public async Task GridScoreAtTheThresholdCounts()
    {
        await SeedGrid(TestUsers.UserA, ("語", KanjiKnowledgeService.DefaultKnownGridScore), ("漢", 0.49), ("字", 0.95));

        (await Known(TestUsers.UserA)).Should().BeEquivalentTo(["語", "字"]);
    }

    [Fact]
    public async Task ResultIsCachedUntilInvalidated()
    {
        (await Known(TestUsers.UserA)).Should().BeEmpty();

        await SeedGrid(TestUsers.UserA, ("時", 0.9));
        (await Known(TestUsers.UserA)).Should().BeEmpty();

        using (var scope = factory.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().InvalidateAll(TestUsers.UserA);
        (await Known(TestUsers.UserA)).Should().BeEquivalentTo(["時"]);
    }

    [Fact]
    public async Task Invalidate_RefreshesTheKanjiCards_AndKeepsTheVocabularyPartUntilInvalidateAll()
    {
        (await Known(TestUsers.UserA)).Should().BeEmpty();

        await SeedGrid(TestUsers.UserA, ("時", 0.9));
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.FsrsCards.AddRange(FsrsCard.ForKanji(TestUsers.UserA, "語", FsrsState.Review, due: DateTime.UtcNow.AddDays(3),
                                                        lastReview: DateTime.UtcNow.AddDays(-1)),
                                      FsrsCard.ForKanji(TestUsers.UserA, "字", FsrsState.Learning, due: DateTime.UtcNow));
            await userDb.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().Invalidate(TestUsers.UserA);
        }

        (await Known(TestUsers.UserA)).Should().BeEquivalentTo(["語"], "a kanji card change leaves the grid part cached");
        using (var scope = factory.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().GetTrackedKanji(TestUsers.UserA))
                .Should().BeEquivalentTo(["語", "字"]);

        using (var scope = factory.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<IKanjiKnowledgeService>().InvalidateAll(TestUsers.UserA);
        (await Known(TestUsers.UserA)).Should().BeEquivalentTo(["時", "語"]);
    }
}

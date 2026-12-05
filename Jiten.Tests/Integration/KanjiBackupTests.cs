using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

/// <summary>Dictionary tables outlive ResetDatabaseAsync, so the kanji and word rows are seeded once per fixture.</summary>
public class KanjiBackupTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    private static readonly DateTime Base = new(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc);

    private const string Added = "饕";
    private const string Learning = "餮";
    private const string Review = "魑";
    private const string Mastered = "魅";
    private const string Suspended = "魍";
    private const string Archived = "魎";
    private const string Unknown = "〠";
    private const int WordId = 7_320_001;

    private static readonly string[] DictionaryKanji = [Added, Learning, Review, Mastered, Suspended, Archived];

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();

        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.FsrsReviewLogs.ExecuteDeleteAsync();
        await userDb.FsrsCards.ExecuteDeleteAsync();
        await userDb.FsrsCardArchives.ExecuteDeleteAsync();
        await userDb.UserReviewDailies.ExecuteDeleteAsync();
        await userDb.UserFsrsSettings.ExecuteDeleteAsync();
        await userDb.UserKanjiFsrsSettings.ExecuteDeleteAsync();
        await userDb.UserMetadatas.ExecuteDeleteAsync();
        await userDb.CardBatches.ExecuteDeleteAsync();

        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        if (!await jitenDb.Kanjis.AnyAsync(k => k.Character == Added))
        {
            jitenDb.Kanjis.AddRange(DictionaryKanji.Select(c => new Kanji
                                                                {
                                                                    Character = c, Meanings = ["rare"], OnReadings = ["リン"],
                                                                    KunReadings = ["はやし"], StrokeCount = 8
                                                                }));
            jitenDb.JMDictWords.Add(new JmDictWord { WordId = WordId, PartsOfSpeech = ["noun"] });
            jitenDb.WordForms.Add(new JmDictWordForm
                                  {
                                      WordId = WordId, ReadingIndex = 0, Text = "本", RubyText = "本[ほん]",
                                      FormType = JmDictFormType.KanjiForm
                                  });
            await jitenDb.SaveChangesAsync();
        }

        scope.ServiceProvider.GetRequiredService<IWordFormSiblingCache>().Reload();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task SeedKanjiCard(string userId, string character, FsrsState state, int logCount, int? step = null)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        var card = FsrsCard.ForKanji(userId, character, state, due: Base.AddDays(20), lastReview: logCount > 0 ? Base.AddDays(logCount) : null);
        card.Step = step;
        card.Source = CardSource.ManualSingle;
        if (logCount > 0)
        {
            card.Stability = 12;
            card.Difficulty = 5.5;
        }

        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();

        for (var i = 0; i < logCount; i++)
            userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, i % 3 == 0 ? FsrsRating.Again : FsrsRating.Good, Base.AddDays(i), 3000));
        await userDb.SaveChangesAsync();
    }

    private async Task SeedWordCard(string userId)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        var card = new FsrsCard(userId, WordId, 0, state: FsrsState.Review, stability: 12, due: Base.AddDays(20), lastReview: Base.AddDays(2));
        card.Difficulty = 5.5;
        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();

        userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Good, Base, 2000));
        userDb.FsrsReviewLogs.Add(new FsrsReviewLog(card.CardId, FsrsRating.Good, Base.AddDays(2), 2000));
        await userDb.SaveChangesAsync();
    }

    private async Task SeedKanjiArchive(string userId, string character, int logCount)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        var reviews = Enumerable.Range(0, logCount)
                                .Select(i => new PackedReview(FsrsRating.Good, Base.AddDays(i), 3000))
                                .ToList();
        var packed = ReviewLogPacker.Pack(reviews);

        userDb.FsrsCardArchives.Add(new FsrsCardArchive
                                    {
                                        UserId = userId, CardType = CardType.Kanji, KanjiCharacter = character,
                                        ArchivedAt = Base.AddDays(30), Reason = CardArchiveReason.Forget, State = FsrsState.Review,
                                        Stability = 9, Difficulty = 4, Due = Base.AddDays(40), LastReview = Base.AddDays(logCount),
                                        Lapses = 1, CardCreatedAt = Base, Source = CardSource.ManualSingle,
                                        ReviewCount = packed.ReviewCount, FirstReview = packed.FirstReview,
                                        HistoryTruncated = packed.Truncated, Logs = packed.Logs
                                    });
        await userDb.SaveChangesAsync();
    }

    private async Task SeedActivity(string userId, int reviewCount, int kanjiReviewCount)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserReviewDailies.Add(new UserReviewDaily
                                     {
                                         UserId = userId, LocalDate = new DateOnly(2024, 5, 1), ReviewCount = reviewCount,
                                         KanjiReviewCount = kanjiReviewCount, CorrectCount = reviewCount - 1, NewCardCount = 2,
                                         TotalDurationMs = 9000
                                     });
        await userDb.SaveChangesAsync();
    }

    private async Task SeedKanjiUser(string userId)
    {
        await SeedKanjiCard(userId, Added, FsrsState.Learning, 0, step: 0);
        await SeedKanjiCard(userId, Learning, FsrsState.Learning, 2, step: 1);
        await SeedKanjiCard(userId, Review, FsrsState.Review, 4);
        await SeedKanjiCard(userId, Mastered, FsrsState.Mastered, 0);
        await SeedKanjiCard(userId, Suspended, FsrsState.Suspended, 1);
        await SeedKanjiArchive(userId, Archived, 3);
        await SeedActivity(userId, 6, 4);
    }

    private async Task<string> ExportJson(string userId)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/user/vocabulary/export").WithUser(userId));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<FsrsExportDto> Export(string userId)
        => JsonSerializer.Deserialize<FsrsExportDto>(await ExportJson(userId), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private Task<HttpResponseMessage> Import(string userId, FsrsExportDto export, bool overwrite = false)
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/user/vocabulary/import?overwrite={overwrite.ToString().ToLowerInvariant()}")
                             .WithUser(userId)
                             .WithJsonContent(export));

    private static async Task<FsrsImportResultDto> ResultOf(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<FsrsImportResultDto>())!;
    }

    private async Task<T> InUserDb<T>(Func<UserDbContext, Task<T>> query)
    {
        using var scope = factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<UserDbContext>());
    }

    private Task<List<FsrsCard>> KanjiCardsOf(string userId)
        => InUserDb(db => db.KanjiCards.AsNoTracking().Include(c => c.ReviewLogs).Where(c => c.UserId == userId)
                            .OrderBy(c => c.KanjiCharacter).ToListAsync());

    private static DateTime FromUnix(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

    private static FsrsKanjiCardExportDto KanjiDto(string character, FsrsState state, int logCount)
        => new()
           {
               Character = character, State = state, Stability = logCount > 0 ? 8 : null, Difficulty = logCount > 0 ? 5 : null,
               Due = new DateTimeOffset(Base.AddDays(10)).ToUnixTimeSeconds(),
               LastReview = logCount > 0 ? new DateTimeOffset(Base.AddDays(logCount)).ToUnixTimeSeconds() : null,
               CreatedAt = new DateTimeOffset(Base).ToUnixTimeSeconds(), Source = CardSource.ManualSingle,
               ReviewLogs = Enumerable.Range(0, logCount)
                                      .Select(i => new FsrsReviewLogExportDto
                                                   {
                                                       Rating = FsrsRating.Good,
                                                       ReviewDateTime = new DateTimeOffset(Base.AddDays(i)).ToUnixTimeSeconds(),
                                                       ReviewDuration = 2000
                                                   })
                                      .ToList()
           };

    private static FsrsExportDto Backup(params FsrsKanjiCardExportDto[] kanji)
        => new() { ExportDate = DateTime.UtcNow, UserId = "backup", TotalCards = 0, TotalReviews = 0, KanjiCards = kanji.ToList() };

    [Fact]
    public async Task BackupRoundTrip_RestoresKanjiCardsLogsArchiveAndActivity()
    {
        await SeedKanjiUser(TestUsers.UserA);

        var export = await Export(TestUsers.UserA);

        export.Cards.Should().BeEmpty();
        export.KanjiCards!.Select(c => c.Character).Should().BeEquivalentTo([Added, Learning, Review, Mastered, Suspended]);
        export.KanjiCards!.Single(c => c.Character == Review).ReviewLogs.Should().HaveCount(4);
        export.KanjiArchive.Should().ContainSingle().Which.Character.Should().Be(Archived);
        export.ReviewActivity!.Should().ContainSingle().Which.KanjiReviewCount.Should().Be(4);

        var result = await ResultOf(await Import(TestUsers.UserB, export));

        result.KanjiCardsImported.Should().Be(5);
        result.KanjiReviewLogsImported.Should().Be(7);
        result.CardsImported.Should().Be(0);
        result.ValidationErrors.Should().BeEmpty();

        var cards = await KanjiCardsOf(TestUsers.UserB);
        cards.Select(c => c.KanjiCharacter).Should().BeEquivalentTo([Added, Learning, Review, Mastered, Suspended]);
        cards.Should().OnlyContain(c => c.CardType == CardType.Kanji && c.WordId == null && c.ReadingIndex == 0);

        foreach (var dto in export.KanjiCards!)
        {
            var card = cards.Single(c => c.KanjiCharacter == dto.Character);
            card.State.Should().Be(dto.State);
            card.Step.Should().Be(dto.Step);
            card.Due.Should().Be(FromUnix(dto.Due));
            card.LastReview.HasValue.Should().Be(dto.LastReview.HasValue);
            card.Source.Should().Be(CardSource.ManualSingle);
            card.ReviewLogs.Select(l => (l.Rating, l.ReviewDateTime))
                .Should().BeEquivalentTo(dto.ReviewLogs.Select(l => (l.Rating, FromUnix(l.ReviewDateTime))));
        }

        cards.Single(c => c.KanjiCharacter == Review).Stability.Should().NotBeNull();

        var archives = await InUserDb(db => db.KanjiCardArchives.AsNoTracking().Where(a => a.UserId == TestUsers.UserB).ToListAsync());
        var archive = archives.Should().ContainSingle().Subject;
        archive.KanjiCharacter.Should().Be(Archived);
        archive.CardType.Should().Be(CardType.Kanji);
        archive.WordId.Should().BeNull();
        archive.Reason.Should().Be(CardArchiveReason.Forget);
        archive.ReviewCount.Should().Be(3);
        ReviewLogPacker.Unpack(archive.Logs!, archive.FirstReview!.Value).Should().HaveCount(3);

        var day = await InUserDb(db => db.UserReviewDailies.AsNoTracking().SingleAsync(d => d.UserId == TestUsers.UserB));
        (day.ReviewCount, day.KanjiReviewCount).Should().Be((6, 4));

        var metadata = await InUserDb(db => db.UserMetadatas.AsNoTracking().SingleOrDefaultAsync(m => m.UserId == TestUsers.UserB));
        (metadata?.ReviewRollupDirty ?? false).Should().BeFalse();

        (await InUserDb(db => db.WordCards.CountAsync(c => c.UserId == TestUsers.UserB))).Should().Be(0);
    }

    [Fact]
    public async Task BackupOfAWordOnlyUser_KeepsTheShapeItAlwaysHad()
    {
        await SeedWordCard(TestUsers.UserA);
        await SeedActivity(TestUsers.UserA, 2, 0);

        using var json = JsonDocument.Parse(await ExportJson(TestUsers.UserA));
        var root = json.RootElement;

        root.EnumerateObject().Select(p => p.Name).Should().Equal(
            "exportDate", "userId", "totalCards", "totalReviews", "cards", "batches", "archive", "reviewActivity",
            "customSentences", "customMeanings");

        var card = root.GetProperty("cards").EnumerateArray().Single();
        card.EnumerateObject().Select(p => p.Name).Should().Equal("w", "r", "s", "st", "d", "du", "lr", "ca", "src", "l");
        root.GetProperty("reviewActivity").EnumerateArray().Single().EnumerateObject().Select(p => p.Name)
            .Should().Equal("d", "r", "c", "n", "ms");
    }

    [Fact]
    public async Task OldBackupWithoutKanjiSections_StillImports()
    {
        await SeedWordCard(TestUsers.UserA);
        var export = await Export(TestUsers.UserA);
        export.KanjiCards.Should().BeNull();
        export.KanjiArchive.Should().BeNull();

        var oldFormat = JsonSerializer.Serialize(export, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        oldFormat.Should().NotContainAny("kanjiCards", "kanjiArchive", "\"kr\"");

        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/user/vocabulary/import")
                                               .WithUser(TestUsers.UserB)
                                               .WithJsonContent(export));
        var result = await ResultOf(response);

        result.CardsImported.Should().Be(1);
        result.KanjiCardsImported.Should().Be(0);
        (await InUserDb(db => db.WordCards.CountAsync(c => c.UserId == TestUsers.UserB))).Should().Be(1);
        (await InUserDb(db => db.KanjiCards.CountAsync(c => c.UserId == TestUsers.UserB))).Should().Be(0);
    }

    [Fact]
    public async Task BackupWithWordsAndKanji_KeepsTheTwoSystemsApart()
    {
        await SeedWordCard(TestUsers.UserA);
        await SeedKanjiCard(TestUsers.UserA, Review, FsrsState.Review, 4);
        await SeedKanjiCard(TestUsers.UserA, Added, FsrsState.Learning, 0, step: 0);

        var result = await ResultOf(await Import(TestUsers.UserB, await Export(TestUsers.UserA)));

        result.CardsImported.Should().Be(1);
        result.ReviewLogsImported.Should().Be(2);
        result.KanjiCardsImported.Should().Be(2);
        result.KanjiReviewLogsImported.Should().Be(4);

        var wordCards = await InUserDb(db => db.WordCards.AsNoTracking().Where(c => c.UserId == TestUsers.UserB).ToListAsync());
        wordCards.Should().ContainSingle().Which.WordId.Should().Be(WordId);
        (await InUserDb(db => db.KanjiCards.CountAsync(c => c.UserId == TestUsers.UserB))).Should().Be(2);
    }

    [Fact]
    public async Task UnknownCharacters_AreReportedAndSkippedWhileValidOnesImport()
    {
        var backup = Backup(KanjiDto(Review, FsrsState.Review, 2), KanjiDto(Unknown, FsrsState.Review, 1), KanjiDto("木木", FsrsState.Review, 1));
        backup.KanjiArchive =
        [
            new FsrsKanjiCardArchiveExportDto { Character = Unknown, ArchivedAt = 1_700_000_000, ReviewCount = 1 }
        ];

        var result = await ResultOf(await Import(TestUsers.UserB, backup));

        result.KanjiCardsImported.Should().Be(1);
        result.ValidationErrors.Should().HaveCount(2);
        result.ValidationErrors.Should().Contain(e => e.Contains(Unknown));
        (await KanjiCardsOf(TestUsers.UserB)).Select(c => c.KanjiCharacter).Should().Equal(Review);
        (await InUserDb(db => db.KanjiCardArchives.CountAsync(a => a.UserId == TestUsers.UserB))).Should().Be(0);
    }

    [Fact]
    public async Task BackupOfOnlyUnknownCharacters_ReportsErrorsAndCreatesNothing()
    {
        var result = await ResultOf(await Import(TestUsers.UserB, Backup(KanjiDto(Unknown, FsrsState.Review, 1))));

        result.ValidationErrors.Should().ContainSingle();
        (await InUserDb(db => db.FsrsCards.CountAsync(c => c.UserId == TestUsers.UserB))).Should().Be(0);
    }

    [Fact]
    public async Task ImportingTheSameBackupAgain_NeverDuplicatesCardsLogsOrArchive()
    {
        await SeedKanjiUser(TestUsers.UserA);
        var export = await Export(TestUsers.UserA);

        await ResultOf(await Import(TestUsers.UserB, export));
        var again = await ResultOf(await Import(TestUsers.UserB, export));

        again.KanjiCardsImported.Should().Be(0);
        again.KanjiCardsSkipped.Should().Be(5);
        await AssertSingleCopy();

        var replaced = await ResultOf(await Import(TestUsers.UserB, export, overwrite: true));

        replaced.KanjiCardsImported.Should().Be(0);
        replaced.KanjiCardsUpdated.Should().Be(5);
        await AssertSingleCopy();

        async Task AssertSingleCopy()
        {
            var cards = await KanjiCardsOf(TestUsers.UserB);
            cards.Should().HaveCount(5);
            cards.Single(c => c.KanjiCharacter == Review).ReviewLogs.Should().HaveCount(4);
            cards.Single(c => c.KanjiCharacter == Learning).ReviewLogs.Should().HaveCount(2);

            var archives = await InUserDb(db => db.KanjiCardArchives.AsNoTracking().Where(a => a.UserId == TestUsers.UserB).ToListAsync());
            archives.Should().ContainSingle().Which.ReviewCount.Should().Be(3);
        }
    }

    [Fact]
    public async Task ExistingKanjiCard_KeepsItsScheduleUnlessTheImportOverwrites()
    {
        await SeedKanjiCard(TestUsers.UserB, Review, FsrsState.Review, 1);
        var backup = Backup(KanjiDto(Review, FsrsState.Review, 4));

        var merged = await ResultOf(await Import(TestUsers.UserB, backup));

        merged.KanjiCardsSkipped.Should().Be(1);
        (await KanjiCardsOf(TestUsers.UserB)).Single().ReviewLogs.Should().HaveCount(1);

        var overwritten = await ResultOf(await Import(TestUsers.UserB, backup, overwrite: true));

        overwritten.KanjiCardsUpdated.Should().Be(1);
        var card = (await KanjiCardsOf(TestUsers.UserB)).Single();
        card.ReviewLogs.Should().HaveCount(4);
        card.Due.Should().Be(FromUnix(backup.KanjiCards![0].Due));
    }

    [Fact]
    public async Task KanjiBackupWithoutActivity_QueuesARollupRebuild()
    {
        var result = await ResultOf(await Import(TestUsers.UserB, Backup(KanjiDto(Review, FsrsState.Review, 3))));

        result.KanjiCardsImported.Should().Be(1);
        var metadata = await InUserDb(db => db.UserMetadatas.AsNoTracking().SingleAsync(m => m.UserId == TestUsers.UserB));
        metadata.ReviewRollupDirty.Should().BeTrue();
    }

    [Fact]
    public async Task KanjiBackupWithActivityThatPredatesKanjiCounts_QueuesARollupRebuild()
    {
        var backup = Backup(KanjiDto(Review, FsrsState.Review, 3));
        backup.ReviewActivity = [new UserReviewDailyExportDto { LocalDate = "2024-05-01", ReviewCount = 3, CorrectCount = 2, NewCardCount = 1 }];

        await ResultOf(await Import(TestUsers.UserB, backup));

        var metadata = await InUserDb(db => db.UserMetadatas.AsNoTracking().SingleAsync(m => m.UserId == TestUsers.UserB));
        metadata.ReviewRollupDirty.Should().BeTrue();
    }

    [Fact]
    public async Task BackupCardsInANewState_AreSkippedLikeWordCards()
    {
        await SeedKanjiCard(TestUsers.UserB, Review, FsrsState.Review, 1);
        var backup = Backup(KanjiDto(Added, FsrsState.New, 0), KanjiDto(Review, FsrsState.New, 0));

        var result = await ResultOf(await Import(TestUsers.UserB, backup, overwrite: true));

        result.KanjiCardsImported.Should().Be(0);
        result.KanjiCardsUpdated.Should().Be(0);
        result.KanjiCardsSkipped.Should().Be(2);
        var cards = await KanjiCardsOf(TestUsers.UserB);
        cards.Should().ContainSingle().Which.State.Should().Be(FsrsState.Review, "a New entry never overwrites a live card");
        cards.Should().NotContain(c => c.State == FsrsState.New);
    }

    [Fact]
    public async Task KanjiCardsWithoutASource_JoinOneBackupRestoreBatch()
    {
        var first = KanjiDto(Review, FsrsState.Review, 2);
        var second = KanjiDto(Learning, FsrsState.Learning, 1);
        var sourced = KanjiDto(Mastered, FsrsState.Mastered, 0);
        first.Source = null;
        second.Source = null;

        var result = await ResultOf(await Import(TestUsers.UserB, Backup(first, second, sourced)));

        result.KanjiCardsImported.Should().Be(3);
        var cards = await KanjiCardsOf(TestUsers.UserB);
        var restored = cards.Where(c => c.KanjiCharacter is Review or Learning).ToList();
        restored.Should().OnlyContain(c => c.Source == CardSource.BackupRestore && c.SourceBatchId != null);
        restored.Select(c => c.SourceBatchId).Distinct().Should().ContainSingle();
        cards.Single(c => c.KanjiCharacter == Mastered).Should().Match<FsrsCard>(c => c.Source == CardSource.ManualSingle && c.SourceBatchId == null);

        var batch = await InUserDb(db => db.CardBatches.AsNoTracking().SingleAsync(b => b.UserId == TestUsers.UserB));
        batch.BatchId.Should().Be(restored[0].SourceBatchId!.Value);
        batch.Source.Should().Be(CardSource.BackupRestore);
        batch.CardCount.Should().Be(2);
    }

    [Fact]
    public async Task KanjiBothLiveAndArchivedInTheFile_KeepsEachReviewOnce()
    {
        var live = KanjiDto(Review, FsrsState.Review, 3);
        var backup = Backup(live);
        backup.KanjiArchive =
        [
            new FsrsKanjiCardArchiveExportDto
            {
                Character = Review, ArchivedAt = new DateTimeOffset(Base.AddDays(30)).ToUnixTimeSeconds(), Reason = CardArchiveReason.Forget,
                State = FsrsState.Review, Due = new DateTimeOffset(Base.AddDays(40)).ToUnixTimeSeconds(),
                CardCreatedAt = new DateTimeOffset(Base).ToUnixTimeSeconds(), Source = CardSource.ManualSingle, ReviewCount = 4,
                ReviewLogs = live.ReviewLogs.Append(new FsrsReviewLogExportDto
                                                    {
                                                        Rating = FsrsRating.Again, ReviewDuration = 2000,
                                                        ReviewDateTime = new DateTimeOffset(Base.AddDays(-5)).ToUnixTimeSeconds()
                                                    })
                                     .ToList()
            }
        ];

        await ResultOf(await Import(TestUsers.UserB, backup));

        (await KanjiCardsOf(TestUsers.UserB)).Single().ReviewLogs.Should().HaveCount(3);
        var archive = await InUserDb(db => db.KanjiCardArchives.AsNoTracking().SingleAsync(a => a.UserId == TestUsers.UserB));
        ReviewLogPacker.Unpack(archive.Logs!, archive.FirstReview!.Value)
                       .Should().ContainSingle("the three reviews held live leave the archive row")
                       .Which.ReviewDateTime.Should().Be(Base.AddDays(-5));
    }

    [Fact]
    public async Task KanjiReviewLogCount_CountsTheFileEntriesLikeWords()
    {
        var card = KanjiDto(Review, FsrsState.Review, 2);
        card.ReviewLogs.Add(card.ReviewLogs[0]);

        var result = await ResultOf(await Import(TestUsers.UserB, Backup(card)));

        result.KanjiReviewLogsImported.Should().Be(3);
        (await KanjiCardsOf(TestUsers.UserB)).Single().ReviewLogs.Should().HaveCount(2);
    }
}

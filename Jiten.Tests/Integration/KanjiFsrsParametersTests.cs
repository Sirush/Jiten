using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Helpers;
using Jiten.Api.Jobs;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class KanjiFsrsParametersTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    private const int FirstWordId = 640_000;
    private static readonly double[] Gaps = [8, 25, 70, 160];
    private static readonly int ReviewsPerCard = Gaps.Length + 1;

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.FsrsReviewLogs.Where(l => l.Card.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        await userDb.FsrsCards.Where(c => c.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        await userDb.FsrsCardArchives.Where(a => a.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        await userDb.FsrsParameterHistories.Where(h => h.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        await userDb.UserReviewDailies.Where(d => d.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        await userDb.UserFsrsSettings.Where(s => s.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        await userDb.UserKanjiFsrsSettings.Where(s => s.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        await userDb.UserMetadatas.Where(m => m.UserId == TestUsers.UserA).ExecuteDeleteAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task KanjiOptimise_FitsOnKanjiLogsAndWritesOnlyTheKanjiBlock()
    {
        await SeedCards(CardType.Word, 100);

        var withoutKanji = await Post("/api/srs/settings/optimize?cardType=Kanji&reschedule=false");
        withoutKanji.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await withoutKanji.Content.ReadAsStringAsync()).Should().Contain("You have 0");

        await SeedCards(CardType.Kanji, 100);
        var before = await LoadCards();

        var optimised = await Post("/api/srs/settings/optimize?cardType=Kanji&reschedule=false");
        optimised.StatusCode.Should().Be(HttpStatusCode.OK);

        var kanji = await StoredKanjiSettings();
        kanji.Should().NotBeNull();
        kanji!.ParametersSource.Should().Be(FsrsParametersSource.Optimised);
        kanji.ParametersJson.Should().NotBe("[]");
        kanji.ParametersFittedReviewCount.Should().Be(0, "the rollup holds no kanji reviews yet");
        (await StoredWordSettings()).Should().BeNull();

        (await GetHistory("?cardType=Kanji")).Should().HaveCount(2);
        (await GetHistory("")).Should().BeEmpty();

        var after = await LoadCards();
        after.Where(c => c.CardType == CardType.Word).Select(c => c.Stability)
             .Should().Equal(before.Where(c => c.CardType == CardType.Word).Select(c => c.Stability));
        after.Where(c => c.CardType == CardType.Kanji).Select(c => c.Stability)
             .Should().NotEqual(before.Where(c => c.CardType == CardType.Kanji).Select(c => c.Stability));
        after.Select(c => c.Due).Should().Equal(before.Select(c => c.Due));
    }

    [Fact]
    public async Task WordOptimise_IgnoresKanjiLogs()
    {
        await SeedCards(CardType.Kanji, 100);

        var response = await Post("/api/srs/settings/optimize?reschedule=false");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("You have 0");

        (await GetJson("/api/srs/settings/health")).GetProperty("totalReviews").GetInt32().Should().Be(0);
        (await GetJson("/api/srs/settings/health?cardType=Kanji")).GetProperty("totalReviews").GetInt32().Should().Be(100 * ReviewsPerCard);
        (await GetJson("/api/srs/settings")).GetProperty("reviewCount").GetInt32().Should().Be(0);
        (await GetJson("/api/srs/settings?cardType=Kanji")).GetProperty("reviewCount").GetInt32().Should().Be(100 * ReviewsPerCard);
        (await StoredWordSettings()).Should().BeNull();
    }

    [Fact]
    public async Task ReplayAndReschedule_UseEachTypesOwnParameters()
    {
        await SeedCards(CardType.Word, 20);
        await SeedCards(CardType.Kanji, 20);
        var kanjiParameters = FsrsVersions.DefaultParameters(FsrsVersions.Unoptimised).ToArray();
        for (var i = 0; i < 4; i++)
            kanjiParameters[i] *= 3;
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserKanjiFsrsSettings.Add(new UserKanjiFsrsSettings { UserId = TestUsers.UserA, Parameters = kanjiParameters });
            await userDb.SaveChangesAsync();
        }
        var seeded = await LoadCards();

        await RecomputeJob().RecomputeMemoryStates(TestUsers.UserA, CardType.Kanji);

        var afterKanji = await LoadCards();
        afterKanji.Where(c => c.CardType == CardType.Word).Select(c => c.Stability)
                  .Should().Equal(seeded.Where(c => c.CardType == CardType.Word).Select(c => c.Stability));
        var kanjiCard = afterKanji.First(c => c.CardType == CardType.Kanji);
        kanjiCard.Stability.Should().BeApproximately(await ExpectedStability(kanjiCard.CardId, kanjiParameters), 1e-9);

        (await Post("/api/srs/settings/recompute?cardType=Kanji")).StatusCode.Should().Be(HttpStatusCode.OK);

        var rescheduled = await LoadCards();
        rescheduled.Where(c => c.CardType == CardType.Word).Select(c => c.Due)
                   .Should().Equal(seeded.Where(c => c.CardType == CardType.Word).Select(c => c.Due));
        rescheduled.Where(c => c.CardType == CardType.Kanji).Select(c => c.Due)
                   .Should().NotEqual(seeded.Where(c => c.CardType == CardType.Kanji).Select(c => c.Due));

        (await Post("/api/srs/settings/recompute")).StatusCode.Should().Be(HttpStatusCode.OK);

        var final = await LoadCards();
        var wordCard = final.First(c => c.CardType == CardType.Word);
        wordCard.Stability.Should().BeApproximately(await ExpectedStability(wordCard.CardId, FsrsVersions.DefaultParameters(FsrsVersions.Unoptimised)), 1e-9);
        wordCard.Stability.Should().NotBeApproximately(final.First(c => c.CardType == CardType.Kanji).Stability!.Value, 1e-6);
        final.Where(c => c.CardType == CardType.Kanji).Select(c => c.Due)
             .Should().Equal(rescheduled.Where(c => c.CardType == CardType.Kanji).Select(c => c.Due));
    }

    [Fact]
    public async Task ReschedulePreview_CountsOnlyTheRequestedType()
    {
        await SeedCards(CardType.Word, 10, dueInDays: -40);
        await SeedCards(CardType.Kanji, 4, dueInDays: -40);

        var words = await PostJson("/api/srs/settings/reschedule-preview", new { desiredRetentions = Array.Empty<double>() });
        var kanji = await PostJson("/api/srs/settings/reschedule-preview?cardType=Kanji", new { desiredRetentions = Array.Empty<double>() });

        words.GetProperty("currentDue").GetInt32().Should().Be(10);
        kanji.GetProperty("currentDue").GetInt32().Should().Be(4);
    }

    [Fact]
    public async Task AutoOptimiseCandidates_UseEachTypesOwnTotalsAndThresholds()
    {
        await SetDaily(reviewCount: 250, kanjiReviewCount: 250);
        (await Candidates()).Should().ContainSingle()
                            .Which.Should().Be(new FsrsAutoOptimiseJob.Candidate(TestUsers.UserA, CardType.Kanji, 250, 0));

        await SetDaily(reviewCount: 199, kanjiReviewCount: 199);
        (await Candidates()).Should().BeEmpty();

        await SetDaily(reviewCount: 650, kanjiReviewCount: 250);
        (await Candidates()).Select(c => (c.CardType, c.ReviewTotal)).Should().BeEquivalentTo([(CardType.Word, 400), (CardType.Kanji, 250)]);

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.UserKanjiFsrsSettings.Add(new UserKanjiFsrsSettings { UserId = TestUsers.UserA, AutoOptimiseAttemptedReviewCount = 250 });
            await userDb.SaveChangesAsync();
        }

        await SetDaily(reviewCount: 849, kanjiReviewCount: 449);
        (await Candidates()).Select(c => c.CardType).Should().Equal(CardType.Word);

        await SetDaily(reviewCount: 850, kanjiReviewCount: 450);
        (await Candidates()).Select(c => c.CardType).Should().BeEquivalentTo([CardType.Word, CardType.Kanji]);
    }

    [Fact]
    public async Task AutoOptimiseSweep_SavesAKanjiFitIntoTheKanjiBlockOnly()
    {
        await SeedCards(CardType.Kanji, 300);
        var total = 300 * ReviewsPerCard;
        await SetDaily(reviewCount: total, kanjiReviewCount: total);

        var decision = (await AutoOptimiseJob().Sweep(TestUsers.UserA)).Should().ContainSingle().Subject;

        decision.CardType.Should().Be(CardType.Kanji);
        decision.Outcome.Should().Be(FsrsAutoOptimiseOutcome.Accepted);
        decision.Saved.Should().BeTrue();
        var kanji = await StoredKanjiSettings();
        kanji!.ParametersSource.Should().Be(FsrsParametersSource.Auto);
        kanji.ParametersFittedReviewCount.Should().Be(total);
        kanji.AutoOptimiseAttemptedReviewCount.Should().Be(total);
        (await StoredWordSettings()).Should().BeNull();
        (await GetJson("/api/srs/settings?cardType=Kanji")).GetProperty("source").GetString().Should().Be("auto");
        (await GetJson("/api/srs/settings")).GetProperty("source").GetString().Should().Be("default");
    }

    [Fact]
    public async Task Rollup_CountsKanjiReviewsWithinTheTotal()
    {
        var day = new DateTime(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var word = new FsrsCard(TestUsers.UserA, FirstWordId, 0, state: FsrsState.Review, due: day.AddDays(30));
            var kanji = FsrsCard.ForKanji(TestUsers.UserA, "山", FsrsState.Review, due: day.AddDays(30));
            userDb.FsrsCards.AddRange(word, kanji);
            await userDb.SaveChangesAsync();

            userDb.FsrsReviewLogs.AddRange(new FsrsReviewLog(word.CardId, FsrsRating.Good, day, 1000),
                                           new FsrsReviewLog(word.CardId, FsrsRating.Again, day.AddHours(2), 1000),
                                           new FsrsReviewLog(word.CardId, FsrsRating.Good, day.AddDays(1), 1000),
                                           new FsrsReviewLog(kanji.CardId, FsrsRating.Good, day, 1000),
                                           new FsrsReviewLog(kanji.CardId, FsrsRating.Good, day.AddDays(1), 1000));

            var packed = ReviewLogPacker.Pack(new List<PackedReview> { new(FsrsRating.Good, day, 500) });
            userDb.FsrsCardArchives.Add(new FsrsCardArchive
                                        {
                                            UserId = TestUsers.UserA, CardType = CardType.Kanji, KanjiCharacter = "川",
                                            ArchivedAt = day.AddDays(5), Reason = CardArchiveReason.Forget,
                                            State = FsrsState.Review, Due = day.AddDays(10), CardCreatedAt = day,
                                            ReviewCount = packed.ReviewCount, FirstReview = packed.FirstReview, Logs = packed.Logs
                                        });
            await userDb.SaveChangesAsync();
        }

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ReviewRollupJob>().RebuildForUser(TestUsers.UserA);

        var rollup = await Rollup();
        rollup.Select(d => (d.ReviewCount, d.KanjiReviewCount)).Should().Equal((4, 2), (2, 1));

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            (await FsrsOptimisationService.LifetimeReviewTotalAsync(userDb, TestUsers.UserA, CardType.Word)).Should().Be(3);
            (await FsrsOptimisationService.LifetimeReviewTotalAsync(userDb, TestUsers.UserA, CardType.Kanji)).Should().Be(3);
            (await CardArchiveService.LoadAllReviewsAsync(userDb, TestUsers.UserA, CardType.Word)).Should().HaveCount(3);
            (await CardArchiveService.LoadAllReviewsAsync(userDb, TestUsers.UserA, CardType.Kanji)).Should().HaveCount(3);
            (await CardArchiveService.LoadAllReviewsAsync(userDb, TestUsers.UserA, null)).Should().HaveCount(6);

            var localDate = DateOnly.FromDateTime(day);
            await ReviewRollupHelper.ApplyDeltaAsync(userDb, TestUsers.UserA, localDate, CardType.Kanji, 1, 1, 0, 0);
            await ReviewRollupHelper.ApplyDeltaAsync(userDb, TestUsers.UserA, localDate, CardType.Word, 1, 1, 0, 0);
        }

        (await Rollup())[0].Should().Match<UserReviewDaily>(d => d.ReviewCount == 6 && d.KanjiReviewCount == 3);
    }

    [Fact]
    public async Task UserWithoutKanjiCards_GetsTheSameWordResponseWhicheverWayItIsAsked()
    {
        var custom = FsrsVersions.DefaultParameters(FsrsVersions.Unoptimised).ToArray();
        custom[0] = 0.5;
        (await Put("", new { parameters = Csv(custom), desiredRetention = 0.87 })).StatusCode.Should().Be(HttpStatusCode.OK);

        var implicitWords = await GetRaw("/api/srs/settings");
        (await GetRaw("/api/srs/settings?cardType=Word")).Should().Be(implicitWords);
        (await GetRaw("/api/srs/settings/history?cardType=Word")).Should().Be(await GetRaw("/api/srs/settings/history"));

        var kanji = await GetJson("/api/srs/settings?cardType=Kanji");
        kanji.GetProperty("isDefault").GetBoolean().Should().BeTrue();
        kanji.GetProperty("source").GetString().Should().Be("default");
        (await StoredKanjiSettings()).Should().BeNull();

        var kanjiCustom = FsrsVersions.DefaultParameters(FsrsVersions.Unoptimised).ToArray();
        kanjiCustom[0] = 0.7;
        (await Put("?cardType=Kanji", new { parameters = Csv(kanjiCustom), desiredRetention = 0.8 })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await StoredKanjiSettings())!.DesiredRetention.Should().BeApproximately(0.8, 1e-9);
        (await GetRaw("/api/srs/settings")).Should().Be(implicitWords);
        (await GetHistory("?cardType=Kanji")).Should().HaveCount(2);
        (await GetHistory("")).Should().HaveCount(2);
        (await StoredWordSettings())!.DesiredRetention.Should().BeApproximately(0.87, 1e-9);
    }

    [Fact]
    public async Task KanjiLimits_DefaultAndClampLikeTheWordLimits()
    {
        var defaults = await GetJson("/api/srs/study-settings");
        defaults.GetProperty("kanjiNewCardsPerDay").GetInt32().Should().Be(5);
        defaults.GetProperty("kanjiMaxReviewsPerDay").GetInt32().Should().Be(100);

        var put = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/srs/study-settings")
                                          .WithUser(TestUsers.UserA)
                                          .WithJsonContent(new { kanjiNewCardsPerDay = -3, kanjiMaxReviewsPerDay = 20_000 }));
        put.StatusCode.Should().Be(HttpStatusCode.OK);

        var stored = await GetJson("/api/srs/study-settings");
        stored.GetProperty("kanjiNewCardsPerDay").GetInt32().Should().Be(0);
        stored.GetProperty("kanjiMaxReviewsPerDay").GetInt32().Should().Be(9999);
        stored.GetProperty("newCardsPerDay").GetInt32().Should().Be(20);
    }

    [Fact]
    public async Task UnknownCardType_IsRejected()
    {
        foreach (var path in new[] { "/api/srs/settings?cardType=7", "/api/srs/card-stats?cardType=7", "/api/srs/study-more-count?mode=extraNew&cardType=7" })
        {
            var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, path).WithUser(TestUsers.UserA));
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, path);
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("cardType", out _).Should().BeTrue(path);
        }
    }

    private SrsRecomputeJob RecomputeJob() => factory.Services.CreateScope().ServiceProvider.GetRequiredService<SrsRecomputeJob>();

    private FsrsAutoOptimiseJob AutoOptimiseJob() => factory.Services.CreateScope().ServiceProvider.GetRequiredService<FsrsAutoOptimiseJob>();

    private Task<List<FsrsAutoOptimiseJob.Candidate>> Candidates() => AutoOptimiseJob().SelectCandidates(DateTime.UtcNow, TestUsers.UserA);

    /// <summary>Cards recalled at gaps far longer than the default parameters expect, so a fit clearly beats them.</summary>
    private async Task SeedCards(CardType cardType, int count, int dueInDays = 5)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var offset = await userDb.FsrsCards.CountAsync(c => c.UserId == TestUsers.UserA && c.CardType == cardType);
        var rng = new Random(11);
        var today = DateTime.UtcNow.Date;
        var span = Gaps.Sum() + 12;

        for (var c = 0; c < count; c++)
        {
            var at = today.AddDays(-span + rng.Next(0, 8)).AddHours(9);
            var logs = new List<FsrsReviewLog> { new() { Rating = FsrsRating.Good, ReviewDateTime = at } };
            foreach (var gap in Gaps)
            {
                at = at.AddDays(gap + rng.Next(0, 3));
                logs.Add(new FsrsReviewLog { Rating = rng.NextDouble() < 0.06 ? FsrsRating.Again : FsrsRating.Good, ReviewDateTime = at });
            }

            var due = DateTime.SpecifyKind(today.AddDays(dueInDays + c % 30), DateTimeKind.Utc);
            var card = cardType == CardType.Kanji
                ? FsrsCard.ForKanji(TestUsers.UserA, char.ConvertFromUtf32(0x4E00 + offset + c), FsrsState.Review, due, at)
                : new FsrsCard(TestUsers.UserA, FirstWordId + offset + c, 0, state: FsrsState.Review, due: due, lastReview: at);
            card.Stability = 30;
            card.Difficulty = 5;
            card.StabilityFast = 1;
            card.ReviewLogs = logs;
            userDb.FsrsCards.Add(card);
        }

        await userDb.SaveChangesAsync();
    }

    private async Task<double> ExpectedStability(long cardId, double[] parameters)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var card = await userDb.FsrsCards.AsNoTracking().SingleAsync(c => c.CardId == cardId);
        var logs = await userDb.FsrsReviewLogs.AsNoTracking().Where(l => l.CardId == cardId).ToListAsync();
        var scheduler = FsrsSettingsHelper.CreateScheduler(null, null, enableFuzzing: false, parameters: parameters);
        FsrsReplay.Recompute(card, logs, scheduler, scheduler, preserveSchedule: true);
        return card.Stability!.Value;
    }

    private async Task SetDaily(int reviewCount, int kanjiReviewCount)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.UserReviewDailies.Where(d => d.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        userDb.UserReviewDailies.Add(new UserReviewDaily
                                     {
                                         UserId = TestUsers.UserA, LocalDate = DateOnly.FromDateTime(DateTime.UtcNow),
                                         ReviewCount = reviewCount, KanjiReviewCount = kanjiReviewCount
                                     });
        await userDb.SaveChangesAsync();
    }

    private async Task<List<UserReviewDaily>> Rollup()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.UserReviewDailies.AsNoTracking().Where(d => d.UserId == TestUsers.UserA).OrderBy(d => d.LocalDate).ToListAsync();
    }

    private async Task<List<FsrsCard>> LoadCards()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.FsrsCards.AsNoTracking().Where(c => c.UserId == TestUsers.UserA).OrderBy(c => c.CardId).ToListAsync();
    }

    private async Task<UserFsrsSettings?> StoredWordSettings()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.UserFsrsSettings.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == TestUsers.UserA);
    }

    private async Task<UserKanjiFsrsSettings?> StoredKanjiSettings()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.UserKanjiFsrsSettings.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == TestUsers.UserA);
    }

    private static string Csv(double[] parameters) => string.Join(",", parameters.Select(v => v.ToString(CultureInfo.InvariantCulture)));

    private Task<HttpResponseMessage> Post(string url)
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, url).WithUser(TestUsers.UserA));

    private async Task<JsonElement> PostJson(string url, object body)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, url).WithUser(TestUsers.UserA).WithJsonContent(body));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task<HttpResponseMessage> Put(string query, object body)
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/srs/settings" + query).WithUser(TestUsers.UserA).WithJsonContent(body));

    private async Task<string> GetRaw(string url)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, url).WithUser(TestUsers.UserA));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<JsonElement> GetJson(string url) => JsonDocument.Parse(await GetRaw(url)).RootElement;

    private async Task<List<JsonElement>> GetHistory(string query)
        => JsonDocument.Parse(await GetRaw("/api/srs/settings/history" + query)).RootElement.EnumerateArray().ToList();
}

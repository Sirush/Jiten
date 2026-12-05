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

public class KanjiArchiveTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    private static readonly DateTime Base = new(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly string[] Characters = ["鬯", "麤", "龠"];
    private const int WordId = 7_320_001;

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

        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        foreach (var character in Characters)
            if (!await jitenDb.Kanjis.AnyAsync(k => k.Character == character))
                jitenDb.Kanjis.Add(new Kanji { Character = character, Meanings = ["rare"], OnReadings = ["リン"], KunReadings = ["はやし"], StrokeCount = 8 });

        if (!await jitenDb.WordForms.AnyAsync(wf => wf.WordId == WordId))
        {
            jitenDb.JMDictWords.Add(new JmDictWord { WordId = WordId, PartsOfSpeech = ["noun"] });
            jitenDb.WordForms.Add(new JmDictWordForm { WordId = WordId, ReadingIndex = 0, Text = "犬", RubyText = "犬[いぬ]", FormType = JmDictFormType.KanjiForm });
        }

        await jitenDb.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<FsrsCard> SeedKanji(string character, int reviewCount, FsrsState state = FsrsState.Review)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        var card = FsrsCard.ForKanji(TestUsers.UserA, character, state, due: Base.AddDays(20), lastReview: Base.AddDays(reviewCount));
        card.Stability = 12;
        card.Difficulty = 5.5;
        card.Source = CardSource.ManualSingle;
        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();

        AddLogs(userDb, card.CardId, reviewCount);
        await userDb.SaveChangesAsync();
        return card;
    }

    private async Task<FsrsCard> SeedWord(int reviewCount)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();

        var card = new FsrsCard(TestUsers.UserA, WordId, 0, state: FsrsState.Review, stability: 12, due: Base.AddDays(20),
                                lastReview: Base.AddDays(reviewCount));
        card.Difficulty = 5.5;
        userDb.FsrsCards.Add(card);
        await userDb.SaveChangesAsync();

        AddLogs(userDb, card.CardId, reviewCount);
        await userDb.SaveChangesAsync();
        return card;
    }

    private static void AddLogs(UserDbContext userDb, long cardId, int count)
    {
        for (var i = 0; i < count; i++)
            userDb.FsrsReviewLogs.Add(new FsrsReviewLog(cardId, i % 3 == 0 ? FsrsRating.Again : FsrsRating.Good, Base.AddDays(i), 3000)
                                      { State = FsrsState.Review });
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null, string? userId = null)
    {
        var request = new HttpRequestMessage(method, path).WithUser(userId ?? TestUsers.UserA);
        if (body != null)
            request = request.WithJsonContent(body);
        return _client.SendAsync(request);
    }

    private Task<HttpResponseMessage> SetKanjiState(string character, string state)
        => Send(HttpMethod.Post, "/api/srs/kanji/set-state", new { character, state });

    private async Task<JsonElement> Json(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<List<FsrsCardArchive>> Archives(CardType type, string? userId = null)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.FsrsCardArchives.AsNoTracking()
                           .Where(a => a.UserId == (userId ?? TestUsers.UserA) && a.CardType == type)
                           .OrderBy(a => a.ArchiveId)
                           .ToListAsync();
    }

    private async Task<FsrsCard?> LiveCard(CardType type, string? character = null)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var cards = type == CardType.Kanji
            ? userDb.KanjiCards.Where(c => c.KanjiCharacter == character)
            : userDb.WordCards.Where(c => c.WordId == WordId);
        return await cards.AsNoTracking().Include(c => c.ReviewLogs).FirstOrDefaultAsync(c => c.UserId == TestUsers.UserA);
    }

    [Fact]
    public async Task Restore_OfAKanjiArchivedInNew_StartsItInLearning()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var packed = ReviewLogPacker.Pack([new PackedReview(FsrsRating.Good, Base, 3000)]);
            userDb.FsrsCardArchives.Add(new FsrsCardArchive
                                        {
                                            UserId = TestUsers.UserA, CardType = CardType.Kanji, KanjiCharacter = Characters[0],
                                            ArchivedAt = Base.AddDays(3), Reason = CardArchiveReason.Forget, State = FsrsState.New, Step = 2,
                                            Due = Base.AddDays(4), CardCreatedAt = Base, Source = CardSource.ManualSingle,
                                            ReviewCount = packed.ReviewCount, FirstReview = packed.FirstReview, Logs = packed.Logs
                                        });
            await userDb.SaveChangesAsync();
        }

        var body = await Json(await Send(HttpMethod.Post, "/api/srs/kanji/archive/restore", new { characters = new[] { Characters[0] } }));

        body.GetProperty("restored").GetInt32().Should().Be(1);
        var card = await LiveCard(CardType.Kanji, Characters[0]);
        card!.State.Should().Be(FsrsState.Learning, "a kanji card is never stored in New");
        card.Step.Should().Be(0);
    }

    [Fact]
    public async Task Forget_ArchivesTheKanjiCardWithItsHistoryAndRemovesIt()
    {
        await SeedKanji(Characters[0], 4);

        await Json(await SetKanjiState(Characters[0], "forget-add"));

        var archives = await Archives(CardType.Kanji);
        archives.Should().ContainSingle();
        var row = archives[0];
        row.KanjiCharacter.Should().Be(Characters[0]);
        row.WordId.Should().BeNull();
        row.ReadingIndex.Should().Be(0);
        row.Reason.Should().Be(CardArchiveReason.Forget);
        row.State.Should().Be(FsrsState.Review);
        row.Stability.Should().Be(12);
        row.Source.Should().Be(CardSource.ManualSingle);
        row.ReviewCount.Should().Be(4);
        ReviewLogPacker.Unpack(row.Logs!, row.FirstReview!.Value).Should().HaveCount(4);

        (await LiveCard(CardType.Kanji, Characters[0])).Should().BeNull();
        (await Archives(CardType.Word)).Should().BeEmpty();

        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        (await userDb.FsrsReviewLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Forget_OfAKanjiWithoutACard_Succeeds()
    {
        await Json(await SetKanjiState(Characters[0], "forget-add"));

        (await Archives(CardType.Kanji)).Should().BeEmpty();
    }

    [Fact]
    public async Task ReviewingAForgottenKanji_StartsFresh_AndItsHistoryComesBackOnlyThroughTheRestore()
    {
        await SeedKanji(Characters[0], 4);
        await SetKanjiState(Characters[0], "forget-add");

        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/review", new { character = Characters[0], rating = (int)FsrsRating.Good }));

        var fresh = await LiveCard(CardType.Kanji, Characters[0]);
        fresh!.ReviewLogs.Should().ContainSingle();
        fresh.Source.Should().Be(CardSource.Review);
        (await Archives(CardType.Kanji)).Should().ContainSingle().Which.ReviewCount.Should().Be(4);

        var restore = await Json(await Send(HttpMethod.Post, "/api/srs/kanji/archive/restore", new { characters = new[] { Characters[0] } }));

        restore.GetProperty("restored").GetInt32().Should().Be(1);
        (await Archives(CardType.Kanji)).Should().BeEmpty();
        var merged = await LiveCard(CardType.Kanji, Characters[0]);
        merged!.ReviewLogs.Should().HaveCount(5);
        merged.State.Should().NotBe(FsrsState.New);
    }

    [Fact]
    public async Task ForgettingARestoredKanjiAgain_MergesIntoTheSameArchiveRow()
    {
        await SeedKanji(Characters[0], 4);
        await SetKanjiState(Characters[0], "forget-add");
        await Json(await Send(HttpMethod.Post, "/api/srs/kanji/archive/restore", new { characters = new[] { Characters[0] } }));

        await Json(await SetKanjiState(Characters[0], "forget-add"));

        var archives = await Archives(CardType.Kanji);
        archives.Should().ContainSingle();
        archives[0].ReviewCount.Should().Be(4);
    }

    [Fact]
    public async Task SettingAStateOnAForgottenKanji_StartsFreshAndKeepsTheArchive()
    {
        await SeedKanji(Characters[0], 3);
        await SetKanjiState(Characters[0], "forget-add");

        await Json(await SetKanjiState(Characters[0], "neverForget-add"));

        (await Archives(CardType.Kanji)).Should().ContainSingle();

        var card = await LiveCard(CardType.Kanji, Characters[0]);
        card!.State.Should().Be(FsrsState.Mastered);
        card.ReviewLogs.Should().BeEmpty();
    }

    [Fact]
    public async Task TwoArchivedKanji_CoexistAndAreListed()
    {
        await SeedKanji(Characters[0], 2);
        await SeedKanji(Characters[1], 5);
        await SetKanjiState(Characters[0], "forget-add");
        await SetKanjiState(Characters[1], "forget-add");

        (await Archives(CardType.Kanji)).Select(a => a.KanjiCharacter).Should().BeEquivalentTo(Characters[..2]);

        var list = await Json(await Send(HttpMethod.Get, "/api/srs/kanji/archive"));
        list.GetProperty("totalItems").GetInt32().Should().Be(2);
        var items = list.GetProperty("data").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("character").GetString()).Should().BeEquivalentTo(Characters[..2]);
        items.Single(i => i.GetProperty("character").GetString() == Characters[1]).GetProperty("reviewCount").GetInt32().Should().Be(5);
        items.Should().OnlyContain(i => i.GetProperty("meanings").GetArrayLength() == 1);

        var other = await Json(await Send(HttpMethod.Get, "/api/srs/kanji/archive", userId: TestUsers.UserB));
        other.GetProperty("totalItems").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task ExplicitRestore_BringsBackOnlyTheListedKanji()
    {
        await SeedKanji(Characters[0], 2);
        await SeedKanji(Characters[1], 3);
        await SetKanjiState(Characters[0], "forget-add");
        await SetKanjiState(Characters[1], "forget-add");

        var body = await Json(await Send(HttpMethod.Post, "/api/srs/kanji/archive/restore",
                                         new { characters = new[] { Characters[0], Characters[2] } }));

        body.GetProperty("restored").GetInt32().Should().Be(1);
        body.GetProperty("skipped").GetInt32().Should().Be(1);
        var results = body.GetProperty("results").EnumerateArray().ToList();
        results.Single(r => r.GetProperty("character").GetString() == Characters[0]).GetProperty("reviewsRestored").GetInt32().Should().Be(2);
        results.Single(r => r.GetProperty("character").GetString() == Characters[2]).GetProperty("error").GetString().Should().Be("Not in the archive");

        (await LiveCard(CardType.Kanji, Characters[0]))!.ReviewLogs.Should().HaveCount(2);
        (await LiveCard(CardType.Kanji, Characters[1])).Should().BeNull();
        (await Archives(CardType.Kanji)).Should().ContainSingle(a => a.KanjiCharacter == Characters[1]);
    }

    [Fact]
    public async Task ExplicitRestoreOfEverything_EmptiesTheArchive()
    {
        await SeedKanji(Characters[0], 2);
        await SeedKanji(Characters[1], 3);
        await SetKanjiState(Characters[0], "forget-add");
        await SetKanjiState(Characters[1], "forget-add");

        var body = await Json(await Send(HttpMethod.Post, "/api/srs/kanji/archive/restore", new { all = true }));

        body.GetProperty("restored").GetInt32().Should().Be(2);
        body.GetProperty("remaining").GetInt32().Should().Be(0);
        (await Archives(CardType.Kanji)).Should().BeEmpty();
    }

    [Fact]
    public async Task ExplicitRestore_RejectsAnEmptyOrInvalidRequest()
    {
        (await Send(HttpMethod.Post, "/api/srs/kanji/archive/restore", new { characters = Array.Empty<string>() }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(HttpMethod.Post, "/api/srs/kanji/archive/restore", new { characters = new[] { "ab" } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PermanentDelete_DropsOnlyTheListedKanjiThenEverythingElse()
    {
        await SeedKanji(Characters[0], 2);
        await SeedKanji(Characters[1], 3);
        await SetKanjiState(Characters[0], "forget-add");
        await SetKanjiState(Characters[1], "forget-add");

        var first = await Json(await Send(HttpMethod.Delete, "/api/srs/kanji/archive", new { characters = new[] { Characters[0] } }));
        first.GetProperty("removed").GetInt32().Should().Be(1);
        (await Archives(CardType.Kanji)).Should().ContainSingle(a => a.KanjiCharacter == Characters[1]);

        var rest = await Json(await Send(HttpMethod.Delete, "/api/srs/kanji/archive", new { }));
        rest.GetProperty("removed").GetInt32().Should().Be(1);
        (await Archives(CardType.Kanji)).Should().BeEmpty();
    }

    [Fact]
    public async Task PermanentDelete_IsScopedToTheCurrentUser()
    {
        await SeedKanji(Characters[0], 2);
        await SetKanjiState(Characters[0], "forget-add");

        var body = await Json(await Send(HttpMethod.Delete, "/api/srs/kanji/archive", new { }, TestUsers.UserB));

        body.GetProperty("removed").GetInt32().Should().Be(0);
        (await Archives(CardType.Kanji)).Should().ContainSingle();
    }

    [Fact]
    public async Task WordForgetAndRestore_BehaveAsBefore()
    {
        await SeedWord(5);

        await Json(await Send(HttpMethod.Post, "/api/srs/set-vocabulary-state", new { wordId = WordId, readingIndex = 0, state = "forget-add" }));

        var archives = await Archives(CardType.Word);
        archives.Should().ContainSingle();
        archives[0].WordId.Should().Be(WordId);
        archives[0].KanjiCharacter.Should().BeNull();
        archives[0].Reason.Should().Be(CardArchiveReason.Forget);
        archives[0].ReviewCount.Should().Be(5);
        (await LiveCard(CardType.Word)).Should().BeNull();

        await Json(await Send(HttpMethod.Post, "/api/srs/set-vocabulary-state", new { wordId = WordId, readingIndex = 0, state = "blacklist-add" }));
        (await LiveCard(CardType.Word))!.ReviewLogs.Should().BeEmpty();
        (await Archives(CardType.Word)).Should().ContainSingle();

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            await userDb.FsrsCards.ExecuteDeleteAsync();
        }

        var restore = await Json(await Send(HttpMethod.Post, "/api/user/vocabulary/archive/restore",
                                            new { forms = new[] { new { wordId = WordId, readingIndex = 0 } } }));

        restore.GetProperty("restored").GetInt32().Should().Be(1);
        (await Archives(CardType.Word)).Should().BeEmpty();
        var card = await LiveCard(CardType.Word);
        card!.ReviewLogs.Should().HaveCount(5);
        card.State.Should().Be(FsrsState.Review);
    }

    [Fact]
    public async Task ArchivingAWordAndAKanjiTogether_WritesOneRowOfEachType()
    {
        await SeedWord(2);
        await SeedKanji(Characters[0], 3);

        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var cards = await userDb.FsrsCards.Where(c => c.UserId == TestUsers.UserA).ToListAsync();

            await CardArchiveService.ArchiveCardsAsync(userDb, TestUsers.UserA, cards, CardArchiveReason.Forget);
            await userDb.SaveChangesAsync();
        }

        var word = await Archives(CardType.Word);
        var kanji = await Archives(CardType.Kanji);
        word.Should().ContainSingle().Which.ReviewCount.Should().Be(2);
        kanji.Should().ContainSingle().Which.ReviewCount.Should().Be(3);
        kanji[0].KanjiCharacter.Should().Be(Characters[0]);
    }
}

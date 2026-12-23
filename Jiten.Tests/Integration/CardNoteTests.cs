using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Dtos;
using Jiten.Core;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class CardNoteTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private const int WordId = 9101;

    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();

        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.UserCustomMeanings.ExecuteDeleteAsync();
        await userDb.FsrsCards.ExecuteDeleteAsync();

        var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        if (await db.WordForms.AnyAsync(f => f.WordId == WordId)) return;
        db.JMDictWords.Add(new JmDictWord { WordId = WordId, PartsOfSpeech = ["v5u"] });
        db.WordForms.Add(new JmDictWordForm { WordId = WordId, ReadingIndex = 0, Text = "会う", RubyText = "会[あ]う", FormType = JmDictFormType.KanjiForm });
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> Put(string userId, object body)
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, $"/api/user/custom-meanings/{WordId}").WithUser(userId).WithJsonContent(body));

    private Task<HttpResponseMessage> DeleteMeaning()
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/user/custom-meanings/{WordId}").WithUser(TestUsers.UserA));

    private async Task<(string? Text, string? CardNote)?> Saved()
    {
        using var scope = factory.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<UserDbContext>().UserCustomMeanings.AsNoTracking().SingleOrDefaultAsync();
        return row == null ? null : (row.Text, row.CardNote);
    }

    private async Task<string?> NoteOnStudyCard(string userId)
    {
        using (var scope = factory.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.FsrsCards.Add(new FsrsCard(userId, WordId, 0, state: FsrsState.Review)
                                 {
                                     Stability = 5, Difficulty = 5, Due = DateTime.UtcNow.AddDays(-1), LastReview = DateTime.UtcNow.AddDays(-6)
                                 });
            await userDb.SaveChangesAsync();
        }

        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/srs/study-batch?limit=10").WithUser(userId));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("cards").EnumerateArray().Single().GetProperty("cardNote").GetString();
    }

    [Fact]
    public async Task StudyBatch_CarriesTheCardNoteAndNotTheMeaning()
    {
        await Put(TestUsers.UserA, new { text = "to meet", cardNote = "  not 合う  " });

        (await NoteOnStudyCard(TestUsers.UserA)).Should().Be("not 合う");
    }

    [Fact]
    public async Task StudyBatch_NeverShowsAnotherUsersNote()
    {
        await Put(TestUsers.UserA, new { cardNote = "A's note" });

        (await NoteOnStudyCard(TestUsers.UserB)).Should().BeNull();
    }

    [Fact]
    public async Task Put_ChangesOnlyTheNoteItCarries()
    {
        await Put(TestUsers.UserA, new { text = "to meet" });
        await Put(TestUsers.UserA, new { cardNote = "hint" });
        (await Saved()).Should().Be(("to meet", "hint"));

        await Put(TestUsers.UserA, new { text = "to encounter" });
        (await Saved()).Should().Be(("to encounter", "hint"));

        await Put(TestUsers.UserA, new { cardNote = "" });
        (await Saved()).Should().Be(("to encounter", (string?)null));
    }

    [Fact]
    public async Task Put_ClearingTheLastNote_RemovesTheRow()
    {
        await Put(TestUsers.UserA, new { cardNote = "hint" });

        (await Put(TestUsers.UserA, new { cardNote = " " })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Saved()).Should().BeNull();
    }

    [Fact]
    public async Task Put_RejectsATooLongCardNote()
    {
        var tooLong = new string('あ', UserCustomMeaning.CardNoteMaxLength + 1);

        (await Put(TestUsers.UserA, new { cardNote = tooLong })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await Saved()).Should().BeNull();
    }

    [Fact]
    public async Task DeletingTheMeaning_KeepsTheCardNote()
    {
        await Put(TestUsers.UserA, new { text = "to meet", cardNote = "hint" });

        (await DeleteMeaning()).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Saved()).Should().Be(((string?)null, "hint"));
        (await DeleteMeaning()).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Batch_LeavesOutWordsWithOnlyACardNote()
    {
        await Put(TestUsers.UserA, new { cardNote = "hint" });

        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/user/custom-meanings/batch")
                                               .WithUser(TestUsers.UserA).WithJsonContent(new[] { WordId }));

        (await response.Content.ReadFromJsonAsync<Dictionary<int, string>>()).Should().BeEmpty();
    }

    [Fact]
    public async Task Backup_RestoresACardNote_AndKeepsNotesItLacks()
    {
        await Put(TestUsers.UserA, new { cardNote = "backed up" });
        var export = await Export();

        await Put(TestUsers.UserA, new { text = "newer meaning", cardNote = "newer" });
        await Import(export, overwrite: false);
        (await Saved()).Should().Be(("newer meaning", "newer"));

        await Import(export, overwrite: true);
        (await Saved()).Should().Be(("newer meaning", "backed up"));

        await Put(TestUsers.UserA, new { text = "", cardNote = "" });
        (await Import(export, overwrite: false)).CustomMeaningsImported.Should().Be(1);
        (await Saved()).Should().Be(((string?)null, "backed up"));
    }

    [Fact]
    public async Task CardNote_HoldsAsMuchAsAMeaning()
    {
        var longest = new string('あ', UserCustomMeaning.TextMaxLength);

        (await Put(TestUsers.UserA, new { cardNote = longest })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Saved()).Should().Be(((string?)null, longest));
    }

    [Fact]
    public async Task Move_TurnsTheMeaningIntoACardNote_AndBack()
    {
        await Put(TestUsers.UserA, new { text = "not **合う**" });

        var listed = await Movable(TestUsers.UserA, "cardNote");
        listed.Notes.Should().ContainSingle().Which.Should().BeEquivalentTo(new { WordId, Reading = "会[あ]う", Text = "not **合う**" });

        (await Move(TestUsers.UserA, "cardNote")).Should().Equal(WordId);
        (await Saved()).Should().Be(((string?)null, "not **合う**"));

        (await Movable(TestUsers.UserA, "cardNote")).Notes.Should().BeEmpty();
        (await Movable(TestUsers.UserA, "meaning")).Notes.Should().ContainSingle();

        (await Move(TestUsers.UserA, "meaning")).Should().Equal(WordId);
        (await Saved()).Should().Be(("not **合う**", (string?)null));
    }

    [Fact]
    public async Task Move_LeavesAWordWithBothNotesAlone()
    {
        await Put(TestUsers.UserA, new { text = "to meet", cardNote = "hint" });

        var listed = await Movable(TestUsers.UserA, "cardNote");
        listed.Notes.Should().BeEmpty();
        listed.BothFilled.Should().Be(1);

        (await Move(TestUsers.UserA, "cardNote")).Should().BeEmpty();
        (await Saved()).Should().Be(("to meet", "hint"));
    }

    [Fact]
    public async Task Move_NeverTouchesAnotherUsersNotes()
    {
        await Put(TestUsers.UserA, new { text = "to meet" });

        (await Movable(TestUsers.UserB, "cardNote")).Notes.Should().BeEmpty();
        (await Move(TestUsers.UserB, "cardNote")).Should().BeEmpty();

        (await Saved()).Should().Be(("to meet", (string?)null));
    }

    private async Task<MovableWordNotesResponse> Movable(string userId, string to)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/user/custom-meanings/movable?to={to}").WithUser(userId));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<MovableWordNotesResponse>())!;
    }

    private async Task<int[]> Move(string userId, string to)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/user/custom-meanings/move")
                                               .WithUser(userId).WithJsonContent(new { to, wordIds = new[] { WordId } }));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("moved").EnumerateArray().Select(e => e.GetInt32()).ToArray();
    }

    private async Task<FsrsExportDto> Export()
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/user/vocabulary/export").WithUser(TestUsers.UserA));
        return (await response.Content.ReadFromJsonAsync<FsrsExportDto>())!;
    }

    private async Task<FsrsImportResultDto> Import(FsrsExportDto export, bool overwrite)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/user/vocabulary/import?overwrite={overwrite}")
                                               .WithUser(TestUsers.UserA)
                                               .WithJsonContent(export));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<FsrsImportResultDto>())!;
    }
}

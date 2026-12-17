using System.Net;
using System.Net.Http.Json;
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

public class KanjiNoteTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    private const string Kanji = "鬯";
    private const string OtherKanji = "麤";
    private const string NotInDictionary = "龘";

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();

        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.UserKanjiNotes.ExecuteDeleteAsync();

        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        foreach (var character in new[] { Kanji, OtherKanji })
            if (!await jitenDb.Kanjis.AnyAsync(k => k.Character == character))
                jitenDb.Kanjis.Add(new Kanji { Character = character, Meanings = ["rare"], OnReadings = ["リン"], KunReadings = ["はやし"], StrokeCount = 8 });
        await jitenDb.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> Save(string userId, string character, string? keyword, string? text)
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, $"/api/user/kanji-notes/{Uri.EscapeDataString(character)}")
                             .WithUser(userId)
                             .WithJsonContent(new { keyword, text }));

    private Task<HttpResponseMessage> Get(string userId, string character)
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/user/kanji-notes/{Uri.EscapeDataString(character)}").WithUser(userId));

    private async Task<Dictionary<string, string>> Keywords(string userId)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/user/kanji-keywords").WithUser(userId));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>())!;
    }

    private async Task<List<UserKanjiNote>> Rows()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        return await userDb.UserKanjiNotes.AsNoTracking().OrderBy(n => n.KanjiCharacter).ToListAsync();
    }

    [Fact]
    public async Task Get_WhenNone_ReturnsEmptyBody()
    {
        var response = await Get(TestUsers.UserA, Kanji);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Trim().Should().BeEmpty();
    }

    [Fact]
    public async Task Save_KeywordAndNotes_ReadsBackBoth()
    {
        (await Save(TestUsers.UserA, Kanji, "  herb   wine ", " a jar of **herbs** ")).StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await (await Get(TestUsers.UserA, Kanji)).Content.ReadFromJsonAsync<UserKanjiNoteDto>();
        dto!.Character.Should().Be(Kanji);
        dto.Keyword.Should().Be("herb wine");
        dto.Text.Should().Be("a jar of **herbs**");
    }

    [Fact]
    public async Task Save_DropsAngleBracketsFromTheKeyword()
    {
        await Save(TestUsers.UserA, Kanji, "<img src=x>wine", null);

        (await Rows()).Single().Keyword.Should().Be("img src=x wine");
    }

    [Fact]
    public async Task Save_OnlyOneField_LeavesTheOtherNull()
    {
        await Save(TestUsers.UserA, Kanji, "herb wine", null);
        await Save(TestUsers.UserA, OtherKanji, "", "three deer");

        var rows = await Rows();
        rows.Should().HaveCount(2);
        rows.Single(r => r.KanjiCharacter == Kanji).Text.Should().BeNull();
        rows.Single(r => r.KanjiCharacter == OtherKanji).Keyword.Should().BeNull();
    }

    [Fact]
    public async Task Save_Twice_UpdatesInPlace()
    {
        await Save(TestUsers.UserA, Kanji, "first", "note");
        await Save(TestUsers.UserA, Kanji, "second", null);

        var row = (await Rows()).Should().ContainSingle().Subject;
        row.Keyword.Should().Be("second");
        row.Text.Should().BeNull();
    }

    private Task<HttpResponseMessage> SaveBody(object body)
        => _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, $"/api/user/kanji-notes/{Uri.EscapeDataString(Kanji)}")
                             .WithUser(TestUsers.UserA).WithJsonContent(body));

    [Fact]
    public async Task CardNote_IsSavedApartFromTheKeywordAndNotes()
    {
        await Save(TestUsers.UserA, Kanji, "herb wine", "a jar");
        await SaveBody(new { cardNote = " not the deer one " });
        var row = (await Rows()).Single();
        (row.Keyword, row.Text, row.CardNote).Should().Be(("herb wine", "a jar", "not the deer one"));

        await Save(TestUsers.UserA, Kanji, null, null);
        row = (await Rows()).Single();
        (row.Keyword, row.Text, row.CardNote).Should().Be(((string?)null, (string?)null, "not the deer one"));

        await SaveBody(new { cardNote = "" });
        (await Rows()).Should().BeEmpty();
    }

    [Fact]
    public async Task CardNote_RejectsTooLong()
    {
        (await SaveBody(new { cardNote = new string('a', UserKanjiNote.CardNoteMaxLength + 1) })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CardNote_SurvivesABackupRestore()
    {
        await SaveBody(new { cardNote = "hint" });
        var export = (await (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/user/vocabulary/export").WithUser(TestUsers.UserA)))
                            .Content.ReadFromJsonAsync<FsrsExportDto>())!;
        await SaveBody(new { cardNote = "" });

        await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/user/vocabulary/import").WithUser(TestUsers.UserA).WithJsonContent(export));

        (await Rows()).Single().CardNote.Should().Be("hint");
    }

    [Theory]
    [InlineData(false, "mine")]
    [InlineData(true, "hint")]
    public async Task Import_MergesEachField(bool overwrite, string expectedExistingNote)
    {
        await SaveBody(new { keyword = "herb wine", text = "a jar" });
        var export = new FsrsExportDto
                     {
                         ExportDate = DateTime.UtcNow, UserId = TestUsers.UserA, TotalCards = 0, TotalReviews = 0,
                         KanjiNotes = [new UserKanjiNoteExportDto { Character = Kanji, CardNote = "hint" }]
                     };

        Task<HttpResponseMessage> Import() =>
            _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/user/vocabulary/import?overwrite={overwrite}")
                              .WithUser(TestUsers.UserA).WithJsonContent(export));

        await Import();
        var row = (await Rows()).Single();
        (row.Keyword, row.Text, row.CardNote).Should().Be(("herb wine", "a jar", "hint"));

        await SaveBody(new { cardNote = "mine" });
        await Import();
        row = (await Rows()).Single();
        (row.Keyword, row.Text, row.CardNote).Should().Be(("herb wine", "a jar", expectedExistingNote));
    }

    [Fact]
    public async Task Save_BothEmpty_RemovesTheRow()
    {
        await Save(TestUsers.UserA, Kanji, "herb wine", "note");

        var response = await Save(TestUsers.UserA, Kanji, " ", "");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        (await Rows()).Should().BeEmpty();
    }

    [Fact]
    public async Task Save_RejectsOverlongFieldsAndUnknownCharacters()
    {
        (await Save(TestUsers.UserA, Kanji, new string('a', UserKanjiNote.KeywordMaxLength + 1), null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Save(TestUsers.UserA, Kanji, null, new string('a', UserKanjiNote.TextMaxLength + 1))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Save(TestUsers.UserA, "鬯麤", "two", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Save(TestUsers.UserA, NotInDictionary, "dragons", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await Rows()).Should().BeEmpty();
    }

    [Fact]
    public async Task Keywords_ListOnlyTheCallersKeywords()
    {
        await Save(TestUsers.UserA, Kanji, "herb wine", null);
        await Save(TestUsers.UserA, OtherKanji, null, "notes only");
        await Save(TestUsers.UserB, Kanji, "sacrificial wine", null);

        (await Keywords(TestUsers.UserA)).Should().BeEquivalentTo(new Dictionary<string, string> { [Kanji] = "herb wine" });
        (await Keywords(TestUsers.UserB)).Should().BeEquivalentTo(new Dictionary<string, string> { [Kanji] = "sacrificial wine" });
    }

    [Fact]
    public async Task Unauthenticated_Returns401()
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/user/kanji-keywords"));
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Backup_RoundTripsKeywordsAndNotesWithNoCards()
    {
        await Save(TestUsers.UserA, Kanji, "herb wine", "a jar of herbs");
        await Save(TestUsers.UserA, OtherKanji, null, "three deer");

        var exportResponse = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/user/vocabulary/export").WithUser(TestUsers.UserA));
        var export = (await exportResponse.Content.ReadFromJsonAsync<FsrsExportDto>())!;
        export.KanjiNotes.Should().HaveCount(2);

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<UserDbContext>().UserKanjiNotes.ExecuteDeleteAsync();

        var importResponse = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/user/vocabulary/import?overwrite=false")
                                                     .WithUser(TestUsers.UserA)
                                                     .WithJsonContent(export));
        importResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await importResponse.Content.ReadFromJsonAsync<FsrsImportResultDto>())!;
        result.KanjiNotesImported.Should().Be(2);

        var rows = await Rows();
        rows.Single(r => r.KanjiCharacter == Kanji).Should().BeEquivalentTo(new { Keyword = "herb wine", Text = "a jar of herbs" });
        rows.Single(r => r.KanjiCharacter == OtherKanji).Should().BeEquivalentTo(new { Keyword = (string?)null, Text = "three deer" });
    }

    [Fact]
    public async Task Import_KeepsAnExistingRowUnlessOverwriting()
    {
        await Save(TestUsers.UserA, Kanji, "mine", null);
        var export = new FsrsExportDto
                     {
                         ExportDate = DateTime.UtcNow, UserId = TestUsers.UserA, TotalCards = 0, TotalReviews = 0,
                         KanjiNotes = [new UserKanjiNoteExportDto { Character = Kanji, Keyword = "from backup" }]
                     };

        Task<HttpResponseMessage> Import(bool overwrite) =>
            _client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/user/vocabulary/import?overwrite={overwrite}")
                              .WithUser(TestUsers.UserA)
                              .WithJsonContent(export));

        (await (await Import(false)).Content.ReadFromJsonAsync<FsrsImportResultDto>())!.KanjiNotesSkipped.Should().Be(1);
        (await Rows()).Single().Keyword.Should().Be("mine");

        (await (await Import(true)).Content.ReadFromJsonAsync<FsrsImportResultDto>())!.KanjiNotesImported.Should().Be(1);
        (await Rows()).Single().Keyword.Should().Be("from backup");
    }
}

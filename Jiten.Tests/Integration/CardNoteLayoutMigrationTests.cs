using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Jiten.Api.Dtos;
using Jiten.Core;
using Jiten.Core.Data.User;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class CardNoteLayoutMigrationTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private const string Headword = """{"id":"a","type":"headword"}""";
    private const string Sentence = """{"id":"b","type":"exampleSentence"}""";
    private const string Note = """{"id":"n","type":"cardNote"}""";

    private readonly HttpClient _client = factory.CreateClient();

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Store(string json)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await userDb.UserFsrsSettings.Where(s => s.UserId == TestUsers.UserA).ExecuteDeleteAsync();
        userDb.UserFsrsSettings.Add(new UserFsrsSettings { UserId = TestUsers.UserA, SettingsJson = json });
        await userDb.SaveChangesAsync();
    }

    private static string Layout(string front, string back = "")
        => $$"""{"version":1,"front":[{{front}}],"back":[{{back}}]}""";

    private async Task<StudySettingsDto> Load()
        => (await (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/srs/study-settings").WithUser(TestUsers.UserA)))
                  .Content.ReadFromJsonAsync<StudySettingsDto>())!;

    private async Task Save(StudySettingsDto settings)
        => (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/srs/study-settings").WithUser(TestUsers.UserA).WithJsonContent(settings)))
           .StatusCode.Should().Be(HttpStatusCode.OK);

    private static IEnumerable<string> Types(List<CardLayoutBlockDto> blocks) => blocks.Select(b => b.Type);

    [Fact]
    public async Task CustomLayoutAndPresets_GetTheBlockUnderTheHeadword()
    {
        await Store($$"""{"cardLayout":{{Layout($"{Headword},{Sentence}")}},"cardLayoutPresets":[{"name":"Mine","layout":{{Layout(Sentence, Headword)}}}]}""");

        var settings = await Load();

        Types(settings.CardLayout!.Front).Should().Equal("headword", "cardNote", "exampleSentence");
        Types(settings.CardLayoutPresets!.Single().Layout.Front).Should().Equal("exampleSentence", "cardNote");
    }

    [Fact]
    public async Task RemovingTheBlock_KeepsItRemoved()
    {
        await Store($$"""{"cardLayout":{{Layout(Headword)}}}""");
        var settings = await Load();
        settings.CardLayout!.Front.RemoveAll(b => b.Type == "cardNote");

        await Save(settings);

        Types((await Load()).CardLayout!.Front).Should().Equal("headword");
    }

    /// <summary>A client that omits the layout keeps the stored one, which must not be stamped current without the block.</summary>
    [Fact]
    public async Task SavingWithoutALayout_StillMigratesTheStoredOne()
    {
        await Store($$"""{"cardLayout":{{Layout(Headword)}}}""");

        await Save(new StudySettingsDto());

        Types((await Load()).CardLayout!.Front).Should().Equal("headword", "cardNote");
    }

    [Fact]
    public async Task LayoutsThatNeedNothing_AreLeftAlone()
    {
        await Store($$"""{"cardLayout":{{Layout(Headword, Note)}}}""");
        Types((await Load()).CardLayout!.Front).Should().Equal("headword");

        await Store($$"""{"cardLayout":{{Layout("")}}}""");
        (await Load()).CardLayout!.Front.Should().BeEmpty();

        await Store("{}");
        (await Load()).CardLayout.Should().BeNull();
    }

    [Fact]
    public async Task AFullFront_LosesNoBlock()
    {
        await Store($$"""{"cardLayout":{{Layout(string.Join(",", Enumerable.Repeat(Headword, 30)))}}}""");

        (await Load()).CardLayout!.Front.Should().HaveCount(30).And.OnlyContain(b => b.Type == "headword");
    }
}

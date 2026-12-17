using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Jiten.Api.Dtos;
using Jiten.Core;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class AudioSettingsTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private const string Route = "/api/user/settings/audio";

    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        userDb.UserSettings.RemoveRange(userDb.UserSettings);
        await userDb.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpResponseMessage> PutJson(string userId, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, Route).WithUser(userId);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> Put(string userId, AudioSettingsDto body) =>
        await _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, Route).WithUser(userId).WithJsonContent(body));

    private async Task<AudioSettingsDto> Get(string userId)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, Route).WithUser(userId));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<AudioSettingsDto>())!;
    }

    [Fact]
    public async Task Unauthenticated_Returns401()
    {
        (await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, Route))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var put = new HttpRequestMessage(HttpMethod.Put, Route).WithJsonContent(new AudioSettingsDto());
        (await _client.SendAsync(put)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_WithNothingSaved_ReportsNeverSaved()
    {
        var settings = await Get(TestUsers.UserA);

        settings.UpdatedAt.Should().Be(0);
        settings.TtsVoice.Should().BeNull();
        settings.TtsWordVoices.Should().BeNull();
        settings.TtsSentenceVoices.Should().BeNull();
    }

    [Fact]
    public async Task Put_ThenGet_RoundTrips()
    {
        var response = await Put(TestUsers.UserA, new AudioSettingsDto
        {
            TtsVoice = "male",
            TtsWordVoices = ["f08", "m06"],
            TtsSentenceVoices = ["system"],
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var settings = await Get(TestUsers.UserA);
        settings.UpdatedAt.Should().BeGreaterThan(0);
        settings.TtsVoice.Should().Be("male");
        settings.TtsWordVoices.Should().Equal("f08", "m06");
        settings.TtsSentenceVoices.Should().Equal("system");
    }

    [Fact]
    public async Task Put_WithNullSets_StillCountsAsSaved()
    {
        (await Put(TestUsers.UserA, new AudioSettingsDto { TtsVoice = "female" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var settings = await Get(TestUsers.UserA);
        settings.UpdatedAt.Should().BeGreaterThan(0);
        settings.TtsWordVoices.Should().BeNull();
    }

    [Fact]
    public async Task Put_AcceptsOnlyWellFormedVoiceSets()
    {
        var cases = new (string Json, bool Accepted)[]
        {
            ("""["f08"]""", true),
            ("""["f08","m06","female2","a_b-c9"]""", true),
            ("""["F08"]""", false),
            ("""["system"]""", true),
            ("""["system","f08"]""", false),
            ("""["f08","system"]""", false),
            ("""[]""", false),
            ("""["f08","f08"]""", false),
            ("""["f08",3]""", false),
            ("""["f.08"]""", false),
            ("""[""]""", false),
            ("""["abcdefghijklmnopqrstuvwxyz0123456"]""", false),
            ("""["abcdefghijklmnopqrstuvwxyz012345"]""", true),
            ("""["f08",null]""", false),
            ("\"f08\"", false),
        };

        foreach (var (json, accepted) in cases)
        {
            var expected = accepted ? HttpStatusCode.OK : HttpStatusCode.BadRequest;
            (await PutJson(TestUsers.UserA, $$"""{"ttsWordVoices":{{json}}}""")).StatusCode.Should().Be(expected, json);
            (await PutJson(TestUsers.UserA, $$"""{"ttsSentenceVoices":{{json}}}""")).StatusCode.Should().Be(expected, json);
        }
    }

    [Fact]
    public async Task Put_RejectedRequest_KeepsWhatWasSaved()
    {
        await Put(TestUsers.UserA, new AudioSettingsDto { TtsWordVoices = ["f08"] });

        var rejected = await Put(TestUsers.UserA, new AudioSettingsDto { TtsWordVoices = ["m06"], TtsSentenceVoices = ["system", "f08"] });
        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await Get(TestUsers.UserA)).TtsWordVoices.Should().Equal("f08");
    }

    [Fact]
    public async Task Put_CapsVoiceSetsAtThirty()
    {
        var thirty = Enumerable.Range(0, 30).Select(i => $"v{i}").ToList();
        var thirtyOne = Enumerable.Range(0, 31).Select(i => $"v{i}").ToList();

        (await Put(TestUsers.UserA, new AudioSettingsDto { TtsWordVoices = thirty })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Put(TestUsers.UserA, new AudioSettingsDto { TtsWordVoices = thirtyOne })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Put_RejectsUnknownLegacyVoice()
    {
        (await Put(TestUsers.UserA, new AudioSettingsDto { TtsVoice = "robot" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Settings_AreScopedToTheirOwner()
    {
        await Put(TestUsers.UserA, new AudioSettingsDto { TtsWordVoices = ["f08"] });

        (await Get(TestUsers.UserB)).UpdatedAt.Should().Be(0);
    }

    [Fact]
    public async Task Put_LeavesDisplayProfilesUntouched()
    {
        var profile = new DisplayProfileUpsertRequest { Name = "Desk" };
        await _client.SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/user/settings/display-profiles/desk").WithUser(TestUsers.UserA).WithJsonContent(profile));

        await Put(TestUsers.UserA, new AudioSettingsDto { TtsWordVoices = ["f08"] });

        var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/user/settings/display-profiles").WithUser(TestUsers.UserA));
        (await response.Content.ReadFromJsonAsync<DisplayProfilesDto>())!.Profiles.Should().ContainSingle(p => p.Id == "desk");
    }
}

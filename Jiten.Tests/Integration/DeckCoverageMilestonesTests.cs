using System.Net;
using System.Text.Json;
using FluentAssertions;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

public class DeckCoverageMilestonesTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<JsonElement> GetDetailAsync(int deckId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/media-deck/{deckId}/detail");
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").Clone();
    }

    [Fact]
    public async Task Detail_TopLevelDeck_CarriesCoverageMilestones()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.Decks.Add(new Deck { DeckId = 1, OriginalTitle = "Parent", MediaType = MediaType.Manga, Difficulty = 1.0f });
            await db.SaveChangesAsync();
            db.Decks.Add(new Deck { DeckId = 2, ParentDeckId = 1, OriginalTitle = "Volume 1", MediaType = MediaType.Manga, Difficulty = 1.0f });
            db.DeckStats.AddRange(
                new DeckStats { DeckId = 1, CoverageSamplesJson = "[[1,10],[980,80],[2412,90],[7342,100]]" },
                new DeckStats { DeckId = 2, CoverageSamplesJson = "[[1,10],[500,80],[900,90],[2000,100]]" });
            await db.SaveChangesAsync();
        }

        var parent = await GetDetailAsync(1);
        var milestones = parent.GetProperty("coverageMilestones");
        milestones.GetProperty("80").GetInt32().Should().BeCloseTo(980, 1);
        milestones.GetProperty("90").GetInt32().Should().BeCloseTo(2412, 1);

        var volume = await GetDetailAsync(2);
        volume.GetProperty("coverageMilestones").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Detail_DeckWithoutStats_HasNoMilestones()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
            db.Decks.Add(new Deck { DeckId = 1, OriginalTitle = "Parent", MediaType = MediaType.Manga, Difficulty = 1.0f });
            await db.SaveChangesAsync();
        }

        var detail = await GetDetailAsync(1);
        detail.GetProperty("coverageMilestones").ValueKind.Should().Be(JsonValueKind.Null);
    }
}

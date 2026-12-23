using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Jiten.Parser.Tests.Integration;

/// <summary>
/// Words 1 and 2 are homographs with very different ranks, word 1 also has a second form, and word 3 carries a
/// site-wide rank without ever having been observed. Only word 2 appears in Anime.
/// </summary>
public class BatchFrequencyRanksTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        await factory.ResetDatabaseAsync();

        using var scope = factory.Services.CreateScope();
        var jitenDb = scope.ServiceProvider.GetRequiredService<JitenDbContext>();
        await jitenDb.WordFormFrequenciesByType.ExecuteDeleteAsync();
        await jitenDb.WordFormFrequencies.ExecuteDeleteAsync();
        await jitenDb.WordForms.ExecuteDeleteAsync();
        await jitenDb.Definitions.ExecuteDeleteAsync();
        await jitenDb.JMDictWords.ExecuteDeleteAsync();

        foreach (var (wordId, readingIndex, text, rank, usedIn) in new (int, short, string, int, int)[]
                 {
                     (1, 0, "いる", 35, 100), (1, 1, "居る", 900, 40), (2, 0, "いる", 167_824, 2), (3, 0, "ほげる", 200_000, 0)
                 })
        {
            if (readingIndex == 0)
                jitenDb.JMDictWords.Add(new JmDictWord { WordId = wordId, PartsOfSpeech = ["v1"] });
            jitenDb.WordForms.Add(new JmDictWordForm
            {
                WordId = wordId, ReadingIndex = readingIndex, Text = text, RubyText = text,
                FormType = readingIndex == 0 ? JmDictFormType.KanaForm : JmDictFormType.KanjiForm
            });
            jitenDb.WordFormFrequencies.Add(new JmDictWordFormFrequency
            {
                WordId = wordId, ReadingIndex = readingIndex, FrequencyRank = rank, UsedInMediaAmount = usedIn
            });
        }

        jitenDb.WordFormFrequenciesByType.Add(new JmDictWordFormFrequencyByType
        {
            MediaType = MediaType.Anime, WordId = 2, ReadingIndex = 0, FrequencyRank = 12, UsedInMediaAmount = 2
        });
        await jitenDb.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> Post(object body, string? userId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/vocabulary/frequency-ranks").WithJsonContent(body);
        return _client.SendAsync(userId == null ? request : request.WithUser(userId));
    }

    private static object ListRequest(long listId) => new { words = new[] { new[] { 1, 0 }, [2, 0], [1, 1] }, frequencyListId = listId };

    /// <summary>A list owned by UserA ranking word 2 first and word 1's second form next.</summary>
    private async Task<long> SeedList(bool isSaved = true, bool withBlob = true)
    {
        using var scope = factory.Services.CreateScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        var list = new UserFrequencyList
        {
            UserId = TestUsers.UserA, Name = "My list", IsSaved = isSaved, Status = FrequencyListStatus.Ready,
            RankedWordsBlob = withBlob ? FrequencyListBlobPacker.Pack([(2, 0), (1, 1)]) : null,
            BlobGeneratedAt = withBlob ? DateTime.UtcNow : null
        };
        userDb.UserFrequencyLists.Add(list);
        await userDb.SaveChangesAsync();
        return list.Id;
    }

    private async Task<int[]> Ranks(object body, string? userId = null)
    {
        var response = await Post(body, userId);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("ranks").EnumerateArray().Select(r => r.GetInt32()).ToArray();
    }

    [Fact]
    public async Task Homographs_KeepTheirOwnRanks_InRequestOrder()
    {
        var ranks = await Ranks(new { words = new[] { new[] { 2, 0 }, [1, 1], [1, 0], [2, 0] } });

        ranks.Should().Equal(167_824, 900, 35, 167_824);
    }

    [Fact]
    public async Task UnobservedAndUnknownForms_HaveNoRank()
    {
        var ranks = await Ranks(new { words = new[] { new[] { 3, 0 }, [999, 0], [1, 7], [1, 0] } });

        ranks.Should().Equal(0, 0, 0, 35);
    }

    [Fact]
    public async Task MediaType_UsesThatRanking_WithoutFallingBackToGlobal()
    {
        var ranks = await Ranks(new { words = new[] { new[] { 1, 0 }, [2, 0] }, mediaType = (int)MediaType.Anime });

        ranks.Should().Equal(0, 12);
    }

    [Fact]
    public async Task FrequencyList_RanksItsOwnersWords()
    {
        var listId = await SeedList();

        (await Ranks(ListRequest(listId), TestUsers.UserA)).Should().Equal(0, 1, 2);
    }

    [Fact]
    public async Task FrequencyList_OfAnotherUser_LooksTheSameAsAMissingOne()
    {
        var listId = await SeedList();

        var foreign = await Post(ListRequest(listId), TestUsers.UserB);
        var missing = await Post(ListRequest(listId + 1000), TestUsers.UserB);

        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await foreign.Content.ReadAsStringAsync()).Should().Be(await missing.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false, true, HttpStatusCode.NotFound)]
    [InlineData(true, false, HttpStatusCode.Conflict)]
    public async Task FrequencyList_UnsavedOrStillPreparing_IsRejected(bool isSaved, bool withBlob, HttpStatusCode expected)
    {
        var listId = await SeedList(isSaved, withBlob);

        (await Post(ListRequest(listId), TestUsers.UserA)).StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task FrequencyList_RequiresAuthentication()
    {
        var listId = await SeedList();

        (await Post(ListRequest(listId))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task FrequencyListAndMediaType_Together_AreRejected()
    {
        var listId = await SeedList();
        var body = new { words = new[] { new[] { 1, 0 } }, mediaType = (int)MediaType.Anime, frequencyListId = listId };

        (await Post(body, TestUsers.UserA)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    public static TheoryData<object> InvalidRequests => new()
    {
        new { words = Array.Empty<int[]>() },
        new { words = new[] { new[] { 1 } } },
        new { words = new[] { new[] { 1, 0, 0 } } },
        new { words = new[] { new[] { 1, -1 } } },
        new { words = new[] { new[] { 1, 65_536 } } },
        new { words = new int[]?[] { null } },
        new { words = new[] { new[] { 1, 0 } }, mediaType = 9999 },
        new { words = Enumerable.Repeat(new[] { 1, 0 }, 10_001).ToArray() }
    };

    [Theory]
    [MemberData(nameof(InvalidRequests), DisableDiscoveryEnumeration = true)]
    public async Task InvalidRequest_IsRejected(object body)
    {
        (await Post(body)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}

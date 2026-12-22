using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Jiten.Parser.Tests.Integration.Infrastructure;

namespace Jiten.Parser.Tests.Integration;

public class StudyDeckImportFileTests(JitenWebApplicationFactory factory)
    : IClassFixture<JitenWebApplicationFactory>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    public Task InitializeAsync() => factory.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<string?> UploadRejected(string fileName, byte[] content)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/srs/study-decks/import/preview").WithUser(TestUsers.UserA);
        request.Content = new MultipartFormDataContent { { new ByteArrayContent(content), "file", fileName } };

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        return await response.Content.ReadFromJsonAsync<string>();
    }

    [Fact]
    public async Task Preview_ExplainsUnsupportedEncoding() =>
        (await UploadRejected("words.csv", [0xFF, 0xFF, 0x80, 0xFF])).Should().Contain("UTF-8");

    [Fact]
    public async Task Preview_ExplainsFileWithoutWords() =>
        (await UploadRejected("words.csv", "\n\n"u8.ToArray())).Should().Be("No words found in this file.");

    [Fact]
    public async Task Preview_ExplainsDamagedEpub() =>
        (await UploadRejected("book.epub", "not a zip"u8.ToArray())).Should().StartWith("No text found in this file.");

    [Fact]
    public async Task Preview_ExplainsDamagedSubtitles() =>
        (await UploadRejected("episode.srt", Encoding.UTF8.GetBytes("字幕ではない"))).Should().NotBeNullOrEmpty();
}

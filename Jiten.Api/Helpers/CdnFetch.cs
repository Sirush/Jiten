namespace Jiten.Api.Helpers;

public static class CdnFetch
{
    /// <summary>Reads through the pull zone, so a cached copy may answer; null when the CDN has no file at the URL.</summary>
    public static async Task<byte[]?> GetFileOrNullAsync(this IHttpClientFactory httpClientFactory, string url, CancellationToken ct)
    {
        using var client = httpClientFactory.CreateClient();
        using var response = await client.GetAsync(url, ct);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(ct) : null;
    }
}

namespace Jiten.Api.Helpers;

public static class StreamExtensions
{
    /// <summary>Reads until <paramref name="count"/> bytes or the end of the stream, whichever comes first.</summary>
    public static async Task<byte[]> ReadUpToAsync(this Stream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        var read = await stream.ReadAtLeastAsync(buffer, count, throwOnEndOfStream: false, ct);
        return read == count ? buffer : buffer[..read];
    }

    /// <summary>Reads at most <paramref name="max"/> + 1 bytes; a result longer than <paramref name="max"/> means the body was over it.</summary>
    public static Task<byte[]> ReadBodyUpToAsync(this HttpRequest request, int max, CancellationToken ct) =>
        request.Body.ReadUpToAsync((int)Math.Min(request.ContentLength ?? max + 1L, max + 1L), ct);
}

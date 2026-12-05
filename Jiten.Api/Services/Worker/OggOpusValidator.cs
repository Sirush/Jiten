using System.Buffers.Binary;

namespace Jiten.Api.Services.Worker;

public static class OggOpusValidator
{
    private const int PageHeaderSize = 27;
    private const double OpusGranuleRate = 48000;

    public static bool TryGetDuration(ReadOnlySpan<byte> data, out double seconds, out string? error)
    {
        seconds = 0;
        if (!IsPageStart(data, 0)) return Fail("Not an Ogg stream", out error);
        if ((data[5] & 0x02) == 0) return Fail("First page is not a stream start", out error);

        var segments = data[26];
        var payloadStart = PageHeaderSize + segments;
        if (data.Length < payloadStart) return Fail("Truncated first page", out error);

        var payloadLength = 0;
        for (var i = 0; i < segments; i++) payloadLength += data[PageHeaderSize + i];
        if (payloadLength < 19 || data.Length < payloadStart + payloadLength) return Fail("Truncated Opus header", out error);

        var head = data.Slice(payloadStart, payloadLength);
        if (!head[..8].SequenceEqual("OpusHead"u8)) return Fail("Not an Opus stream", out error);
        if (head[8] >= 16) return Fail("Unsupported Opus version", out error);
        if (head[9] == 0) return Fail("Opus header has no channels", out error);
        var preSkip = BinaryPrimitives.ReadUInt16LittleEndian(head[10..]);

        var lastPage = -1;
        for (var i = data.Length - PageHeaderSize; i > 0; i--)
        {
            if (!IsPageStart(data, i)) continue;
            lastPage = i;
            break;
        }
        if (lastPage < 0) return Fail("No audio pages", out error);

        var granule = BinaryPrimitives.ReadInt64LittleEndian(data[(lastPage + 6)..]);
        if (granule <= preSkip) return Fail("No audio samples", out error);

        seconds = (granule - preSkip) / OpusGranuleRate;
        error = null;
        return true;
    }

    private static bool IsPageStart(ReadOnlySpan<byte> data, int offset) =>
        data.Length - offset >= PageHeaderSize && data.Slice(offset, 4).SequenceEqual("OggS"u8) && data[offset + 4] == 0;

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }
}

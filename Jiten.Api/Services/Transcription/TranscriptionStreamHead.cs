using System.Buffers.Binary;

namespace Jiten.Api.Services.Transcription;

public static class TranscriptionStreamHead
{
    private static ReadOnlySpan<byte> WebmSignature => [0x1A, 0x45, 0xDF, 0xA3];
    private static ReadOnlySpan<byte> WebmCluster => [0x1F, 0x43, 0xB6, 0x75];

    /// <summary>Length of what precedes the first media segment of a WebM or fragmented MP4 file; -1 when the bytes do not hold that whole head.</summary>
    public static int InitLength(ReadOnlySpan<byte> head) =>
        head.StartsWith(WebmSignature) ? head.IndexOf(WebmCluster) : Mp4InitLength(head);

    private static int Mp4InitLength(ReadOnlySpan<byte> head)
    {
        var position = 0;
        while (position + 8 <= head.Length)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(head[position..]);
            var type = head.Slice(position + 4, 4);
            if (position == 0 && !type.SequenceEqual("ftyp"u8)) return -1;
            if (size == 1)
            {
                if (position + 16 > head.Length) return -1;
                size = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(head[(position + 8)..]), int.MaxValue);
            }

            if (size < 8 || position + size > head.Length) return -1;
            position += (int)size;
            if (!type.SequenceEqual("moov"u8)) continue;

            var unfragmented = position + 8 <= head.Length && head.Slice(position + 4, 4).SequenceEqual("mdat"u8);
            return unfragmented ? -1 : position;
        }

        return -1;
    }
}

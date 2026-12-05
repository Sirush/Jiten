using System.Buffers.Binary;

namespace Jiten.Api.Services.UserVoices;

public static class WavInspector
{
    public const int SampleRate = 48000;
    private const int BytesPerSecond = SampleRate * 2;
    private const int HeaderBytes = 44;

    /// <summary>Accepts only what the browser is asked to send (16-bit PCM, mono, 48 kHz); anything else is refused, not converted.</summary>
    public static bool TryGetDuration(ReadOnlySpan<byte> wav, out double seconds, out string error)
    {
        seconds = 0;
        if (!TryLocateData(wav, out _, out var size, out error)) return false;
        seconds = size / (double)BytesPerSecond;
        return true;
    }

    public static byte[] Concatenate(IReadOnlyList<byte[]> recordings)
    {
        var parts = new List<(byte[] Wav, int Offset, int Size)>();
        foreach (var wav in recordings)
        {
            if (TryLocateData(wav, out var offset, out var size, out _)) parts.Add((wav, offset, size));
        }

        var total = parts.Sum(p => p.Size);
        var result = new byte[HeaderBytes + total];
        var span = result.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + total);
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], BytesPerSecond);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], total);

        var position = HeaderBytes;
        foreach (var (wav, offset, size) in parts)
        {
            wav.AsSpan(offset, size).CopyTo(span[position..]);
            position += size;
        }

        return result;
    }

    private static bool TryLocateData(ReadOnlySpan<byte> wav, out int dataOffset, out int dataSize, out string error)
    {
        dataOffset = 0;
        dataSize = 0;
        error = "";
        if (wav.Length < 12 || !wav[..4].SequenceEqual("RIFF"u8) || !wav.Slice(8, 4).SequenceEqual("WAVE"u8))
            return Fail("Not a WAV file", out error);

        var formatSeen = false;
        var offset = 12;
        while (offset + 8 <= wav.Length)
        {
            var id = wav.Slice(offset, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(wav.Slice(offset + 4, 4));
            var body = offset + 8;
            if (size > (uint)(wav.Length - body)) return Fail("Truncated WAV file", out error);

            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16) return Fail("Unreadable WAV format", out error);
                var format = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(body, 2));
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(body + 2, 2));
                var rate = BinaryPrimitives.ReadUInt32LittleEndian(wav.Slice(body + 4, 4));
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(wav.Slice(body + 14, 2));
                if (format != 1 || channels != 1 || rate != SampleRate || bits != 16)
                    return Fail("Audio must be 16-bit mono PCM at 48 kHz", out error);
                formatSeen = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!formatSeen) return Fail("WAV data came before its format", out error);
                dataOffset = body;
                dataSize = (int)size;
                return true;
            }

            offset = body + (int)size + (int)(size & 1);
        }

        return Fail("WAV file has no audio", out error);
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

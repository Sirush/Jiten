using System.Text;
using FluentAssertions;
using Jiten.Api.Services.Transcription;
using Xunit;

namespace Jiten.Tests;

public class TranscriptionStreamHeadTests
{
    private static readonly byte[] StreamHead = [0x1A, 0x45, 0xDF, 0xA3, 9, 9, 0x1F, 0x43, 0xB6, 0x75, 1, 1, 1, 1, 1, 1];

    [Fact]
    public void StreamHead_IsFoundInWebmAndFragmentedMp4()
    {
        static byte[] Box(string type, int size) =>
            [0, 0, 0, (byte)size, .. Encoding.ASCII.GetBytes(type), .. new byte[size - 8]];

        TranscriptionStreamHead.InitLength(StreamHead).Should().Be(6);
        TranscriptionStreamHead.InitLength(StreamHead.AsSpan(0, 8)).Should().Be(-1);
        TranscriptionStreamHead.InitLength([.. Box("ftyp", 12), .. Box("moov", 20), .. Box("sidx", 16), .. Box("moof", 16)]).Should().Be(32);
        TranscriptionStreamHead.InitLength([.. Box("ftyp", 12), .. Box("moov", 20), .. Box("mdat", 16)]).Should().Be(-1);
        TranscriptionStreamHead.InitLength([.. Box("ftyp", 12), .. Box("moov", 20)[..10]]).Should().Be(-1);
    }
}

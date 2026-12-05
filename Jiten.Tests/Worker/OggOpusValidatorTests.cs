using System.Text;
using FluentAssertions;
using Jiten.Api.Services.Worker;

namespace Jiten.Tests.Worker;

public class OggOpusValidatorTests
{
    [Fact]
    public void ValidClip_ReportsItsDuration()
    {
        var clip = TestOpus.Create(1.5);

        OggOpusValidator.TryGetDuration(clip, out var seconds, out var error).Should().BeTrue(error);
        seconds.Should().BeApproximately(1.5, 0.05);
    }

    [Fact]
    public void ShortSilentClip_IsAccepted()
    {
        var clip = TestOpus.Create(0.37, sampleRate: 48000, silent: true);
        var service = WorkerTestServices.CreateSpeechService(new WorkerOptions());

        OggOpusValidator.TryGetDuration(clip, out var seconds, out var error).Should().BeTrue(error);
        seconds.Should().BeApproximately(0.37, 0.03);
        service.Validate(clip, "stub-1").Should().BeNull();
    }

    [Fact]
    public void RandomBytes_AreRejected()
    {
        var bytes = new byte[4000];
        new Random(1).NextBytes(bytes);

        OggOpusValidator.TryGetDuration(bytes, out _, out var error).Should().BeFalse();
        error.Should().Be("Not an Ogg stream");
    }

    [Fact]
    public void OggWithAnotherCodec_IsRejected()
    {
        var clip = TestOpus.Create(0.5);
        var payloadStart = 27 + clip[26];
        Encoding.ASCII.GetBytes("VorbHead").CopyTo(clip, payloadStart);

        OggOpusValidator.TryGetDuration(clip, out _, out var error).Should().BeFalse();
        error.Should().Be("Not an Opus stream");
    }

    [Fact]
    public void TruncatedHeader_IsRejected()
    {
        var clip = TestOpus.Create(0.5);

        OggOpusValidator.TryGetDuration(clip.AsSpan(0, 30), out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Validate_RejectsClipsOverTheDurationCap()
    {
        var service = WorkerTestServices.CreateSpeechService(new WorkerOptions { MaxClipSeconds = 2 });

        service.Validate(TestOpus.Create(3), "r1").Should().Be("Clip too long");
        service.Validate(TestOpus.Create(1), "r1").Should().BeNull();
    }

    [Fact]
    public void Validate_RejectsOversizedOrUnversionedResults()
    {
        var service = WorkerTestServices.CreateSpeechService(new WorkerOptions { MaxResultBytes = 100 });
        var clip = TestOpus.Create(1);

        service.Validate(clip, "r1").Should().Be("Result too large");
        service.Validate(clip, null).Should().Be("Missing recipe version");
        service.Validate(clip, new string('x', 65)).Should().Be("Recipe version too long");
    }
}

using Concentus;
using Concentus.Enums;
using Concentus.Oggfile;

namespace Jiten.Tests.Worker;

public static class TestOpus
{
    public static byte[] Create(double seconds, int sampleRate = 24000, bool silent = false)
    {
        var samples = new short[(int)(seconds * sampleRate)];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = silent ? (short)0 : (short)(Math.Sin(2 * Math.PI * 440 * i / sampleRate) * 8000);

        using var ms = new MemoryStream();
        var encoder = OpusCodecFactory.CreateEncoder(sampleRate, 1, OpusApplication.OPUS_APPLICATION_AUDIO);
        var ogg = new OpusOggWriteStream(encoder, ms);
        ogg.WriteSamples(samples, 0, samples.Length);
        ogg.Finish();
        return ms.ToArray();
    }
}

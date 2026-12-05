using System.Text;
using Jiten.Core.Data.User;
using Jiten.Core.YouTube;

namespace Jiten.Api.Services.Transcription;

public static class TranscriptFormats
{
    public static string Srt(IReadOnlyList<TranscriptLine> lines) =>
        YouTubeSubtitleCleaner.ToSrt(lines.Select(l => new YouTubeSubtitleCue(Milliseconds(l.Start), Milliseconds(l.End), [l.Text])));

    public static string Vtt(IReadOnlyList<TranscriptLine> lines)
    {
        var builder = new StringBuilder("WEBVTT\n\n");
        foreach (var line in lines)
        {
            builder.Append(Stamp(line.Start)).Append(" --> ").Append(Stamp(line.End)).Append('\n')
                   .Append(line.Text.Replace("-->", "->")).Append("\n\n");
        }

        return builder.ToString();
    }

    public static string Text(IReadOnlyList<TranscriptLine> lines) => string.Join('\n', lines.Select(l => l.Text)) + "\n";

    private static string Stamp(double seconds) => YouTubeSubtitleCleaner.FormatSrtTime(Milliseconds(seconds), '.');

    private static int Milliseconds(double seconds) => (int)Math.Round(Math.Max(0, seconds) * 1000);
}

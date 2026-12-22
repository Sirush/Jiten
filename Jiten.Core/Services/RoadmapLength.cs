namespace Jiten.Core.Services;

public static class RoadmapLength
{
    /// <summary>Difficulty bands a reading speed can be set for; mirrors <c>difficultyNames</c> in the web client.</summary>
    public const int SpeedBands = 6;

    /// <summary>
    /// Characters per hour assumed for read media. Mirrors the client's default reading speed; scoring stays on it so a
    /// plan does not reshuffle when the user edits that setting.
    /// </summary>
    private const double DefaultReadingSpeed = 14000.0;

    /// <summary>Band used for a title with no difficulty; mirrors <c>AVERAGE_BAND</c> in the web client.</summary>
    private const int AverageBand = 2;

    /// <summary>Hours to get through a title, 0 when its length is unknown. Timed audio wins where present; a subtitle
    /// track's character count understates a show's runtime.</summary>
    public static double Hours(int characterCount, long speechDurationMs, double difficulty = -1, IReadOnlyList<int>? speeds = null)
    {
        if (speechDurationMs > 0)
            return speechDurationMs / 3_600_000.0;
        if (characterCount <= 0)
            return 0;

        var band = difficulty < 0 ? AverageBand : Math.Min((int)difficulty, SpeedBands - 1);
        return characterCount / (speeds is { Count: SpeedBands } ? speeds[band] : DefaultReadingSpeed);
    }
}

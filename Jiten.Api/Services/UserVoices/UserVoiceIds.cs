using System.Text.RegularExpressions;

namespace Jiten.Api.Services.UserVoices;

public sealed record UserVoiceReference(int Key, int? Number, int Clips, string UserId)
{
    public int MarkNumber => Number ?? UserVoiceIds.DraftMarkNumber;
}

public static partial class UserVoiceIds
{
    /// <summary>Every user voice is leased under this one name; the worker advertises it and reads the voice from the job payload.</summary>
    public const string QueueVoice = "user";

    public const int NumberLimit = 0x7F000;

    /// <summary>Watermarked into the sample clips of a voice that is not kept yet.</summary>
    public const int DraftMarkNumber = 0;

    [GeneratedRegex("^u([1-9][0-9]{0,8})$")]
    private static partial Regex VoiceIdRegex();

    public static string Format(int key) => $"u{key}";

    public static bool TryParse(string? voice, out int key)
    {
        key = 0;
        if (voice == null) return false;
        var match = VoiceIdRegex().Match(voice);
        return match.Success && int.TryParse(match.Groups[1].ValueSpan, out key);
    }

    public static string ReferencePath(string userId, int key, int index) => $"voices/{userId}/{key}/ref-{index}.wav";
}

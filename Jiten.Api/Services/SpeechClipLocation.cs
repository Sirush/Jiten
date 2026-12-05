using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Jiten.Core.Data.Speech;

namespace Jiten.Api.Services;

public static partial class SpeechVoiceIds
{
    /// <summary>Lowercase letters, digits, hyphen and underscore only; ids are used as path and key segments.</summary>
    public const string Pattern = "^[a-z0-9_-]{1,32}$";

    [GeneratedRegex(Pattern)]
    private static partial Regex PatternRegex();

    public static bool IsValid(string? id) => id != null && PatternRegex().IsMatch(id);
}

/// <summary>Legacy, catalogue and user voice clips share one layout, so one text and voice always resolve to one file.</summary>
public static class SpeechClipLocation
{
    /// <summary>Words hash with MD5 and sentences with SHA-256, both lowercase hex; stored clips are named by these hashes.</summary>
    public static string Hash(SpeechClipKind kind, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var digest = kind == SpeechClipKind.Word ? MD5.HashData(bytes) : SHA256.HashData(bytes);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    public static char KindLetter(SpeechClipKind kind) => kind == SpeechClipKind.Word ? 'w' : 's';

    public static string CatalogPath(string voice, SpeechClipKind kind, string hash) => $"tts/{voice}/{KindLetter(kind)}/{hash}.opus";

    public static string UserVoicePath(string userId, int key, SpeechClipKind kind, string hash) =>
        $"tts/u/{userId}/{key}/{KindLetter(kind)}/{hash}.opus";
}

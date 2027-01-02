using System.Text.RegularExpressions;

namespace Jiten.Core.Jimaku;

public static class JimakuFilePattern
{
    public static readonly string[] SubtitleExtensions = [".srt", ".ass", ".ssa"];
    public static readonly string[] ArchiveExtensions = [".zip", ".rar", ".7z"];

    /// <summary>One pattern per line; a deck that covers several seasons has a line for each.</summary>
    public static string[] Lines(string? pattern) =>
        (pattern ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                 .Distinct(StringComparer.OrdinalIgnoreCase)
                                 .ToArray();

    public static string Normalise(string? pattern) => string.Join('\n', Lines(pattern));

    /// <summary>A line of wildcards alone would ingest every file of the entry</summary>
    public static bool IsValid(string? pattern) =>
        Lines(pattern) is { Length: > 0 } lines && lines.All(l => l.Replace("*", "").Trim().Length >= 2);

    public static Regex Compile(string pattern)
    {
        var alternatives = Lines(pattern).Select(l => string.Join(".*", Regex.Split(l, @"\*+").Select(Regex.Escape)));
        return new Regex($"^(?:{string.Join('|', alternatives)})$",
                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline,
                         TimeSpan.FromSeconds(1));
    }

    public static bool IsSubtitle(string fileName) => HasExtension(fileName, SubtitleExtensions);

    public static bool IsArchive(string fileName) => HasExtension(fileName, ArchiveExtensions);

    private static bool HasExtension(string fileName, string[] extensions) =>
        extensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);
}

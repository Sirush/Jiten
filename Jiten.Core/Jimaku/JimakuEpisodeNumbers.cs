using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jiten.Core.Jimaku;

public static class JimakuEpisodeNumbers
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>A decimal stands alone or carries a version or counter; in S01E02.2輪目 it opens the episode title.</summary>
    private const string Number = @"(\d{1,4}(?:\.\d(?=v\d|[話回](?!目)|[^\p{L}\p{N}]|$))?)";

    private static readonly Regex[] Anchors =
    [
        new(@"(?<![a-z0-9])s\d{1,2}[ ._-]?e" + Number + @"(?=v\d|(?![a-z0-9]))", Options),
        new(@"第\s*" + Number + @"\s*[話回]?", Options),
        new(Number + @"\s*[話回]", Options),
        new(@"(?<![a-z])(?:episode|ep|e)[ ._#]*" + Number + @"(?=v\d|(?![a-z0-9]))", Options),
        new(@"#\s*" + Number + @"(?![a-z0-9])", Options),
        new(@"\s-\s" + Number + @"(?=v\d|(?![a-z0-9]))", Options)
    ];

    private static readonly Regex SeasonMarker = new(@"(?<![a-z0-9])s(\d{1,2})(?:[ ._-]?e|\s-\s)", Options);

    /// <summary>Season written in a file name or pattern (S02E01, S2 - 01), when there is one.</summary>
    public static int? SeasonOf(string name) =>
        SeasonMarker.Match(name.Normalize(NormalizationForm.FormKC)) is { Success: true } match
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;

    /// <summary>
    /// Season of each file name. Names without a marker take the line of the pattern they match, first line being
    /// season 1, or the season of the other files when the pattern has a single line.
    /// </summary>
    public static Dictionary<string, int> ReadSeasons(string pattern, IEnumerable<string> fileNames)
    {
        var marked = fileNames.Distinct(StringComparer.Ordinal).ToDictionary(n => n, SeasonOf, StringComparer.Ordinal);
        var fallback = marked.Values.Min() ?? 1;
        var lines = JimakuFilePattern.Lines(pattern);
        var regexes = lines.Length > 1 ? lines.Select(JimakuFilePattern.Compile).ToList() : [];

        return marked.ToDictionary(x => x.Key,
                                   x => x.Value ?? (regexes.FindIndex(r => r.IsMatch(x.Key)) is >= 0 and var line ? line + 1 : fallback),
                                   StringComparer.Ordinal);
    }

    /// <summary>Single number that orders episodes across seasons; file names carry at most four episode digits.</summary>
    public static double? SortKey(int season, double? episode) => season * 10_000 + episode;

    /// <summary>
    /// Episode number of each file name, read as a set: the marker style most of the names share wins, and names
    /// with no marker fall back to the first number after the text they all start with. A lone unmarked name has
    /// no set to compare against and yields null. Decimals are for specials between episodes; when most names have one
    /// it belongs to the titles and is dropped.
    /// </summary>
    public static double?[] Detect(IReadOnlyList<string> fileNames)
    {
        var numbers = Read(fileNames);
        return numbers.Length > 1 && numbers.Count(n => n % 1 > 0) * 2 > numbers.Length
            ? numbers.Select(n => n is { } value ? Math.Floor(value) : (double?)null).ToArray()
            : numbers;
    }

    private static double?[] Read(IReadOnlyList<string> fileNames)
    {
        var names = fileNames.Select(n => Path.GetFileNameWithoutExtension(n).Normalize(NormalizationForm.FormKC)).ToList();
        if (names.Count == 0)
            return [];

        double?[]? best = null;
        var bestCount = 0;
        foreach (var anchor in Anchors)
        {
            var values = names.Select(n => Parse(anchor.Match(n))).ToArray();
            var count = values.Count(v => v != null);
            if (count > bestCount)
            {
                best = values;
                bestCount = count;
            }
        }

        if (best != null && bestCount == names.Count)
            return best;

        var positional = DetectAfterCommonPrefix(names);
        var positionalCount = positional.Count(v => v != null);
        return positionalCount > bestCount ? positional : best ?? positional;
    }

    private static double?[] DetectAfterCommonPrefix(List<string> names)
    {
        if (names.Count < 2)
            return new double?[names.Count];

        var prefix = names[0];
        foreach (var name in names)
        {
            var i = 0;
            while (i < prefix.Length && i < name.Length && prefix[i] == name[i])
                i++;
            prefix = prefix[..i];
        }

        // Episodes 40 to 49 share their first digit, which belongs to the number and not to the prefix
        var start = prefix.Length;
        while (start > 0 && char.IsAsciiDigit(prefix[start - 1]))
            start--;

        var leading = new Regex(@"\G\D{0,3}?" + Number, RegexOptions.CultureInvariant);
        return names.Select(n => Parse(leading.Match(n, start))).ToArray();
    }

    private static double? Parse(Match match) =>
        match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    public static string Format(double episode) => episode.ToString("0.#", CultureInfo.InvariantCulture);
}

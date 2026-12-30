using System.Text.RegularExpressions;
using Jiten.Core.Data.Jimaku;

namespace Jiten.Core.Jimaku;

/// <param name="Label">Provider or release group, or the pattern itself when neither can be read from the names</param>
/// <param name="Season">Season marker shared by the names (S03), when there is one</param>
/// <param name="Episodes">Files the planner accepts, those already in the deck included</param>
public sealed record JimakuFileGroup(string Pattern, string Label, string Extension, int? Season, int Episodes, int Held, int InDeck);

/// <summary>
/// Splits the files of an entry into one group per release and gives each the pattern that follows it. Candidates are
/// scored by the sync planner, so the counts match what tracking would ingest.
/// </summary>
public static class JimakuPatternSuggester
{
    private const int MaxCandidates = 60;
    private const int MaxGroups = 12;
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex[] Markers =
    [
        new(@"(?<![a-z0-9])s\d{1,2}[ ._-]?e(?<n>\d{1,4})", Options),
        new(@"\s-\s(?<n>\d{1,4})(?![0-9a-z])", Options),
        new(@"(?<![a-z])(?:episode|ep|e)[ ._#]*(?<n>\d{1,4})(?![0-9a-z])", Options),
        new(@"[#＃]\s*(?<n>\d{1,4})", Options),
        new(@"第\s*(?<n>\d{1,4})", Options)
    ];

    private static readonly Regex SeasonMarker = new(@"(?<![a-z0-9])s(?<s>\d{1,2})[ ._-]?e", Options);
    private static readonly Regex ReleaseGroup = new(@"^\[(?<g>[^\]]{2,40})\]", Options);

    private static readonly (Regex Marker, string Name)[] Providers =
    [
        (new(@"netflix|(?<![a-z])nf(?![a-z])", Options), "Netflix"),
        (new(@"amazon|(?<![a-z])amzn(?![a-z])", Options), "Amazon"),
        (new(@"disney|(?<![a-z])dsnp(?![a-z])", Options), "Disney+"),
        (new(@"crunchyroll", Options), "Crunchyroll"),
        (new(@"(?<![a-z])hulu(?![a-z])", Options), "Hulu"),
        (new(@"(?<![a-z])abema(?![a-z])", Options), "ABEMA"),
        (new(@"(?<![a-z])u-?next(?![a-z])", Options), "U-NEXT"),
        (new(@"(?<![a-z])bandai(?![a-z])", Options), "Bandai"),
        (new(@"(?<![a-z])tver(?![a-z])", Options), "TVer")
    ];

    private sealed record Candidate(string Pattern, HashSet<string> Files, int Episodes, int Held, int InDeck, DateTimeOffset Latest)
    {
        public int Score => Episodes - Held;
        public bool IsSrt => Pattern.EndsWith(".srt", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Best group first: the one the deck already uses, else the most complete.</summary>
    /// <param name="subdeckFileNames">File names of the target deck's subdecks</param>
    public static List<JimakuFileGroup> Suggest(IReadOnlyList<JimakuRemoteFile> files, IReadOnlySet<string> subdeckFileNames,
                                                int? expectedEpisodes)
    {
        var subtitles = files.Where(f => JimakuFilePattern.IsSubtitle(f.Name) && f.Name.Length <= JimakuTrackedFile.MaxFileNameLength)
                             .DistinctBy(f => f.Name, StringComparer.Ordinal)
                             .ToList();

        var candidates = CandidatePatterns(subtitles.Select(f => f.Name).ToList())
                         .Select(p => Evaluate(p, subtitles, subdeckFileNames, expectedEpisodes))
                         .Where(c => c.Episodes > 0)
                         .OrderByDescending(c => c.InDeck)
                         .ThenByDescending(c => c.Score)
                         .ThenByDescending(c => c.IsSrt)
                         .ThenByDescending(c => c.Latest)
                         .ThenByDescending(c => c.Pattern.Length)
                         .ToList();

        var covered = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<JimakuFileGroup>();
        foreach (var candidate in candidates)
        {
            // A pattern that only repeats files of better groups is the same release seen through a looser mask
            if (candidate.Files.Overlaps(covered))
                continue;

            covered.UnionWith(candidate.Files);
            groups.Add(new JimakuFileGroup(candidate.Pattern, LabelOf(candidate.Pattern), ExtensionOf(candidate.Pattern).TrimStart('.'),
                                           SeasonOf(candidate.Pattern), candidate.Episodes, candidate.Held, candidate.InDeck));
            if (groups.Count == MaxGroups)
                break;
        }

        return groups;
    }

    private static Candidate Evaluate(string pattern, List<JimakuRemoteFile> files, IReadOnlySet<string> subdeckFileNames, int? expectedEpisodes)
    {
        var regex = JimakuFilePattern.Compile(pattern);
        var matched = files.Where(f => regex.IsMatch(f.Name)).ToList();
        var inDeck = matched.Any(f => subdeckFileNames.Contains(f.Name))
            ? JimakuSyncPlanner.MatchExisting(pattern, matched, subdeckFileNames, 0)
            : [];
        var ledger = inDeck.Select(x => new JimakuLedgerEntry(x.File.Name, JimakuFileStatus.Imported, x.Episode)).ToList();
        var plan = JimakuSyncPlanner.Plan(pattern, matched, ledger, expectedEpisodes);

        return new Candidate(pattern, matched.Select(f => f.Name).ToHashSet(StringComparer.Ordinal),
                             inDeck.Count + plan.Count(d => d.Status == JimakuFileStatus.Queued),
                             plan.Count(d => d.Status == JimakuFileStatus.Held),
                             inDeck.Count,
                             matched.Select(f => f.ModifiedAt).Max() ?? DateTimeOffset.MinValue);
    }

    private static IEnumerable<string> CandidatePatterns(List<string> names)
    {
        var parts = names.Select(Split).OfType<(string Prefix, string Tail)>().ToList();
        var patterns = new List<string>();

        foreach (var release in parts.GroupBy(p => (p.Prefix, Extension: ExtensionOf(p.Tail).ToLowerInvariant())))
        {
            var tails = release.Select(p => p.Tail).ToList();
            patterns.Add($"{release.Key.Prefix}*{ExtensionOf(tails[0])}");

            foreach (var tail in tails)
            {
                var shared = tails.Where(t => !ReferenceEquals(t, tail))
                                  .Select(t => SharedEnding(tail, t))
                                  .DefaultIfEmpty(string.Empty)
                                  .MaxBy(t => t.Length)!;
                patterns.Add($"{release.Key.Prefix}*{(shared.Length > ExtensionOf(tail).Length ? shared : tail)}");
            }
        }

        return patterns.Where(JimakuFilePattern.IsValid)
                       .GroupBy(p => p, StringComparer.OrdinalIgnoreCase)
                       .OrderByDescending(g => g.Count())
                       .Select(g => g.First())
                       .Take(MaxCandidates);
    }

    private static (string Prefix, string Tail)? Split(string name)
    {
        foreach (var marker in Markers)
        {
            var number = marker.Match(name).Groups["n"];
            if (number.Success)
                return (name[..number.Index], name[(number.Index + number.Length)..]);
        }

        return null;
    }

    /// <summary>Longest common ending, cut back to a separator so two titles ending in the same letters do not leak into the pattern.</summary>
    private static string SharedEnding(string a, string b)
    {
        var length = 0;
        while (length < a.Length && length < b.Length && a[a.Length - 1 - length] == b[b.Length - 1 - length])
            length++;

        if (length == a.Length || length == b.Length)
            return a[(a.Length - length)..];

        var start = a.Length - length;
        while (start < a.Length && !IsSeparator(a[start]))
            start++;
        return a[start..];
    }

    private static bool IsSeparator(char c) => c is '.' or ' ' or '[' or '(' or '_' or '-' or '「' or '」' or '　';

    /// <summary>The language tag belongs to it: .ja.srt and .ja[cc].srt are different releases.</summary>
    private static string ExtensionOf(string name) =>
        Regex.Match(name, @"(\.[a-z]{2,3}(\[[a-z]+\])?)?\.[a-z0-9]{2,4}$", Options).Value;

    private static int? SeasonOf(string pattern) =>
        SeasonMarker.Match(pattern) is { Success: true } match ? int.Parse(match.Groups["s"].Value) : null;

    private static string LabelOf(string pattern)
    {
        foreach (var (marker, name) in Providers)
        {
            if (marker.IsMatch(pattern))
                return name;
        }

        return ReleaseGroup.Match(pattern) is { Success: true } match ? match.Groups["g"].Value : pattern;
    }
}

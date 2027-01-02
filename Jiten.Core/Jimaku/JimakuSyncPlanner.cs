using System.Globalization;
using Jiten.Core.Data.Jimaku;
using Jiten.Core.Data.Providers.Jimaku;

namespace Jiten.Core.Jimaku;

public sealed record JimakuRemoteFile(string Name, string Url, long Size, DateTimeOffset? ModifiedAt)
{
    public static JimakuRemoteFile From(JimakuFile file) =>
        new(file.Name, file.Url, file.Size,
            DateTimeOffset.TryParse(file.LastModified, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var modified)
                ? modified
                : null);
}

/// <param name="Manual">The number was entered by an admin and wins over the one in the file name</param>
public sealed record JimakuLedgerEntry(string FileName, JimakuFileStatus Status, double? Episode, bool Manual = false);

public sealed record JimakuFileDecision(JimakuRemoteFile File, double? Episode, JimakuFileStatus Status, string? HoldReason);

public static class JimakuSyncPlanner
{
    /// <summary>
    /// The matching files a deck already holds when tracking starts: the ones its subdecks were made from, or,
    /// for a deck whose subdecks carry no file names, as many of the first episodes as it has subdecks.
    /// </summary>
    public static List<(JimakuRemoteFile File, double? Episode)> MatchExisting(string pattern,
                                                                             IReadOnlyList<JimakuRemoteFile> entryFiles,
                                                                             IReadOnlySet<string> subdeckFileNames,
                                                                             int subdeckCount)
    {
        var regex = JimakuFilePattern.Compile(pattern);
        var matched = entryFiles
                      .Where(f => f.Name.Length <= JimakuTrackedFile.MaxFileNameLength && regex.IsMatch(f.Name) &&
                                  JimakuFilePattern.IsSubtitle(f.Name))
                      .DistinctBy(f => f.Name, StringComparer.Ordinal)
                      .ToList();

        var episodes = ReadEpisodes(pattern, matched);
        var seasons = JimakuEpisodeNumbers.ReadSeasons(pattern, matched.Select(f => f.Name));
        var ordered = matched.Select(f => (File: f, Episode: episodes[f.Name]))
                             .OrderBy(x => JimakuEpisodeNumbers.SortKey(seasons[x.File.Name], x.Episode) ?? double.MaxValue)
                             .ThenBy(x => x.File.Name, StringComparer.OrdinalIgnoreCase)
                             .ToList();

        var named = ordered.Where(x => subdeckFileNames.Contains(x.File.Name)).ToList();
        return named.Count > 0 ? named : ordered.Take(subdeckCount).ToList();
    }

    /// <summary>
    /// Episode number read from the name of every subtitle file the pattern matches. Each line of the pattern is read
    /// on its own, since two seasons can come from releases that number their files differently.
    /// </summary>
    public static Dictionary<string, double?> ReadEpisodes(string pattern, IReadOnlyList<JimakuRemoteFile> entryFiles)
    {
        var remaining = entryFiles.Select(f => f.Name)
                                  .Where(n => n.Length <= JimakuTrackedFile.MaxFileNameLength && JimakuFilePattern.IsSubtitle(n))
                                  .Distinct(StringComparer.Ordinal)
                                  .ToList();
        var result = new Dictionary<string, double?>(StringComparer.Ordinal);
        foreach (var regex in JimakuFilePattern.Lines(pattern).Select(JimakuFilePattern.Compile))
        {
            var names = remaining.Where(n => regex.IsMatch(n)).ToList();
            var detected = JimakuEpisodeNumbers.Detect(names);
            for (var i = 0; i < names.Count; i++)
                result[names[i]] = detected[i];

            remaining.RemoveAll(result.ContainsKey);
        }

        return result;
    }

    /// <summary>
    /// Decides every matching file that is new or still held. Imported, queued and ignored rows are final and only
    /// feed the checks: an episode number already present, a jump in the numbering and a count past the expected
    /// total all hold the file instead of ingesting it. Numbers are compared within their season, and a later season
    /// either starts again at 1 or carries on from the one before.
    /// </summary>
    public static List<JimakuFileDecision> Plan(string pattern,
                                                IReadOnlyList<JimakuRemoteFile> entryFiles,
                                                IReadOnlyList<JimakuLedgerEntry> ledger,
                                                int? expectedEpisodes)
    {
        var regex = JimakuFilePattern.Compile(pattern);
        var matched = entryFiles
                      .Where(f => f.Name.Length <= JimakuTrackedFile.MaxFileNameLength && regex.IsMatch(f.Name))
                      .Where(f => JimakuFilePattern.IsSubtitle(f.Name) || JimakuFilePattern.IsArchive(f.Name))
                      .DistinctBy(f => f.Name, StringComparer.Ordinal)
                      .ToList();

        var episodeByName = ReadEpisodes(pattern, entryFiles);
        var subtitleCount = episodeByName.Count;
        foreach (var row in ledger.Where(l => l.Manual))
            episodeByName[row.FileName] = row.Episode;

        var ledgerByName = ledger.ToDictionary(l => l.FileName, StringComparer.Ordinal);
        var settled = ledger.Where(l => l.Status is JimakuFileStatus.Imported or JimakuFileStatus.Queued).ToList();

        var seasonByName = JimakuEpisodeNumbers.ReadSeasons(pattern, matched.Select(f => f.Name).Concat(settled.Select(l => l.FileName)));
        var severalSeasons = seasonByName.Values.Distinct().Count() > 1;

        var taken = new HashSet<(int Season, double Episode)>();
        var highest = new SortedDictionary<int, double>();
        foreach (var row in settled)
        {
            if ((episodeByName.GetValueOrDefault(row.FileName) ?? row.Episode) is { } present)
                Take(seasonByName[row.FileName], present);
        }

        var acceptedCount = settled.Count;

        var candidates = matched
                         .Where(f => !ledgerByName.TryGetValue(f.Name, out var row) || row.Status == JimakuFileStatus.Held)
                         .OrderBy(f => JimakuEpisodeNumbers.SortKey(seasonByName[f.Name], episodeByName.GetValueOrDefault(f.Name)) ?? double.MaxValue)
                         .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                         .ToList();

        var contested = candidates.Where(f => episodeByName.GetValueOrDefault(f.Name) != null)
                                  .Select(f => (Season: seasonByName[f.Name], Episode: episodeByName[f.Name]!.Value))
                                  .GroupBy(e => e)
                                  .Where(g => g.Count() > 1)
                                  .Select(g => g.Key)
                                  .ToHashSet();

        var decisions = new List<JimakuFileDecision>();
        foreach (var file in candidates)
        {
            var episode = episodeByName.GetValueOrDefault(file.Name);
            var reason = HoldReason(file, episode);
            decisions.Add(new JimakuFileDecision(file, episode, reason == null ? JimakuFileStatus.Queued : JimakuFileStatus.Held, reason));

            if (reason != null)
                continue;

            acceptedCount++;
            if (episode is { } accepted)
                Take(seasonByName[file.Name], accepted);
        }

        return decisions;

        void Take(int season, double episode)
        {
            taken.Add((season, episode));
            highest[season] = highest.TryGetValue(season, out var h) ? Math.Max(h, episode) : episode;
        }

        string Label(int season, double episode) =>
            $"episode {JimakuEpisodeNumbers.Format(episode)}{(severalSeasons ? $" of season {season}" : string.Empty)}";

        double? MissingBefore(int season, double episode)
        {
            if (highest.TryGetValue(season, out var last))
                return episode > last + 1 ? Math.Floor(last) + 1 : null;

            var earlier = highest.Where(x => x.Key < season).Select(x => (double?)x.Value).LastOrDefault();
            return earlier is { } end && episode >= 2 && Math.Floor(episode) != Math.Floor(end) + 1 ? 1 : null;
        }

        string? HoldReason(JimakuRemoteFile file, double? episode)
        {
            if (JimakuFilePattern.IsArchive(file.Name))
                return "archive: add its episodes by hand";

            if (episode is not { } number)
                return acceptedCount == 0 && subtitleCount == 1 ? null : "unnumbered: no episode number in the file name";

            var season = seasonByName[file.Name];
            if (taken.Contains((season, number)))
                return $"duplicate: {Label(season, number)} is already in the deck";
            if (contested.Contains((season, number)))
                return $"duplicate: several files for {Label(season, number)}";
            if (MissingBefore(season, number) is { } missing)
                return $"gap: {Label(season, missing)} is missing";
            if (expectedEpisodes is { } expected && acceptedCount + 1 > expected)
                return $"over: only {expected} episodes expected";

            return null;
        }
    }
}

using System.Text;
using Jiten.Parser;

namespace Jiten.Cli.Commands;

/// <summary>Compares two --dump-tokens outputs and groups the changed spans by the rule or stage behind them.</summary>
public static class TokenDiff
{
    public const string ChoicesSuffix = ".choices";
    private const int ResyncRun = 3;
    private const int MaxHunk = 400;

    public sealed record Token(string Form, string Surface, string Choice);

    public sealed record Hunk(List<Token> Before, List<Token> After, string Context);

    /// <summary>Empty for a word that plain scoring picked on Sudachi's own segmentation.</summary>
    public static string Label(WordChoice choice, string? shapedBy)
    {
        var chosen = choice.Kind == WordChoiceKind.Scored ? "" : choice.ToString();
        if (shapedBy == null || choice.Source == shapedBy)
            return chosen;
        return chosen.Length == 0 ? $"shape:{shapedBy}" : $"{chosen} shape:{shapedBy}";
    }

    /// <summary>Labels that appear with the change get a plus and labels that disappear a minus.</summary>
    public static string Cause(IEnumerable<string> before, IEnumerable<string> after)
    {
        var old = SplitLabels(before);
        var current = SplitLabels(after);
        var changes = current.Except(old).Select(l => "+" + l).Concat(old.Except(current).Select(l => "-" + l)).ToList();
        if (changes.Count > 0)
            return string.Join(' ', changes);
        return current.Count > 0 ? "scoring, within " + string.Join(' ', current) : "scoring or Sudachi";
    }

    private static List<string> SplitLabels(IEnumerable<string> labels) =>
        labels.SelectMany(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Distinct().Order(StringComparer.Ordinal).ToList();

    public static List<Hunk> Compare(List<Token> before, List<Token> after)
    {
        var hunks = new List<Hunk>();
        int b = 0, a = 0;
        while (b < before.Count || a < after.Count)
        {
            if (b < before.Count && a < after.Count && before[b].Form == after[a].Form && before[b].Surface == after[a].Surface)
            {
                b++;
                a++;
                continue;
            }

            var (skipB, skipA) = FindResync(before, b, after, a);
            string left = string.Concat(after.Skip(Math.Max(0, a - 4)).Take(Math.Min(a, 4)).Select(t => t.Surface));
            string right = string.Concat(after.Skip(a + skipA).Take(4).Select(t => t.Surface));
            hunks.Add(new Hunk(before.GetRange(b, skipB), after.GetRange(a, skipA),
                               $"{left}[{string.Concat(after.Skip(a).Take(skipA).Select(t => t.Surface))}]{right}"));
            b += skipB;
            a += skipA;
        }

        return hunks;
    }

    private static (int Before, int After) FindResync(List<Token> before, int b, List<Token> after, int a)
    {
        int restB = before.Count - b, restA = after.Count - a;
        for (int total = 1; total <= Math.Min(MaxHunk, restB + restA); total++)
            for (int skipB = Math.Max(0, total - restA); skipB <= Math.Min(total, restB); skipB++)
                if (Matches(before, b + skipB, after, a + total - skipB))
                    return (skipB, total - skipB);
        return (restB, restA);
    }

    private static bool Matches(List<Token> before, int b, List<Token> after, int a)
    {
        for (int k = 0; k < ResyncRun; k++)
        {
            bool endB = b + k >= before.Count, endA = a + k >= after.Count;
            if (endB || endA)
                return endB && endA;
            if (before[b + k].Form != after[a + k].Form || before[b + k].Surface != after[a + k].Surface)
                return false;
        }

        return true;
    }

    public static async Task Run(CliOptions options)
    {
        var paths = options.TokenDiff!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (paths.Length != 2 || !paths.All(File.Exists))
        {
            Console.WriteLine("--token-diff requires two existing --dump-tokens files: before.tsv,after.tsv");
            return;
        }

        var missing = paths.Where(p => !File.Exists(p + ChoicesSuffix)).ToList();
        if (missing.Count > 0)
            Console.WriteLine($"No choices file beside {string.Join(" or ", missing)}: changes are listed without a cause.");

        using var beforeLines = ReadDump(paths[0], missing.Count == 0).GetEnumerator();
        using var afterLines = ReadDump(paths[1], missing.Count == 0).GetEnumerator();
        var groups = new Dictionary<string, List<Hunk>>();
        long tokens = 0;
        while (true)
        {
            bool hasBefore = beforeLines.MoveNext(), hasAfter = afterLines.MoveNext();
            if (hasBefore != hasAfter || (hasBefore && beforeLines.Current.Header != afterLines.Current.Header))
            {
                Console.WriteLine("The two dumps do not cover the same input lines, so they cannot be compared.");
                return;
            }
            if (!hasBefore)
                break;

            tokens += afterLines.Current.Tokens.Count;
            foreach (var hunk in Compare(beforeLines.Current.Tokens, afterLines.Current.Tokens))
            {
                var cause = missing.Count > 0 ? "unknown" : Cause(hunk.Before.Select(t => t.Choice), hunk.After.Select(t => t.Choice));
                if (!groups.TryGetValue(cause, out var hunks))
                    groups[cause] = hunks = [];
                hunks.Add(hunk);
            }
        }

        var ordered = groups.OrderByDescending(g => g.Value.Count).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"{ordered.Sum(g => g.Value.Count):N0} changed spans in {tokens:N0} tokens, {ordered.Count:N0} causes");
        sb.AppendLine();
        foreach (var (cause, hunks) in ordered)
            sb.AppendLine($"{hunks.Count,8:N0}  {cause}");

        foreach (var (cause, hunks) in ordered)
        {
            sb.AppendLine();
            sb.AppendLine($"## {cause} ({hunks.Count:N0})");
            foreach (var change in hunks.GroupBy(h => $"{Describe(h.Before)} -> {Describe(h.After)}")
                                        .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
                sb.AppendLine($"{change.Count(),6:N0}  {change.Key}    {change.First().Context}");
        }

        if (string.IsNullOrEmpty(options.ParseTestOutput))
        {
            Console.Write(sb.ToString());
            return;
        }

        await File.WriteAllTextAsync(options.ParseTestOutput, sb.ToString());
        Console.WriteLine($"Written to {options.ParseTestOutput}");
    }

    private static string Describe(List<Token> tokens) =>
        tokens.Count == 0 ? "(nothing)" : string.Join(" | ", tokens.Select(t => $"{t.Surface}[{t.Form.Replace(':', '/')}]"));

    private static IEnumerable<(string? Header, List<Token> Tokens)> ReadDump(string path, bool withChoices)
    {
        using var choices = withChoices ? new StreamReader(path + ChoicesSuffix) : null;
        foreach (var line in File.ReadLines(path))
        {
            var labels = choices?.ReadLine()?.Split('\t');
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                yield return (line, []);
                continue;
            }

            var tokens = new List<Token>();
            var parts = line.Length == 0 ? [] : line.Split('\t');
            for (int i = 0; i < parts.Length; i++)
            {
                int split = parts[i].IndexOf(':', parts[i].IndexOf(':') + 1);
                tokens.Add(new Token(parts[i][..split], parts[i][(split + 1)..], labels != null ? labels[i] : ""));
            }
            yield return (null, tokens);
        }
    }
}

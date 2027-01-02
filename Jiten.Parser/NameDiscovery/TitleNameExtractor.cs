using System.Text;
using System.Text.RegularExpressions;
using Jiten.Core.Data;
using Jiten.Parser.Runtime;

namespace Jiten.Parser.NameDiscovery;

/// <summary>A noun phrase from a channel or show title. <paramref name="IsName"/> is true when a proper noun or lone kanji mark it as a name; otherwise <paramref name="Words"/> are the pieces to look up before trusting it.</summary>
public sealed record TitlePhrase(string Text, bool IsName, IReadOnlyList<string> Words);

/// <summary>Finds names in short texts (titles, credits, descriptions), where <see cref="NameDiscoveryRuntime"/> has too little text to work with.</summary>
public static partial class TitleNameExtractor
{
    private const int MaxNameChars = 12;
    private const int MaxGivenNameChars = 4;
    private const int MinPhraseChars = 3;

    private static readonly HashSet<string> Honorifics =
    [
        "さん", "氏", "先生", "アナ", "アナウンサー", "ちゃん", "くん", "君", "様", "さま", "選手", "監督", "住職", "記者"
    ];

    private static readonly HashSet<string> NameSuffixes = ["寺", "神社", "庵"];

    [GeneratedRegex(@"^[ぁ-ゖァ-ヺー一-龯々〆﨑]+$")]
    private static partial Regex JapaneseRegex();

    [GeneratedRegex(@"^[ァ-ヺー]+$")]
    private static partial Regex KatakanaRegex();

    [GeneratedRegex(@"^[一-龯々]+$")]
    private static partial Regex KanjiRegex();

    /// <summary>Weekday lists such as 月木金, which Sudachi reads as a surname and a given name.</summary>
    [GeneratedRegex(@"^[月火水木金土日祝]+$")]
    private static partial Regex WeekdaysRegex();

    public static async Task<List<string>> PeopleAsync(string text, CancellationToken ct = default)
    {
        var source = Align(text);
        return People(text, source, await TokeniseAsync(source, ct));
    }

    public static async Task<List<TitlePhrase>> PhrasesAsync(string title, CancellationToken ct = default)
    {
        var source = Align(title);
        return Phrases(title, source, await TokeniseAsync(source, ct));
    }

    private static async Task<List<WordInfo>> TokeniseAsync(string source, CancellationToken ct)
    {
        var settings = ParserRuntimeSettings.Current;
        var (words, _) = await SudachiInterop.ProcessTextStreamingAsync(settings.SudachiConfigPath, source, settings.DictionaryPath,
                                                                        mode: 'B', interactive: true, cancellationToken: ct);
        return words;
    }

    /// <summary>Same length as the input, so token positions also index the original; characters Sudachi's filter would delete become spaces, or the names on both sides would run together.</summary>
    internal static string Align(string text)
    {
        var aligned = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var mapped = c switch
            {
                '\n' => '。',
                '髙' => '高',
                '﨑' => '崎',
                '靑' => '青',
                > ' ' and <= '~' => (char)(c + 0xFEE0),
                _ => c
            };
            aligned.Append(SudachiInterop.FilterAllowedChars(mapped.ToString()).Length == 0 ? '　' : mapped);
        }

        return aligned.ToString();
    }

    private static List<string> People(string text, string source, List<WordInfo> tokens)
    {
        var starts = Positions(source, tokens);
        var names = new List<string>();
        for (var i = 0; i < tokens.Count;)
        {
            if (!IsPerson(tokens[i]))
            {
                if (IsAddressedKatakana(tokens, i)) Add(i, i + 1);
                i++;
                continue;
            }

            var first = i;
            var end = i + 1;
            while (end < tokens.Count && IsPerson(tokens[end]) && !(IsSurname(tokens[end]) && !IsSurname(tokens[end - 1]))) end++;

            var hasGivenName = tokens[first..end].Any(t => !IsSurname(t));
            if (!hasGivenName && IsSpacedGivenName(tokens, end))
            {
                end += 2;
                hasGivenName = true;
            }
            else if (!hasGivenName && UntaggedGivenNameEnd(tokens, end) is { } extended)
            {
                end = extended;
                hasGivenName = true;
            }
            else if (!IsSurname(tokens[first]) && KanjiRegex().IsMatch(tokens[first].Text) && IsStageSurname(tokens, first - 1))
            {
                first--;
            }

            var addressed = end < tokens.Count && Honorifics.Contains(tokens[end].Text);
            if (end < tokens.Count && NameSuffixes.Contains(tokens[end].Text))
            {
                if (end - first > 1 && tokens[first].Text.Length == 1) first++;
                Add(first, ++end);
            }
            else if (addressed || hasGivenName && (end - first > 1 || tokens[first].Text.Length >= 3))
            {
                Add(first, end);
            }

            i = end;
        }

        return names;

        void Add(int from, int to)
        {
            if (starts[from] < 0 || starts[to - 1] < 0) return;
            var name = text[starts[from]..(starts[to - 1] + tokens[to - 1].Text.Length)].Replace(" ", "").Replace("　", "");
            if (name.Length is >= 2 and <= MaxNameChars && JapaneseRegex().IsMatch(name) && !WeekdaysRegex().IsMatch(name)
                && !names.Contains(name)) names.Add(name);
        }
    }

    private static List<TitlePhrase> Phrases(string title, string source, List<WordInfo> tokens)
    {
        var starts = Positions(source, tokens);
        var phrases = new List<TitlePhrase>();
        for (var i = 0; i < tokens.Count;)
        {
            var end = i;
            while (end < tokens.Count && IsNounPart(tokens[end]) && starts[end] >= 0
                   && (end == i || starts[end] == starts[end - 1] + tokens[end - 1].Text.Length)) end++;
            if (end == i)
            {
                i++;
                continue;
            }

            var run = tokens[i..end];
            var start = starts[i];
            var length = run.Sum(t => t.Text.Length);
            var whole = StartsPhrase(tokens, i) && (end == tokens.Count || IsBoundary(tokens[end]) || tokens[end].PartOfSpeech == PartOfSpeech.Particle);
            if (whole && length is >= MinPhraseChars and <= MaxNameChars && run.Count > 1 && !run.Any(IsPerson))
            {
                var isName = run.Any(t => t.HasPartOfSpeechSection(PartOfSpeechSection.ProperNoun)) || run.All(t => t.Text.Length == 1);
                phrases.Add(new TitlePhrase(title.Substring(start, length), isName,
                                            run.Select(t => t.Text).Where(t => t.Length > 1 && JapaneseRegex().IsMatch(t)).ToList()));
            }

            i = end;
        }

        return phrases;
    }

    private static int[] Positions(string source, List<WordInfo> tokens)
    {
        var starts = new int[tokens.Count];
        var cursor = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            starts[i] = source.IndexOf(tokens[i].Text, cursor, StringComparison.Ordinal);
            if (starts[i] >= 0) cursor = starts[i] + tokens[i].Text.Length;
        }

        return starts;
    }

    private static bool IsPerson(WordInfo token) => token.HasPartOfSpeechSection(PartOfSpeechSection.PersonName);

    private static bool IsSurname(WordInfo token) => token.HasPartOfSpeechSection(PartOfSpeechSection.FamilyName);

    private static bool IsBoundary(WordInfo token) =>
        token.PartOfSpeech is PartOfSpeech.SupplementarySymbol or PartOfSpeech.BlankSpace || string.IsNullOrWhiteSpace(token.Text);

    private static bool IsNounPart(WordInfo token) =>
        token.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.Name or PartOfSpeech.Suffix or PartOfSpeech.NounSuffix or PartOfSpeech.Prefix
        && !IsBoundary(token);

    /// <summary>ネテロさん: katakana that is not tagged as a name but is addressed as one.</summary>
    private static bool IsAddressedKatakana(List<WordInfo> tokens, int i) =>
        i + 1 < tokens.Count && tokens[i + 1].Text is "さん" or "氏" && KatakanaRegex().IsMatch(tokens[i].Text)
        && StartsPhrase(tokens, i);

    /// <summary>タブレット純: an ordinary katakana word used as a surname.</summary>
    private static bool IsStageSurname(List<WordInfo> tokens, int i) =>
        i >= 0 && tokens[i].PartOfSpeech == PartOfSpeech.Noun && KatakanaRegex().IsMatch(tokens[i].Text) && StartsPhrase(tokens, i);

    /// <summary>渡邉 侑: credits often put a space between surname and given name.</summary>
    private static bool IsSpacedGivenName(List<WordInfo> tokens, int i) =>
        i + 1 < tokens.Count && tokens[i].PartOfSpeech == PartOfSpeech.BlankSpace && tokens[i].Text.Length == 1
        && IsPerson(tokens[i + 1]) && !IsSurname(tokens[i + 1]) && KanjiRegex().IsMatch(tokens[i + 1].Text);

    private static bool StartsPhrase(List<WordInfo> tokens, int i) =>
        i == 0 || IsBoundary(tokens[i - 1]) || tokens[i - 1].PartOfSpeech == PartOfSpeech.Particle;

    /// <summary>松田|果穂, 塩見|な|ゆ: the rest of a surname's phrase is the given name when a boundary or an honorific closes it.</summary>
    private static int? UntaggedGivenNameEnd(List<WordInfo> tokens, int from)
    {
        var length = 0;
        var end = from;
        while (end < tokens.Count && !IsBoundary(tokens[end]) && !Honorifics.Contains(tokens[end].Text))
        {
            var token = tokens[end];
            if (token.PartOfSpeech is PartOfSpeech.Particle or PartOfSpeech.Verb or PartOfSpeech.Conjunction
                || token.HasPartOfSpeechSection(PartOfSpeechSection.ProperNoun) && KanjiRegex().IsMatch(token.Text)
                || !JapaneseRegex().IsMatch(token.Text)) return null;
            length += token.Text.Length;
            if (length > MaxGivenNameChars) return null;
            end++;
        }

        return length == 0 || tokens[end - 1].PartOfSpeech == PartOfSpeech.Auxiliary ? null : end;
    }
}

using System.Text;
using Jiten.Core;
using Jiten.Core.Data;

namespace Jiten.Parser.NameDiscovery;

/// <summary>Finds names the tokenizer cuts into words (朱鷺|宮さん, しろ|はちゃん) from how often the whole is addressed, and joins the pieces of any known name.</summary>
internal static class CutNames
{
    private const int MaxPieces = 5;
    private const int MaxLength = 8;
    private const int MinAddressed = 3;
    private const int MinAddressedKana = 5;
    private const double MinAddressedRate = 0.02;
    private const double MinAddressedKanaRate = 0.05;
    private const double OwnNameRate = 0.1;
    private const double LongerNameRate = 0.5;
    private const int MinCuts = 2;
    private const int MinKatakanaInsideRun = 4;

    /// <summary>Jobs, places and groups that take さん without being names (センター長さん, 牛丼屋さん).</summary>
    private const string RoleEndings = "長主号員者師人官手屋係役士番生家族団隊軍店社校館駅王姫嬢達様君殿";

    /// <summary>One-kanji prefixes that leave the word behind them its meaning (子リス, 白ウサギ, 大巫女).</summary>
    private const string WordPrefixes = "子白黒赤青大小新旧老古若御元前後副";

    private const string Pronouns = "私俺僕彼誰皆";

    /// <summary>Words that often come right before a name (今フミさんが), yet also start one (君菊).</summary>
    private const string LooseBefore = "君今時様氏後前票";

    private static readonly HashSet<string> KanaEndings = ["は", "も", "が", "に", "と", "か", "な", "の", "ね", "よ", "や", "で"];

    private static readonly HashSet<string> GluedParticles =
        ["の", "は", "が", "を", "に", "も", "と", "で", "へ", "や", "か", "な", "よ", "ね", "って", "なら", "から", "まで", "には", "にも", "とは", "では"];

    private readonly record struct Cut(int Start, int Count, string Name, string Tail);

    private sealed class Tally
    {
        public int Addressed;
        public string[] Pieces = [];
    }

    public static Dictionary<string, NameCandidateClass> Find(
        List<List<SentenceInfo>> allTexts, IReadOnlySet<string>? personNames, Func<string, bool> isWord)
    {
        var addressed = new Dictionary<string, Tally>(StringComparer.Ordinal);
        foreach (var sentence in allTexts.SelectMany(static s => s))
            CountAddressed(sentence.Words, addressed);

        int AddressedCount(string span) => addressed.TryGetValue(span, out var t) ? t.Addressed : 0;

        var candidates = new Dictionary<string, Tally>(StringComparer.Ordinal);
        foreach (var (span, tally) in addressed)
        {
            bool isName = tally.Pieces.Length > 1
                ? IsKana(span)
                    ? tally.Addressed >= MinAddressedKana && IsKanaName(tally.Pieces) && personNames?.Contains(span) == true
                    : tally.Addressed >= MinAddressed && IsNameShape(tally.Pieces, isWord) && !IsFullNameOrPhrase(span, tally, AddressedCount)
                : tally.Addressed >= MinAddressed && span.Length > 1 && !IsKana(span)
                  && (personNames?.Contains(span) == true || IsUnlistedKatakana(span));
            if (isName && !isWord(span))
                candidates[span] = tally;
        }

        foreach (var span in candidates.Keys.ToList())
        {
            int count = candidates[span].Addressed;
            if (candidates.Any(c => c.Key.Length > span.Length && c.Key.EndsWith(span, StringComparison.Ordinal)
                                    && c.Value.Addressed >= count * LongerNameRate))
                candidates.Remove(span);
        }

        if (candidates.Count == 0)
            return [];

        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var cuts = new Dictionary<string, int>(StringComparer.Ordinal);
        var matcher = new Matcher(candidates.Keys, static _ => true);
        foreach (var sentence in allTexts.SelectMany(static s => s))
        {
            foreach (var span in candidates.Keys)
            {
                for (int at = sentence.Text.IndexOf(span, StringComparison.Ordinal); at >= 0;
                     at = sentence.Text.IndexOf(span, at + span.Length, StringComparison.Ordinal))
                    occurrences[span] = occurrences.GetValueOrDefault(span) + 1;
            }

            foreach (var cut in matcher.Cuts(sentence.Words))
                cuts[cut.Name] = cuts.GetValueOrDefault(cut.Name) + 1;
        }

        var found = new Dictionary<string, NameCandidateClass>(StringComparer.Ordinal);
        foreach (var (span, tally) in candidates)
        {
            double minRate = IsKana(span) ? MinAddressedKanaRate : MinAddressedRate;
            if ((cuts.GetValueOrDefault(span) < MinCuts && !IsUnlistedKatakana(span)) || tally.Addressed < occurrences.GetValueOrDefault(span) * minRate)
                continue;
            found[span] = NameLexicon.IsPureKatakana(span) ? NameCandidateClass.UnlistedKatakana : NameCandidateClass.KanjiRun;
        }

        return found;
    }

    /// <summary>A name that is also an ordinary katakana word is never joined here, since its literal uses need a check first.</summary>
    public static void Join(List<List<SentenceInfo>> allTexts, IReadOnlyDictionary<string, NameCandidateClass> names)
    {
        var addressed = new Dictionary<string, Tally>(StringComparer.Ordinal);
        foreach (var sentence in allTexts.SelectMany(static s => s))
            CountAddressed(sentence.Words, addressed);

        var matcher = new Matcher(names.Where(static n => n.Value is NameCandidateClass.UnlistedKatakana or NameCandidateClass.KanjiRun)
                                       .Select(static n => n.Key),
                                  name => addressed.TryGetValue(name, out var tally) && tally.Addressed >= MinAddressed);
        foreach (var sentence in allTexts.SelectMany(static s => s))
        {
            var words = sentence.Words;
            var cuts = matcher.Cuts(words);
            for (int c = cuts.Count - 1; c >= 0; c--)
                JoinCut(words, cuts[c]);
        }
    }

    private static void JoinCut(List<(WordInfo word, int position, int length)> words, Cut cut)
    {
        var first = words[cut.Start];
        var last = words[cut.Start + cut.Count - 1];
        int end = last.position + last.length - cut.Tail.Length;
        int endOffset = last.word.EndOffset >= 0 ? last.word.EndOffset - cut.Tail.Length : last.word.EndOffset;

        var name = first.word.Recut(cut.Name, NameLexicon.IsPureKatakana(cut.Name) ? cut.Name : string.Empty,
            pos: PartOfSpeech.Noun, end: endOffset).PinTo(null);
        name.IsPersonNameContext = true;
        name.IsDiscoveredName = true;

        words[cut.Start] = (name, first.position, end - first.position);
        words.RemoveRange(cut.Start + 1, cut.Count - 1);
        if (cut.Tail.Length == 0)
            return;

        bool isKana = IsKana(cut.Tail);
        var tail = WordInfo.Fresh(cut.Tail, isKana ? NameLexicon.ToKatakana(cut.Tail) : string.Empty,
            isKana ? PartOfSpeech.Particle : PartOfSpeech.Suffix, start: endOffset, end: last.word.EndOffset);
        words.Insert(cut.Start + 1, (tail, end, cut.Tail.Length));
    }

    private static void CountAddressed(List<(WordInfo word, int position, int length)> words, Dictionary<string, Tally> addressed)
    {
        for (int h = 1; h < words.Count; h++)
        {
            if (!NameDiscoveryRuntime.IsHonorificSuffix(words[h].word) && words[h].word.Text is not ("先輩" or "先生"))
                continue;

            var span = string.Empty;
            for (int start = h - 1; start >= 0 && h - start <= MaxPieces; start--)
            {
                if (!NameDiscoveryRuntime.IsAdjacent(words, start + 1) || !IsPiece(words[start].word.Text))
                    break;
                span = words[start].word.Text + span;
                if (span.Length > MaxLength)
                    break;

                if (!addressed.TryGetValue(span, out var tally))
                    addressed[span] = tally = new Tally();
                tally.Addressed++;
                int count = h - start;
                if (tally.Pieces.Length < count)
                    tally.Pieces = words.GetRange(start, count).Select(static w => w.word.Text).ToArray();
            }
        }
    }

    /// <summary>The tokenizer can keep such a name whole, and a later stage still cuts it.</summary>
    private static bool IsUnlistedKatakana(string span) => span.Length > 2 && span[^1] != 'ッ' && NameLexicon.IsPureKatakana(span);

    private static bool IsPiece(string text) => text.Length > 0 && (IsKana(text) || text.All(IsNameChar));

    private static bool IsNameChar(char c) => JapaneseTextHelper.IsKanji(c) || c is '々' or 'ー' or (>= 'ァ' and <= 'ヴ');

    private static bool IsKana(string text) => text.All(static c => c is >= 'ぁ' and <= 'ゖ');

    /// <summary>しろ|は: a particle can never stand before さん, so there it is the end of a name.</summary>
    private static bool IsKanaName(string[] pieces) =>
        pieces.Length == 2 && pieces[0].Length >= 2 && KanaEndings.Contains(pieces[1]);

    private static bool IsNameShape(string[] pieces, Func<string, bool> isWord)
    {
        if (pieces.Any(IsKana))
            return false;

        string first = pieces[0], last = pieces[^1];
        if (!pieces.Any(static p => p.Length == 1) && !NameCandidateExtractor.IsKatakanaDemonstrative(first))
            return false;
        if (first[0] is 'ー' or 'ッ' or 'ァ' or 'ィ' or 'ゥ' or 'ェ' or 'ォ' or 'ャ' or 'ュ' or 'ョ' or 'ン')
            return false;
        if (last.Length == 1 && RoleEndings.Contains(last[0]))
            return false;
        if (first.Length > 1)
            return true;

        var rest = string.Concat(pieces.Skip(1));
        if (Pronouns.Contains(first[0]) || (LooseBefore.Contains(first[0]) && rest.Length > 1))
            return false;
        if (rest[0] == first[0])
            return false;
        return !(WordPrefixes.Contains(first[0]) && isWord(rest));
    }

    /// <summary>A part that is addressed by itself is a name of its own, so the whole is a full name or two words side by side (苗木|誠, 被告人|宝月|巴).</summary>
    private static bool IsFullNameOrPhrase(string span, Tally tally, Func<string, int> addressedCount)
    {
        double own = Math.Max(2, tally.Addressed * OwnNameRate);
        for (int cut = 1; cut < tally.Pieces.Length; cut++)
        {
            int before = addressedCount(string.Concat(tally.Pieces.Take(cut)));
            int after = addressedCount(string.Concat(tally.Pieces.Skip(cut))) - tally.Addressed;
            if (before >= own || after >= own)
                return true;
        }

        return false;
    }

    private sealed class Matcher
    {
        private readonly HashSet<string> _names;
        private readonly HashSet<char> _firstChars;
        private readonly int _maxLength;
        private readonly Func<string, bool> _isPerson;

        public Matcher(IEnumerable<string> names, Func<string, bool> isPerson)
        {
            _isPerson = isPerson;
            _names = new HashSet<string>(names, StringComparer.Ordinal);
            _firstChars = _names.Select(static n => n[0]).ToHashSet();
            _maxLength = _names.Count == 0 ? 0 : _names.Max(static n => n.Length);
        }

        /// <summary>The longest known name starting at each word, when it spans several words; a particle or 家 glued to its last piece is given back.</summary>
        public List<Cut> Cuts(List<(WordInfo word, int position, int length)> words)
        {
            List<Cut> cuts = [];
            for (int i = 0; i < words.Count - 1; i++)
            {
                var text = words[i].word.Text;
                if (text.Length == 0 || text.Length >= _maxLength || !_firstChars.Contains(text[0]))
                    continue;

                Cut? best = null;
                var span = new StringBuilder(text);
                for (int j = i + 1; j < words.Count && j - i < MaxPieces && NameDiscoveryRuntime.IsAdjacent(words, j); j++)
                {
                    int before = span.Length;
                    span.Append(words[j].word.Text);
                    var joined = span.ToString();
                    if (_names.Contains(joined) && !IsDoubtfulInsideKatakanaRun(words, i, j, joined))
                        best = new Cut(i, j - i + 1, joined, string.Empty);
                    else if (WithoutTail(joined, before) is var (name, tail) && _names.Contains(name))
                        best = new Cut(i, j - i + 1, name, tail);
                    if (joined.Length >= _maxLength)
                        break;
                }

                if (best is not { } cut)
                    continue;
                cuts.Add(cut);
                i += cut.Count - 1;
            }

            return cuts;
        }

        private static (string Name, string Tail)? WithoutTail(string joined, int lastPieceStart)
        {
            for (int length = Math.Min(2, joined.Length - lastPieceStart - 1); length >= 1; length--)
            {
                var tail = joined[^length..];
                if (GluedParticles.Contains(tail) || tail == "家")
                    return (joined[..^length], tail);
            }

            return null;
        }

        /// <summary>Inside a longer katakana run only a long name that people are called by counts (モノクマファイル); a short one is there by chance, and a title keeps its words.</summary>
        private bool IsDoubtfulInsideKatakanaRun(List<(WordInfo word, int position, int length)> words, int start, int end, string name)
        {
            if (!NameLexicon.IsPureKatakana(name) || (name.Length >= MinKatakanaInsideRun && _isPerson(name)))
                return false;
            bool runsOnBefore = start > 0 && NameDiscoveryRuntime.IsAdjacent(words, start) && NameLexicon.IsPureKatakana(words[start - 1].word.Text);
            bool runsOnAfter = end + 1 < words.Count && NameDiscoveryRuntime.IsAdjacent(words, end + 1) && NameLexicon.IsPureKatakana(words[end + 1].word.Text);
            return runsOnBefore || runsOnAfter;
        }
    }
}

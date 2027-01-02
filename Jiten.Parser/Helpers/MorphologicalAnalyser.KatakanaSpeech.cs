using System.Text;
using System.Text.RegularExpressions;

namespace Jiten.Parser;

public partial class MorphologicalAnalyser
{
    private const char KeptWord = '\uE010';
    private const string Nominal = @"[\u3005\u4E00-\u9FAF\uE010]";
    private const string PhraseEnd = @"(?=[\s　、，…]|$)";
    private const string StretchedEnd = @"(?:(?=[\s　、，…～]|$)|(?<=デス|ナイ|[ヨネゾゼ])(?=ー))";
    private const int MinSpeechEvidence = 2;

    private static readonly HashSet<string> AfterKatakanaWord =
    [
        "", "ハ", "ガ", "ヲ", "ニ", "ノ", "デ", "ト", "モ", "ヘ", "ヤ", "カ", "ヨ", "ネ", "ダ", "ナ", "サ", "ワ", "ゾ", "ゼ",
        "ニハ", "デハ", "トハ", "ニモ", "デモ", "ノハ", "カラ", "マデ", "ヨリ", "ダケ", "ナラ", "ッテ", "デス", "ダヨ", "ダネ", "ダナ", "ダゾ", "ダゼ", "ダロ", "ダロウ",
        "ナノ", "ナノカ", "ナノダ", "ナンダ", "ジャナイ", "スル", "シタ", "シテ", "シロ", "シナイ", "デスカ", "デスネ", "デスヨ", "ダッタ", "カラノ", "ニシテ",
    ];
    private static readonly HashSet<string> AfterKatakanaName = ["サン", "サンハ", "サンガ", "サンノ", "サンニ", "サンモ", "チャン", "クン", "サマ", "ハ", "ヲ", "ニハ", "ッテ", "デス"];

    public Func<string, bool>? IsLoanword { get; set; }
    public Func<string, bool>? IsNameOnly { get; set; }

    [GeneratedRegex(@"[ァ-ヴー]+")]
    private static partial Regex KatakanaStretchRegex();

    private const string PredicateEnd =
        "(?:ナイ|ネエ|ネェ|テル|テイル|デス|マス|マシタ|マショ|マショウ|マセン|タイ|ダロ|ダロウ|ンダ|ッタ|ッテ|ナサイ|クレ|シタ|スル|カラ|ケド|ノカ|ノニ|バカリダ)(?:カラ|ケド|ノニ|[ヨネナゾカワゼシ]){0,2}" + StretchedEnd;

    [GeneratedRegex(Nominal + @"(?:ヲ|ハ|ガ|モ|デ|ヘ|ニ|ノ|ダ|カラ|マデ|デス|ナノ|ノハ|ニハ)" + PhraseEnd + "|"
                    + Nominal + @"ヲ|" + Nominal + @"(?:ハ|ニハ|デハ|カラ|マデ)(?=" + Nominal + ")|"
                    + @"[\u4E00-\u9FAF](?:ッ[テタチト]|クテ|シテ|シタ|シナイ|レバ|ラレ|[レラケメベゲセテネエ](?:テ|タ|ル|ナイ))|"
                    + Nominal + "(?:[ァ-ヴ]{0,3}" + PredicateEnd + "|[ァ-ヴ]{0,5}デス[カネヨ]" + StretchedEnd + ")")]
    private static partial Regex StrongSpeechRegex();

    [GeneratedRegex(Nominal + @"(?:ノ|カ|ヤ|ト|ガ|ニ|モ|デ)(?=" + Nominal + ")|" + Nominal + @"[シチリイキミケメセテレエベゲゼビ](?=" + Nominal + ")|"
                    + "(?<=[ァ-ヴ])(?:ヲ|" + PredicateEnd + ")")]
    private static partial Regex WeakSpeechRegex();

    [GeneratedRegex("[ァ-ヴ]{2}(?:ノ|ニ|ハ|モ|ガ|デ|ヨ|ネ|カ|ゾ|ゼ|ト)(?:(?<space>　)|" + PhraseEnd + ")")]
    private static partial Regex ParticleLikeEndRegex();

    [GeneratedRegex(@"(?:(?<=[ぁ-ん\u3005\u4E00-\u9FAF]\s?|[、―…]\s?)デス|(?<=(?:^|\n)[「『（\s]*)デス(?=が|ガ|ので|から|カラ|けど|よ|か|ね)|(?<=[いきぎしじちにびみりえけげせてねべめれ])マス(?!目)|(?<=[ぁ-ん])マセン|(?<![ァ-ヴー])アリマセン|(?<=[るただいうくすつぬむ])カラ(?=[\s、，…。！？」』]|$))"
                    + @"(?:カラ|ケド|[カネヨガナ]){0,2}(?![ァ-ヴ・]|ー[ァ-ヴ])|(?<=ま)セン(?![ァ-ヴー])", RegexOptions.Multiline)]
    private static partial Regex KatakanaEndingRegex();

    /// <summary>Keeps the length of the text, so token offsets stay valid for the text as written.</summary>
    internal string SpellKatakanaSpeechInHiragana(string text)
    {
        text = SpellKatakanaLinesInHiragana(text);
        return KatakanaEndingRegex().Replace(text, static m => ToHiraganaExcept(m.Value, new bool[m.Length]));
    }

    private string SpellKatakanaLinesInHiragana(string text)
    {
        if (IsLoanword == null) return text;

        var lines = text.Split('\n');
        var evidence = new int[lines.Length];
        var kept = new bool[lines.Length][];
        bool anySpeech = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!MayBeKatakanaSpeech(lines[i])) continue;
            kept[i] = FindKatakanaWords(lines[i]);
            evidence[i] = SpeechEvidence(lines[i], kept[i]);
            anySpeech |= evidence[i] >= MinSpeechEvidence;
        }

        if (!anySpeech) return text;

        for (int i = 0; i < lines.Length; i++)
        {
            if (evidence[i] >= MinSpeechEvidence || (evidence[i] > 0 && IsBesideSpeech(evidence, lines, i)))
                lines[i] = ToHiraganaExcept(lines[i], kept[i]);
        }

        return string.Join('\n', lines);
    }

    private static bool MayBeKatakanaSpeech(string line)
    {
        int katakana = 0;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c is >= 'ぁ' and <= 'ゖ' && !(c == 'い' && i > 0 && line[i - 1] == '来')) return false;
            if (c is >= 'ァ' and <= 'ヴ') katakana++;
        }

        return katakana >= 3;
    }

    private static bool IsBesideSpeech(int[] evidence, string[] lines, int index)
    {
        foreach (int step in (int[])[-1, 1])
        {
            int i = index + step;
            while (i >= 0 && i < lines.Length && (lines[i].Length <= 2 || string.IsNullOrWhiteSpace(lines[i]))) i += step;
            if (i >= 0 && i < lines.Length && evidence[i] >= MinSpeechEvidence) return true;
        }

        return false;
    }

    private int SpeechEvidence(string line, bool[] kept)
    {
        var shape = new StringBuilder(line.Length);
        for (int i = 0; i < line.Length; i++)
            shape.Append(kept[i] ? KeptWord : line[i]);
        foreach (Match run in KatakanaStretchRegex().Matches(line))
        {
            if (!IsLoanwordOrTitledName(line, run)) continue;
            for (int i = run.Index; i < run.Index + run.Length; i++) shape[i] = KeptWord;
        }

        var text = shape.ToString();
        int particlesBeforeSpace = 0, otherParticles = 0;
        foreach (Match m in ParticleLikeEndRegex().Matches(text))
        {
            if (m.Groups["space"].Success) particlesBeforeSpace++;
            else otherParticles = 1;
        }

        return StrongSpeechRegex().Count(text) * MinSpeechEvidence + WeakSpeechRegex().Count(text)
               + particlesBeforeSpace + otherParticles;
    }

    private bool IsLoanwordOrTitledName(string line, Match run) =>
        run.Length >= 4
        && (IsLoanword!(run.Value)
            || (run.Index > 0 && line[run.Index - 1] is >= '\u4E00' and <= '\u9FAF' && IsNameOnly?.Invoke(run.Value) == true));

    private bool[] FindKatakanaWords(string line)
    {
        var kept = new bool[line.Length];
        foreach (Match run in KatakanaStretchRegex().Matches(line))
        {
            var text = run.Value;
            char after = run.Index + run.Length < line.Length ? line[run.Index + run.Length] : '\0';
            for (int start = 0; start < text.Length; start++)
            {
                int length = KatakanaWordLength(text, start, start == 0 || kept[run.Index + start - 1],
                    start == 0 && run.Index > 0 && line[run.Index - 1] is >= '\u4E00' and <= '\u9FAF', after);
                if (length == 0) continue;
                Array.Fill(kept, true, run.Index + start, length);
                start += length - 1;
            }
        }

        return kept;
    }

    private int KatakanaWordLength(string run, int start, bool atWordStart, bool afterKanji, char after)
    {
        var whole = run[start..];
        if (atWordStart && whole.Length >= 4 && whole.Contains('ー') && IsNameOnly?.Invoke(whole) == true) return whole.Length;

        for (int length = run.Length - start; length >= 2; length--)
        {
            var word = run.Substring(start, length);
            var rest = run[(start + length)..];
            if (rest.StartsWith('ー') || word.EndsWith("ナイ")) continue;
            if (length == 2)
                return atWordStart && !afterKanji && rest is ("ハ" or "ガ" or "ヲ") && IsLoanword!(word) ? 2 : 0;

            bool known = AfterKatakanaWord.Contains(rest);
            if (IsLoanword!(word) && (atWordStart ? known || length >= 4 || StartsWithParticle(rest) : length >= 4)) return length;
            if (!atWordStart || IsNameOnly?.Invoke(word) != true) continue;
            if (AfterKatakanaName.Contains(rest) || (known && rest.Length > 0 && (length >= 4 || word.Contains('ー'))) || (rest == "ノ" && after is >= '\u4E00' and <= '\u9FAF') || (rest.Length == 0 && after is '様' or '殿' or '達' or '氏' or '家')) return length;
        }

        return 0;
    }

    private static bool StartsWithParticle(string rest) => rest[0] is 'ハ' or 'ガ' or 'ヲ' or 'ニ' or 'ノ' or 'デ' or 'モ';

    private static string ToHiraganaExcept(string line, bool[] kept) =>
        string.Create(line.Length, (line, kept), static (span, state) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                char c = state.line[i];
                span[i] = c is >= 'ァ' and <= 'ヴ' && !state.kept[i] ? (char)(c - 0x60) : c;
            }
        });
}

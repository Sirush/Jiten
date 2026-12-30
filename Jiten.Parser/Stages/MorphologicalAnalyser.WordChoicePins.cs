using Jiten.Core;
using Jiten.Core.Data;

namespace Jiten.Parser;

public partial class MorphologicalAnalyser
{
    /// <summary>Context pins that pick a word, or join a split one, from its neighbours; runs per token inside ApplyContextPins.</summary>
    private void ApplyWordChoicePins(List<WordInfo> wordInfos, int i)
    {
        PinElapsedTimeTatsu(wordInfos, i);
        PinYameru(wordInfos, i);
        JoinKanaNameBeforeHonorific(wordInfos, i);
        JoinNicknameBeforeTte(wordInfos, i);
        JoinMimeticTte(wordInfos, i);
        ReadStemBeforeToiuAsNoun(wordInfos, i);
        PinClauseInitialIya(wordInfos, i);
        RetagBeforeTte(wordInfos, i);
    }

    /// <summary>
    /// Sudachi's readings before quotative って: ない as a prefix, あれ as an interjection, and a bare え-row stem as the
    /// potential verb, although only the godan imperative (入れ, 使え) can stand there.
    /// </summary>
    private void RetagBeforeTte(List<WordInfo> wordInfos, int i)
    {
        var word = wordInfos[i];
        int next = i + 1;
        while (next < wordInfos.Count && wordInfos[next].PartOfSpeech == PartOfSpeech.BlankSpace)
            next++;
        if (next >= wordInfos.Count || !wordInfos[next].Text.StartsWith('っ'))
            return;

        if (word is { Text: "ない", PartOfSpeech: PartOfSpeech.Prefix })
        {
            word.PartOfSpeech = PartOfSpeech.IAdjective;
            word.DictionaryForm = "ない";
        }
        else if (word is { Text: "あれ", PartOfSpeech: PartOfSpeech.Interjection })
        {
            word.PartOfSpeech = PartOfSpeech.Pronoun;
        }
        else if (word is { PartOfSpeech: PartOfSpeech.Verb, PreMatchedWordId: null, Text.Length: >= 2 }
                 && word.DictionaryForm == word.Text + "る"
                 && "えけげせてねべめれ".IndexOf(word.Text[^1]) is var row and >= 0)
        {
            var godan = word.Text[..^1] + "うくぐすつぬぶむる"[row];
            if (HasPrioritizedNonNameCompoundLookup?.Invoke(godan) != true)
                return;

            word.DictionaryForm = godan;
            word.NormalizedForm = godan;
            word.IsImperative = true;
        }
    }

    /// <summary>たって after a counted span is 経って (２年たっても), not the concessive particle.</summary>
    private void PinElapsedTimeTatsu(List<WordInfo> wordInfos, int i)
    {
        var word = wordInfos[i];
        if (word.PreMatchedWordId == null && (word.Text == "たって" || word.DictionaryForm == "たつ")
            && word.Text.StartsWith("たっ", StringComparison.Ordinal) && EndsCountedSpan(wordInfos, i - 1))
            PinVerb(word, 1251100, "たつ", word.Text);
    }

    /// <summary>A number and its unit end at <paramref name="last"/>, whether or not they are one token.</summary>
    private static bool EndsCountedSpan(List<WordInfo> words, int last) =>
        last >= 0
        && ((words[last].Text.Length >= 2 && char.IsDigit(words[last].Text[0]))
            || (last >= 1 && words[last - 1].Text is { Length: > 0 } count
                && (char.IsDigit(count[^1]) || "一二三四五六七八九十百千何数半".Contains(count[^1]))));

    private static readonly HashSet<string> LeftByQuitting =
    [
        "会社", "仕事", "学校", "大学", "高校", "中学", "塾", "部", "部活", "クラブ", "サークル", "バイト", "アルバイト",
        "パート", "職", "職場", "役", "役職", "教師", "教職", "組織", "劇団", "ギルド", "予備校", "事務所", "騎士団"
    ];

    /// <summary>Kana やめる is 止める, which is usually written in kana; 辞める only when a post, school or group is left.</summary>
    private void PinYameru(List<WordInfo> wordInfos, int i)
    {
        var word = wordInfos[i];
        if (word is not { DictionaryForm: "やめる", PreMatchedWordId: null, PartOfSpeech: PartOfSpeech.Verb }
            || !word.Text.StartsWith("やめ", StringComparison.Ordinal))
            return;

        int objectAt = i > 0 && wordInfos[i - 1].Text is "を" or "は" or "も" ? i - 2 : i - 1;
        bool leavesPost = objectAt >= 0 && LeftByQuitting.Contains(wordInfos[objectAt].Text);
        PinVerb(word, leavesPost ? 1318950 : 1310680, "やめる", word.Text, readingIndex: 3);
    }

    /// <summary>No particle precedes an honorific, so a lone kana and a particle there are one name (ゆ|に|くん).</summary>
    private void JoinKanaNameBeforeHonorific(List<WordInfo> wordInfos, int i)
    {
        var word = wordInfos[i];
        if (word.Text.Length != 1 || !JapaneseTextHelper.IsHiragana(word.Text[0]) || i + 2 >= wordInfos.Count
            || wordInfos[i + 1] is not { Text.Length: 1, PartOfSpeech: PartOfSpeech.Particle }
            || wordInfos[i + 2].Text is not ("くん" or "ちゃん")
            || HasCompoundLookup?.Invoke(word.Text + wordInfos[i + 1].Text) != true)
            return;

        AbsorbNext(wordInfos, i, word.Reading + wordInfos[i + 1].Reading);
        word.DictionaryForm = word.Text;
        word.NormalizedForm = word.Text;
        word.PartOfSpeech = PartOfSpeech.Name;
    }

    /// <summary>A kana noun's ん before ったら closes a nickname (めぐみん|ったら); an explanatory ん cannot follow a bare noun.</summary>
    private static void JoinNicknameBeforeTte(List<WordInfo> wordInfos, int i)
    {
        var word = wordInfos[i];
        if (word.PartOfSpeech is not (PartOfSpeech.Name or PartOfSpeech.Noun or PartOfSpeech.CommonNoun)
            || !word.Text.All(JapaneseTextHelper.IsKana)
            || i + 2 >= wordInfos.Count || wordInfos[i + 1].Text != "ん"
            || !wordInfos[i + 2].Text.StartsWith("ったら", StringComparison.Ordinal))
            return;

        AbsorbNext(wordInfos, i, word.Reading + "ン");
        word.DictionaryForm = word.Text;
        word.NormalizedForm = word.Text;
    }

    /// <summary>A mimetic's って before する/なる (キューってなる) is the adverb listed as Xって or Xっと.</summary>
    private void JoinMimeticTte(List<WordInfo> wordInfos, int i)
    {
        var word = wordInfos[i];
        if (i + 2 >= wordInfos.Count || wordInfos[i + 1].Text != "って" || word.Text.Length < 2
            || !word.Text.All(JapaneseTextHelper.IsKana) || wordInfos[i + 2].DictionaryForm is not ("なる" or "する")
            || word.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.IAdjective or PartOfSpeech.Particle
                or PartOfSpeech.Auxiliary or PartOfSpeech.Pronoun
            || TryGetMimeticTte(word.Text) is not var (mimetic, mimeticId))
            return;

        AbsorbNext(wordInfos, i, word.Reading + "ッテ");
        word.DictionaryForm = mimetic;
        word.NormalizedForm = mimetic;
        word.PartOfSpeech = PartOfSpeech.Adverb;
        word.PinTo(mimeticId);
    }

    private (string Form, int WordId)? TryGetMimeticTte(string stem)
    {
        var bare = stem.TrimEnd('ー');
        var tsu = JapaneseTextHelper.IsAllKatakana(bare) ? "ッ" : "っ";
        foreach (var form in new[] { bare + tsu + "と", stem + "って" })
            if (GetNonNameCompoundWordId?.Invoke(NormalizeToHiragana(form)) is { } id)
                return (form, id);
        return null;
    }

    /// <summary>An ichidan stem before っていう is its noun (打ち上げっていう); ichidan imperatives end in ろ or よ.</summary>
    private void ReadStemBeforeToiuAsNoun(List<WordInfo> wordInfos, int i)
    {
        var word = wordInfos[i];
        if (word is not { PartOfSpeech: PartOfSpeech.Verb, PreMatchedWordId: null } || i + 1 >= wordInfos.Count
            || !wordInfos[i + 1].Text.StartsWith("っていう", StringComparison.Ordinal)
            || word.DictionaryForm.Length != word.Text.Length + 1 || !word.DictionaryForm.EndsWith('る')
            || !word.DictionaryForm.StartsWith(word.Text, StringComparison.Ordinal)
            || HasNonNameCompoundLookup?.Invoke(word.Text) != true)
            return;

        word.PartOfSpeech = PartOfSpeech.Noun;
        word.DictionaryForm = word.Text;
        word.NormalizedForm = word.Text;
    }

    /// <summary>A clause-initial いや before だって is "no", not 嫌.</summary>
    private static void PinClauseInitialIya(List<WordInfo> wordInfos, int i)
    {
        var word = wordInfos[i];
        if (word is not { Text: "いや", PreMatchedWordId: null } || i + 1 >= wordInfos.Count
            || wordInfos[i + 1].Text != "だって" || (i > 0 && !IsNonWordToken(wordInfos[i - 1])))
            return;

        word.PartOfSpeech = PartOfSpeech.Interjection;
        word.PinTo(2857380);
    }
}

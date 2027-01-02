using Jiten.Core;
using Jiten.Core.Data;

namespace Jiten.Parser.NameDiscovery;

/// <summary>Marks one-kanji character names that are also ordinary words (空, 優, 春) from how often the word is addressed, speaks or owns a face and a voice.</summary>
internal static class SingleKanjiNames
{
    private const int MinAddressed = 3;
    private const double MostlyAddressedRate = 0.5;
    private const int MinAddressedAlone = 4;
    private const double MinAddressedAloneRate = 0.1;
    private const int MinPersonUses = 5;
    private const double MinPersonRate = 0.05;
    private const double MinPersonOrCalledRate = 0.1;
    private const int MinUsesPerKind = 2;

    /// <summary>People, roles, animals and pronouns: they take さん, speak and own a face without being a name.</summary>
    private const string NeverNames =
        "私俺僕君彼誰皆我余朕己自他何人者方女男子父母兄姉弟妹娘息妻夫嫁婿孫甥姪婆爺親友敵味客嬢侍将兵賊霊鬼神王姫妃帝主長員師医官童坊僧尼巫奴達様殿氏卿族家店社校館屋" +
        "犬猫鳥魚虫熊兎狐狸猿鹿羊牛馬豚鶏亀蛇狼鼠獣" +
        "一二三四五六七八九十百千万億兆零第年日時分秒回番目今昔次前後先隣上下中内外間奥際度頃物事所的号本" +
        "大小新旧老諸両全各別無非未副元";

    /// <summary>The word itself is too common to be read as a person anywhere but before さん, even in a work with a character called 心.</summary>
    private const string NamesOnlyWhenAddressed = "心";

    /// <summary>礼は言う and 礼の言葉 look like a person speaking, so only being addressed counts.</summary>
    private const string SaidThings = "礼";

    /// <summary>渡さん and 流さん are the spoken 渡さない and 流さない.</summary>
    private const string NegativeVerbStems = "渡流貸出殺許返隠倒逃離話直消残回押刺指差写移治試冷起落越通申正示表汚壊崩降外冒足明動鳴散照";

    private sealed class Tally
    {
        public int Uses;
        public int Addressed;
        public int Acting;
        public int Owning;
        public int Called;
    }

    public static void Apply(List<List<SentenceInfo>> allTexts, IReadOnlySet<string>? excludedNames, IReadOnlySet<string>? curatedNames)
    {
        var tallies = new Dictionary<string, Tally>(StringComparer.Ordinal);
        foreach (var sentence in allTexts.SelectMany(static s => s))
        {
            for (int i = 0; i < sentence.Words.Count; i++)
            {
                if (!CanBeName(sentence, i))
                    continue;

                var text = sentence.Words[i].word.Text;
                if (!tallies.TryGetValue(text, out var tally))
                    tallies[text] = tally = new Tally();
                tally.Uses++;
                if (IsAddressed(sentence.Words, i))
                {
                    if (!IsPartOfTitle(sentence, i))
                        tally.Addressed++;
                    continue;
                }

                if (SaidThings.Contains(text[0]))
                    continue;

                var cues = NameCandidateExtractor.CuesAround(sentence.Text, sentence.Words[i].position, sentence.Words[i].length);
                if (cues.Acts) tally.Acting++;
                else if (cues.Owns) tally.Owning++;
                else if (cues.IsCalled) tally.Called++;
            }
        }

        var names = tallies.Where(static t => IsName(t.Value)).Select(static t => t.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var sentence in allTexts.SelectMany(static s => s))
        {
            for (int i = 0; i < sentence.Words.Count; i++)
            {
                var word = sentence.Words[i].word;
                bool isName = names.Contains(word.Text);
                if (!CanBeName(sentence, i, mayTouchWords: isName) || excludedNames?.Contains(word.Text) == true || curatedNames?.Contains(word.Text) == true)
                    continue;

                bool canApply = IsAddressed(sentence.Words, i)
                    ? isName || (sentence.Words[i + 1].word.Text != "さん" && !IsPartOfTitle(sentence, i))
                    : isName && !NamesOnlyWhenAddressed.Contains(word.Text) && !IsDated(sentence.Text, sentence.Words[i].position);
                if (!canApply)
                    continue;

                word.PinTo(null);
                word.IsPersonNameContext = true;
                word.IsDiscoveredName = true;
            }
        }
    }

    private static bool IsName(Tally t)
    {
        if (t.Addressed >= MinAddressed && t.Addressed + t.Called >= t.Uses * MostlyAddressedRate)
            return true;

        int person = t.Addressed + t.Acting + t.Owning;
        if (person < MinPersonUses || person < t.Uses * MinPersonRate || person + t.Called < t.Uses * MinPersonOrCalledRate)
            return false;

        int kinds = (t.Addressed >= MinUsesPerKind ? 1 : 0) + (t.Acting >= MinUsesPerKind ? 1 : 0) + (t.Owning >= MinUsesPerKind ? 1 : 0);
        return kinds >= 2 || (t.Addressed >= MinAddressedAlone && t.Addressed >= t.Uses * MinAddressedAloneRate);
    }

    /// <summary>虎の穴様 is a shop.</summary>
    private static bool IsPartOfTitle(SentenceInfo sentence, int index) =>
        sentence.Words[index + 1].word.Text == "様" && sentence.Words[index].position > 0 && sentence.Text[sentence.Words[index].position - 1] == 'の';

    /// <summary>一昨年の春 is the season, also in a work about a girl called 春.</summary>
    private static bool IsDated(string text, int position) => position > 1 && text[position - 1] == 'の' && text[position - 2] is '年' or '月';

    /// <summary>Subtitles run lines together (島|航海長), so a known name may stand against a longer word; one kanji beside another is more likely a cut word.</summary>
    private static bool CanBeName(SentenceInfo sentence, int index, bool mayTouchWords = false)
    {
        var words = sentence.Words;
        var word = words[index].word;
        if (word.Text is not [var kanji] || word.IsDiscoveredName || !JapaneseTextHelper.IsKanji(kanji) || NeverNames.Contains(kanji))
            return false;
        if (word.PartOfSpeech is not (PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Name or PartOfSpeech.Unknown
            or PartOfSpeech.NaAdjective or PartOfSpeech.Prefix or PartOfSpeech.Suffix or PartOfSpeech.NounSuffix or PartOfSpeech.Counter))
            return false;

        if (index > 0 && NameDiscoveryRuntime.IsAdjacent(words, index))
        {
            var before = words[index - 1].word;
            if (before.Text.Length == 0 || before.Text is "お" or "ご" or "御" || before.PartOfSpeech is PartOfSpeech.Prefix or PartOfSpeech.Numeral
                || JapaneseTextHelper.IsNumeralChar(before.Text[^1]))
                return false;
            bool isSurname = before.IsPersonNameContext || before.HasPartOfSpeechSection(PartOfSpeechSection.PersonName);
            bool isLongerWord = mayTouchWords && before.Text.Length > 1 && JapaneseTextHelper.IsKanji(before.Text[^1]);
            if (IsKanjiOrKatakana(before.Text[^1]) && !isSurname && !isLongerWord)
                return false;
        }

        if (index + 1 >= words.Count || !NameDiscoveryRuntime.IsAdjacent(words, index + 1))
            return true;
        var after = words[index + 1].word;
        return after.Text.Length == 0 || (mayTouchWords && after.Text.Length > 1) || !IsKanjiOrKatakana(after.Text[0]) || after.Text == "達" || IsAddressed(words, index);
    }

    private static bool IsAddressed(List<(WordInfo word, int position, int length)> words, int index) =>
        index + 1 < words.Count
        && NameDiscoveryRuntime.IsAdjacent(words, index + 1)
        && !(NegativeVerbStems.Contains(words[index].word.Text) && words[index + 1].word.Text.EndsWith("さん", StringComparison.Ordinal))
        && (NameDiscoveryRuntime.IsHonorificSuffix(words[index + 1].word)
            || words[index + 1].word.Text is "先輩" or "先生" or "兄さん" or "姉さん" or "兄ちゃん" or "姉ちゃん");

    private static bool IsKanjiOrKatakana(char c) => JapaneseTextHelper.IsKanji(c) || c is '々' or (>= 'ァ' and <= 'ヴ') or 'ー';
}

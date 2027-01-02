using System.Runtime.CompilerServices;
using System.Collections.Frozen;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.Scoring;

namespace Jiten.Parser;

public partial class MorphologicalAnalyser
{
    // Clock hours force native readings (四時=よじ, 九時=くじ) that Sudachi's per-token onyomi can't produce.
    private static readonly Dictionary<string, (int WordId, string Reading)> HourPins = new()
    {
        // 一時 is absent: numeral context can't separate いちじ/いっとき/ひととき, and scoring handles o'clock.
        ["二時"] = (2612170, "ニジ"),
        ["三時"] = (1300520, "サンジ"),
        ["四時"] = (1307230, "ヨジ"),
        ["五時"] = (2845367, "ゴジ"),
        ["六時"] = (2583620, "ロクジ"),
        ["七時"] = (2845363, "シチジ"),
        ["八時"] = (2845368, "ハチジ"),
        ["九時"] = (2845349, "クジ"),
        ["十時"] = (2845369, "ジュウジ"),
        ["十一時"] = (2845370, "ジュウイチジ"),
        ["十二時"] = (1334960, "ジュウニジ"),
        ["零時"] = (1557690, "レイジ"),
    };

    // Duration readings for numeral+分/日/月 homographs, applied only before a temporal anchor.
    private static readonly FrozenDictionary<string, (int WordId, byte ReadingIndex)> TemporalDurationPins = new Dictionary<string, (int WordId, byte ReadingIndex)>
    {
        ["一分"] = (1166290, 1),
        ["１分"] = (1166290, 0),
        ["十分"] = (1335070, 1),
        ["１０分"] = (1335070, 0),
        ["五分"] = (2039350, 1),
        ["５分"] = (2039350, 0),
        ["二分"] = (2219180, 1),
        ["２分"] = (2219180, 0),
        ["三分"] = (1814040, 1),
        ["３分"] = (1814040, 0),
        ["四分"] = (2863218, 1),
        ["４分"] = (2863218, 0),
        ["六分"] = (2056150, 1),
        ["６分"] = (2056150, 0),
        ["七分"] = (2864067, 1),
        ["７分"] = (2864067, 0),
        ["何分"] = (1189320, 0),
        ["一月"] = (1162130, 0),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly HashSet<string> TemporalAnchorTexts =
        ["前", "後", "間", "ぐらい", "くらい", "ほど", "経つ", "経った", "経って", "待っ"];

    private static void ApplyCounterPins(List<WordInfo> wordInfos, int i)
    {
        var word = wordInfos[i];

        if (word is { Text: "つ", PartOfSpeech: PartOfSpeech.Suffix })
            word.PartOfSpeech = PartOfSpeech.Counter;

        if (word is { PartOfSpeech: PartOfSpeech.Suffix } &&
            word.HasPartOfSpeechSection(PartOfSpeechSection.Counter))
            word.PartOfSpeech = PartOfSpeech.Counter;

        // 人 after a numeral is にん; both じん and にん fit a Suffix tag (６５億人) and scoring picks じん.
        if (word is { Text: "人", PartOfSpeech: PartOfSpeech.Suffix } && i > 0 && IsNumeralToken(wordInfos[i - 1]))
            word.PartOfSpeech = PartOfSpeech.Counter;

        // 度 after a numeral is the counter ど (１０度), never たび.
        if (word is { Text: "度", PreMatchedWordId: null } &&
            i > 0 && AdjacentWordScorer.IsNumericSurface(wordInfos[i - 1].Text))
        {
            word.PinTo(1445160, 0);
        }

        // Suffix 色 is いろ (空色) except after a numeral (三色); しょく compounds (特色) are matched whole.
        if (word is { Text: "色", PartOfSpeech: PartOfSpeech.Suffix } && !(i > 0 && IsNumeralToken(wordInfos[i - 1])))
            word.PartOfSpeech = PartOfSpeech.Noun;

        // Sudachi tags いつ as numeral 五 before a counter (いつ匹); standalone いつ is 何時, as 五 lives only in compounds (五日).
        if (word is { Text: "いつ", PartOfSpeech: PartOfSpeech.Noun }
            && word.PartOfSpeechSection1 == PartOfSpeechSection.Numeral)
            word.PartOfSpeech = PartOfSpeech.Pronoun;

        // A lone counter 重 before a noun is the prefix じゅう "heavy" (重戦車); real counters stay compounds (二重).
        // Stays code: depends on the Suffix→Counter reassignment above, which a Cleanup rewrite rule would precede.
        if (word is { Text: "重", PartOfSpeech: PartOfSpeech.Counter } &&
            i + 1 < wordInfos.Count &&
            wordInfos[i + 1].PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun)
        {
            word.PartOfSpeech = PartOfSpeech.Prefix;
            word.Reading = "ジュウ";
            word.DictionaryForm = "重";
            word.NormalizedForm = "重";
            word.PinTo(2108240);
        }

        // Kana め after a counted number (２回め) is ordinal 目, which the suffix filter drops; 奴/め follows plain nouns (馬鹿め).
        if (word is { Text: "め", PartOfSpeech: PartOfSpeech.Suffix } && i > 0)
        {
            static bool StartsWithNumber(string t) => t.Length > 0 && JapaneseTextHelper.IsNumeralChar(t[0]);
            static bool IsNumeral(WordInfo w) =>
                IsNumeralToken(w) || w.HasPartOfSpeechSection(PartOfSpeechSection.Amount) || StartsWithNumber(w.Text);

            var prevCtr = wordInfos[i - 1];
            bool prevIsCounterLike = prevCtr.PartOfSpeech is PartOfSpeech.Counter ||
                                     prevCtr.HasPartOfSpeechSection(PartOfSpeechSection.Counter) ||
                                     prevCtr.HasPartOfSpeechSection(PartOfSpeechSection.PossibleCounterWord);
            // CombineAmounts may fuse the number in (２回|め) and drop the counter tag, or leave it separate (３|機|め).
            bool fusedAmount = prevCtr.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Counter or PartOfSpeech.Numeral
                               && StartsWithNumber(prevCtr.Text) && prevCtr.Text.Length > 1;
            bool counterAfterNumber = prevIsCounterLike && i > 1 && IsNumeral(wordInfos[i - 2]);
            bool isPersonName = prevCtr.HasPartOfSpeechSection(PartOfSpeechSection.PersonName);
            if (!isPersonName && (fusedAmount || counterAfterNumber))
                PinOrdinalMe(word);
        }

        // 目 after a 〜つ counter (三つ目) is ordinal "-th", not the compound noun "three-eyed being".
        if (word is { Text: "目", PartOfSpeech: PartOfSpeech.Suffix } && i > 0
            && wordInfos[i - 1].Text.EndsWith("つ", StringComparison.Ordinal)
            && wordInfos[i - 1].Text.Length > 1
            && TakesOrdinalMeAfterTsu(wordInfos[i - 1].Text[0]))
            PinOrdinalMe(word);

        // 目 after counted people is ordinal too, never 目じゃない "no match for" (１９人目じゃない).
        if (word is { Text: "目", PartOfSpeech: PartOfSpeech.Suffix, PreMatchedWordId: null } && i > 0
            && wordInfos[i - 1].Text.EndsWith('人')
            && AdjacentWordScorer.IsNumericSurface(wordInfos[i - 1].Text.Length > 1 ? wordInfos[i - 1].Text[..^1]
                : i > 1 ? wordInfos[i - 2].Text : null))
            PinOrdinalMe(word);
    }

    // Moves i when a numeral token is merged into or split out of the current token.
    private void FixNumeralReadings(List<WordInfo> wordInfos, ref int i)
    {
        var word = wordInfos[i];

        // 後 before a numeral or quantity adverb is アト "more" (後何年, 後少し).
        if (word is { Text: "後", Reading: "ゴ" } &&
            i + 1 < wordInfos.Count &&
            (IsNumeralToken(wordInfos[i + 1]) ||
             wordInfos[i + 1].Text.StartsWith("もう", StringComparison.Ordinal) ||
             wordInfos[i + 1].Text is "少し" or "すこし" or "ちょっと" or "わずか"))
        {
            word.Reading = "アト";
        }

        // 項 after a numeral is the counter こう (第２項), not うなじ "nape".
        if (word is { Text: "項", Reading: "コウ" } && i > 0 && IsNumeralToken(wordInfos[i - 1]))
        {
            word.PinTo(1282980);
        }

        // Numeral+分/日/月 before a temporal anchor is a duration (十分後 = じっぷん); punctuation blocks it (十分、間を置いて).
        if (word.PreMatchedWordId == null
            && (TemporalDurationPins.ContainsKey(word.Text) || word.Text is "分" or "日" or "月"))
        {
            int anchorIdx = i + 1;
            while (anchorIdx < wordInfos.Count && wordInfos[anchorIdx].PartOfSpeech == PartOfSpeech.BlankSpace)
                anchorIdx++;
            bool anchored = anchorIdx < wordInfos.Count
                && (TemporalAnchorTexts.Contains(wordInfos[anchorIdx].Text)
                    || wordInfos[anchorIdx].Text.StartsWith("待っ", StringComparison.Ordinal)
                    || wordInfos[anchorIdx].Text.StartsWith("経っ", StringComparison.Ordinal));
            anchored |= word.Text.EndsWith('分') && CountsMinutes(wordInfos, i, anchorIdx);
            if (anchored)
            {
                if (TemporalDurationPins.TryGetValue(word.Text, out var durationPin))
                {
                    word.PinTo(durationPin.WordId, durationPin.ReadingIndex);
                }
                else if (word.Text is "分" or "日" or "月" && i > 0
                         && TemporalDurationPins.TryGetValue(wordInfos[i - 1].Text + word.Text, out var pairPin))
                {
                    AbsorbPreviousNumeral(wordInfos, i, wordInfos[i - 1].Reading + word.Reading, pairPin.WordId,
                        pairPin.ReadingIndex);
                    i--;
                }
            }
        }

        // Numeral + 時 merges here; split, the recombiner steals digits (十二|時 → 十 + 二時) and 四+時 reads シジ.
        if (word is { Text: "時", Reading: "ジ", PreMatchedWordId: null } && i > 0
            && HourPins.TryGetValue(wordInfos[i - 1].Text + "時", out var hourPin))
        {
            AbsorbPreviousNumeral(wordInfos, i, hourPin.Reading, hourPin.WordId);
            i--;
        }

        // In N分のN (四分の一) 分 is the part-noun ぶん, not minutes; frames that are entries (三分の一) stay whole.
        if (word.PreMatchedWordId == null && word.Text.Length >= 2 && word.Text.EndsWith('分')
            && word.Text[..^1].All(c => JapaneseTextHelper.IsNumeralChar(c))
            && i + 2 < wordInfos.Count && wordInfos[i + 1].Text == "の"
            && wordInfos[i + 2].Text.Length > 0 && JapaneseTextHelper.IsNumeralChar(wordInfos[i + 2].Text[0])
            && HasNonNameCompoundLookup?.Invoke(word.Text + "の" + wordInfos[i + 2].Text) != true)
        {
            var numeralText = word.Text[..^1];
            var reading = word.Reading ?? "";
            var numeralReading = reading.EndsWith("ブン", StringComparison.Ordinal) ? reading[..^2]
                : reading.EndsWith("プン", StringComparison.Ordinal) || reading.EndsWith("フン", StringComparison.Ordinal)
                    ? reading[..^2]
                    : "";
            var numeral = word.Recut(numeralText, numeralReading, pos: PartOfSpeech.Noun, end: word.At(numeralText.Length));
            word.SetText("分");
            word.DictionaryForm = "分";
            word.NormalizedForm = "分";
            word.StartOffset = numeral.EndOffset;
            PinFractionBun(word);
            wordInfos.Insert(i, numeral);
            i++;
        }

        // Gated on the frame, not the reading: Sudachi reads a split 分 inconsistently (フン in 七|分|の|一).
        if (word is { Text: "分", PreMatchedWordId: null } && i > 0 && i + 2 < wordInfos.Count
            && wordInfos[i - 1].Text.Length > 0
            && wordInfos[i - 1].Text.All(c => JapaneseTextHelper.IsNumeralChar(c))
            && wordInfos[i + 1].Text == "の"
            && wordInfos[i + 2].Text.Length > 0 && JapaneseTextHelper.IsNumeralChar(wordInfos[i + 2].Text[0])
            && HasNonNameCompoundLookup?.Invoke(wordInfos[i - 1].Text + "分の" + wordInfos[i + 2].Text) != true)
            PinFractionBun(word);

        if (word.PreMatchedWordId == null && i > 0 && CounterWordIds.TryGetValue(word.Text, out var counterId)
            && AdjacentWordScorer.IsNumericSurface(wordInfos[i - 1].Text)
            && !(word.Text == "分" && i + 1 < wordInfos.Count && wordInfos[i + 1].Text == "の")
            && (wordInfos[i - 1].Text == "十二" && word.Text == "分"
                || HasNonNameCompoundLookup?.Invoke(wordInfos[i - 1].Text + word.Text) != true))
            word.PinTo(counterId, guards: word.Text is "分" or "人" ? PinGuards.Compounds : PinGuards.None);

        if (word is { Text: "何", PreMatchedWordId: null }
            && wordInfos.Skip(i + 1).FirstOrDefault(w => w.PartOfSpeech != PartOfSpeech.BlankSpace) is { Text.Length: 1, PartOfSpeech: PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                or PartOfSpeech.Suffix or PartOfSpeech.Counter } counted
            && (counted.Text is "曲" or "章" or "円" || HasCounterSenseLookup?.Invoke(counted.Text) == true))
            word.PinTo(2846738, 0);

        if (word is { Text: "二十", PreMatchedWordId: null }
            && (i > 0 && IsNumeralToken(wordInfos[i - 1])
                || i + 1 < wordInfos.Count && wordInfos[i + 1] is
                {
                    Text: not ("過ぎ" or "すぎ" or "前" or "前後" or "頃" or "ごろ"),
                    PartOfSpeech: PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Suffix or PartOfSpeech.Counter
                        or PartOfSpeech.Numeral
                }))
            word.PinTo(1462000, 1);
    }

    /// <summary>The counter entry of a kanji that alone is another word (名 な, 体 からだ, 話 はなし).</summary>
    private static readonly FrozenDictionary<string, int> CounterWordIds = new Dictionary<string, int>
    {
        ["名"] = 2153790, ["体"] = 1409150, ["話"] = 2100460, ["歳"] = 1294940, ["日"] = 2083100, ["時"] = 2020680,
        ["人"] = 2149890, ["軒"] = 2078590, ["分"] = 1502840,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly HashSet<string> WordsBeforeMinutes =
        ["あと", "後", "残り", "たった", "約", "ほんの", "わずか", "徒歩", "ラスト"];

    private static readonly HashSet<string> WordsAfterMinutes =
        ["だけ", "以内", "足らず", "おき", "ごと", "しか", "ばかり", "弱", "強", "遅れ", "前後"];

    /// <summary>五分, 三分, 二分 and 一分 are minutes unless the sentence shares, splits or grades something (五分に戦う, 二分する, 一分の隙); 十分 is "enough" unless it is measured.</summary>
    private static bool CountsMinutes(List<WordInfo> wordInfos, int i, int nextIdx)
    {
        int start = wordInfos[i].Text == "分" ? i - 1 : i;
        if (start < 0) return false;

        string amount = start == i ? wordInfos[i].Text : wordInfos[start].Text + "分";
        string prev = start > 0 ? wordInfos[start - 1].Text : "";
        string next = nextIdx < wordInfos.Count ? wordInfos[nextIdx].Text : "";
        string afterNext = nextIdx + 1 < wordInfos.Count ? wordInfos[nextIdx + 1].Text : "";

        if (next == "の" && afterNext.Length > 0 && JapaneseTextHelper.IsNumeralChar(afterNext[0])) return false;
        if (char.IsDigit(amount[0]) || prev.EndsWith('時') || WordsBeforeMinutes.Contains(prev) || WordsAfterMinutes.Contains(next))
            return true;
        if (next.StartsWith('咲') || next.StartsWith('化')) return false;

        return amount switch
        {
            "五分" => next is not ("に" or "五分" or "五") && prev != "五分" && !(next == "と" && afterNext.StartsWith('五'))
                      && (prev != "と" || next is "以上" or "ほど" or "くらい" or "も"),
            "三分" or "二分" => !(next.Length > 0 && next[0] is 'し' or 'す' or 'さ') && !(next == "の" && afterNext == "理"),
            "一分" => next is not ("の" or "一厘") && prev != "の",
            "十分" => next == "も" || next == "と" && afterNext.Length > 0 && afterNext[0] is 'し' or 'た' or '経',
            _ => false
        };
    }

    private static void PinOrdinalMe(WordInfo word)
    {
        word.DictionaryForm = "目";
        word.NormalizedForm = "目";
        word.PinTo(1604890, 0, guards: PinGuards.Compounds);
    }

    private static void PinFractionBun(WordInfo word)
    {
        word.Reading = "ブン";
        word.PinTo(1502860, guards: PinGuards.Compounds);
    }

    // The caller must step i back.
    private static void AbsorbPreviousNumeral(List<WordInfo> wordInfos, int i, string reading, int wordId,
                                              byte? readingIndex = null, [CallerMemberName] string source = "")
    {
        var word = wordInfos[i];
        var numeral = wordInfos[i - 1];
        word.SetText(numeral.Text + word.Text);
        word.Reading = reading;
        word.StartOffset = numeral.StartOffset;
        word.PartOfSpeech = PartOfSpeech.Noun;
        word.DictionaryForm = word.Text;
        word.NormalizedForm = word.Text;
        word.PinTo(wordId, readingIndex, source: source);
        wordInfos.RemoveAt(i - 1);
    }

    private static bool IsNumeralToken(WordInfo w) =>
        w.PartOfSpeech == PartOfSpeech.Numeral || w.HasPartOfSpeechSection(PartOfSpeechSection.Numeral);

    // 一つ目/二つ目 have their own ordinal entries.
    private static bool TakesOrdinalMeAfterTsu(char c) =>
        c is not ('一' or '二' or '１' or '２') && JapaneseTextHelper.IsNumeralChar(c);
}

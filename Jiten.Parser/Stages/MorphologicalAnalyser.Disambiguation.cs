using System.Runtime.CompilerServices;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser.Scoring;

namespace Jiten.Parser;

public partial class MorphologicalAnalyser
{
    private List<WordInfo> ApplyContextPins(List<WordInfo> wordInfos)
    {
        for (int i = wordInfos.Count - 1; i >= 0; i--)
        {
            var word = wordInfos[i];
            // Kana ツバ is 唾, or 鍔 near 刀の/帽子; both pinned, as the context-blind word cache reuses whichever was cached first.
            if (word.Text is "ツバ" or "つば" && word.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun)
            {
                bool swordContext = i >= 2 && wordInfos[i - 1].Text == "の"
                    && wordInfos[i - 2].Text is "刀" or "剣" or "太刀" or "刃";
                bool hatContext = false;
                for (int k = Math.Max(0, i - 2); k < Math.Min(wordInfos.Count, i + 5) && !hatContext; k++)
                    hatContext = wordInfos[k].Text.Contains("帽子", StringComparison.Ordinal);
                word.PinTo(swordContext || hatContext ? 1433790 : 1408410);
            }

            // Verb 連用形 + 方 is かた "way of doing", never ほう.
            if (word.Text.Length >= 3 && word.Text[^1] == '方' && word.PreMatchedWordId == null
                && word.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                && HasNonNameCompoundLookup?.Invoke(word.Text) != true
                && TryGetRenyoukeiVerb(word.Text[..^1]) is { } stemVerb)
            {
                var stemText = word.Text[..^1];
                int cut = word.At(stemText.Length);
                wordInfos.Insert(i + 1, word.Recut("方", "カタ", pos: PartOfSpeech.Noun, start: cut).PinTo(1516925, 0));
                word.SetText(stemText);
                word.DictionaryForm = stemVerb;
                word.NormalizedForm = stemVerb;
                word.Reading = word.Reading is { Length: > 2 } r && r.EndsWith("カタ", StringComparison.Ordinal) ? r[..^2] : "";
                word.PartOfSpeech = PartOfSpeech.Verb;
                word.PartOfSpeechSection1 = PartOfSpeechSection.None;
                word.EndOffset = cut;
            }
            else if (word is { Text: "方", PreMatchedWordId: null } && i > 0
                     && wordInfos[i - 1].PartOfSpeech == PartOfSpeech.Verb
                     && ((TryGetRenyoukeiVerb(wordInfos[i - 1].Text) is { } wayVerb
                          && (wayVerb == wordInfos[i - 1].DictionaryForm || !wordInfos[i - 1].Text.EndsWith('い')))
                         || (wordInfos[i - 1].Text.EndsWith('た') && i + 1 < wordInfos.Count
                             && wordInfos[i + 1].Text is "は" or "です" or "の")))
            {
                word.PinTo(1516925, 0);
            }

            // The user-dic やしない makes Sudachi misread the ichidan stem before it (バレ[地名]); it only follows a 連用形.
            if (i + 1 < wordInfos.Count && wordInfos[i + 1].Text == "やしない"
                && word.PartOfSpeech is not PartOfSpeech.Verb && word.PreMatchedWordId == null
                && word.Text.Length >= 2 && HasVerbOrAdjectiveLookup?.Invoke(NormalizeToHiragana(word.Text) + "る") == true)
            {
                word.PartOfSpeech = PartOfSpeech.Verb;
                word.ClearSections();
                word.DictionaryForm = word.Text + "る";
                word.NormalizedForm = word.Text + "る";
            }

            ApplyWordChoicePins(wordInfos, i);

            // "Ouch" あいた stands alone; before a noun or まま it is 開く's past (あいたままの扉).
            if (word is { Text: "あいた", PartOfSpeech: PartOfSpeech.Interjection, PreMatchedWordId: null }
                && i + 1 < wordInfos.Count
                && wordInfos[i + 1].PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Adverb
                && wordInfos[i + 1].Text is { Length: > 0 } nextText
                && (JapaneseTextHelper.IsKanji(nextText[0]) || (JapaneseTextHelper.IsKana(nextText[0]) && nextText[0] is not ('っ' or 'ッ'))))
            {
                word.PartOfSpeech = PartOfSpeech.Verb;
                word.DictionaryForm = "あく";
                word.NormalizedForm = "開く";
                word.PinTo(1586270, 3, conjugations: PinnedConjugationProcess(word.Text, "あく"));
            }

            // Kana さらう defaults to 攫う (さらわれた, 話題をさらう); 浚う needs a dredging object, 復習う a memory/lines one.
            if (word.DictionaryForm == "さらう" && word.PreMatchedWordId == null
                && word.PartOfSpeech is PartOfSpeech.Verb or PartOfSpeech.Unknown
                && word.Text.StartsWith("さら", StringComparison.Ordinal))
            {
                string? contextWord = null;
                for (int k = Math.Max(0, i - 3); k < i && contextWord == null; k++)
                    if (wordInfos[k].Text is "川" or "池" or "溝" or "ドブ" or "どぶ" or "底" or "川底" or "泥" or "井戸" or "砂" or "堀"
                        or "記憶" or "情報" or "復習" or "稽古" or "練習" or "台詞" or "セリフ" or "楽譜" or "曲" or "資料" or "内容")
                        contextWord = wordInfos[k].Text;

                var (sarauId, sarauReading) = contextWord switch
                {
                    null => (1593870, (byte)3),
                    "記憶" or "情報" or "復習" or "稽古" or "練習" or "台詞" or "セリフ" or "楽譜" or "曲" or "資料" or "内容" => (1500810, (byte)2),
                    _ => (1593865, (byte)2),
                };
                word.PinTo(sarauId, sarauReading, PinnedConjugationProcess(word.Text, "さらう"));
            }

            // Utterance-initial ねえ before a pause or name is "hey" (ねえ、悟); the negation ねえ follows content (金なんてねえ).
            if (word.Text is "ねえ" or "ねぇ" && word.PartOfSpeech == PartOfSpeech.Interjection
                && AtClauseStart(wordInfos, i)
                && (FollowedByPunctuationOrEnd(wordInfos, i)
                    || wordInfos[i + 1].PartOfSpeech is PartOfSpeech.Name or PartOfSpeech.Pronoun
                    || PosMapper.IsNameLikeSudachiNoun(wordInfos[i + 1].PartOfSpeech,
                        wordInfos[i + 1].PartOfSpeechSection1, wordInfos[i + 1].PartOfSpeechSection2,
                        wordInfos[i + 1].PartOfSpeechSection3))
                && word.PreMatchedWordId == null)
            {
                word.DictionaryForm = "ねえ";
                word.NormalizedForm = "ねえ";
                word.PinTo(2029080);
            }

            // Kana いける read as 行く's potential is 行ける "to be good", not 生ける; いけない is its own entry, imperatives stay 行く.
            if (word.PartOfSpeech == PartOfSpeech.Verb && word.PreMatchedWordId == null
                && word.Text.StartsWith("いけ", StringComparison.Ordinal)
                && !IkenaiNegativeHeads.Any(h => word.Text.StartsWith(h, StringComparison.Ordinal))
                && word.DictionaryForm == "いける")
            {
                // After a te-form it is the auxiliary 〜ていく's potential (ついていけず).
                bool afterTeForm = i > 0 && wordInfos[i - 1].Text.Length > 0 && wordInfos[i - 1].Text[^1] is 'て' or 'で';
                if (word.IsImperative)
                    PinVerb(word, 1578850, "行く", "いけ", "いく");
                else if (afterTeForm)
                    PinVerb(word, 1578850, "行く", word.Text, "いく");
                else
                    PinVerb(word, 1631370, "いける", word.Text);
            }

            // Kana いった/いったら right after quotative って reports speech (しばらくっていったら), so it is 言う, not 行く.
            if (word.Text.StartsWith("いっ", StringComparison.Ordinal) && word.Text.Length > 2
                && word.DictionaryForm is "いく" or "行く"
                && word.PartOfSpeech == PartOfSpeech.Verb
                && i > 0 && wordInfos[i - 1] is { Text: "って", PartOfSpeech: PartOfSpeech.Particle }
                && word.PreMatchedWordId == null)
                PinVerb(word, 1587040, "言う", word.Text, "いう");

            // 出られな|いって is ない + って: Sudachi lets いく steal ない's final mora.
            if (word.Text == "いって" && word.DictionaryForm is "いく" or "行く"
                && i > 0 && wordInfos[i - 1] is { Text: "な", PartOfSpeech: PartOfSpeech.Auxiliary } naAux)
            {
                naAux.SetText("ない");
                naAux.DictionaryForm = "ない";
                naAux.NormalizedForm = "ない";
                naAux.Reading = "ナイ";
                word.SetText("って");
                word.DictionaryForm = "って";
                word.NormalizedForm = "って";
                word.Reading = "ッテ";
                word.PartOfSpeech = PartOfSpeech.Particle;
                word.PinTo(null);
            }

            // A single kanji clipped in an exclamation (痛ぇぇ！, 暗っ！) is the i-adjective, not the noun/suffix homograph.
            if (word.Text.Length == 1 && word.Text[0] is >= '一' and <= '鿿'
                && word.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun or PartOfSpeech.Suffix
                && (i == 0 || wordInfos[i - 1].PartOfSpeech is PartOfSpeech.SupplementarySymbol
                    or PartOfSpeech.Symbol or PartOfSpeech.Interjection or PartOfSpeech.BlankSpace)
                && NextNonSplitMarker(wordInfos, i) is var clipNext
                && clipNext < wordInfos.Count
                && wordInfos[clipNext].PartOfSpeech is PartOfSpeech.SupplementarySymbol or PartOfSpeech.Symbol
                && wordInfos[clipNext].Text.Length > 0
                && wordInfos[clipNext].Text[0] is 'ぇ' or 'ェ' or 'っ' or 'ッ' or 'ー'
                // Exclamations clip only common adjectives: 今っ！ is the noun 今, not the rare 今い.
                && GetNonNameCompoundWordId?.Invoke(word.Text + "い") is { } clippedAdjId
                && GetNonNameCompoundFrequencyRank?.Invoke(word.Text + "い") is { } clippedAdjRank
                && clippedAdjRank <= 5000)
            {
                word.PartOfSpeech = PartOfSpeech.IAdjective;
                word.DictionaryForm = word.Text + "い";
                word.NormalizedForm = word.Text + "い";
                word.PinTo(clippedAdjId);
            }

            // Single kanji listed with another (仁も義も智も) are concepts Sudachi name-tags (智→サトシ); a name partner (太郎と智) is not.
            if (word.PartOfSpeech is PartOfSpeech.Noun && word.Text.Length == 1
                && JapaneseTextHelper.IsKanji(word.Text[0]) && word.PreMatchedWordId == null
                && ((i >= 2
                     && wordInfos[i - 1] is { PartOfSpeech: PartOfSpeech.Particle, Text: "も" or "と" or "や" }
                     && wordInfos[i - 2].Text.Length == 1
                     && JapaneseTextHelper.IsKanji(wordInfos[i - 2].Text[0])
                     && wordInfos[i - 2].PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun)
                    || (i + 2 < wordInfos.Count
                        && wordInfos[i + 1] is { PartOfSpeech: PartOfSpeech.Particle, Text: "も" or "と" or "や" }
                        && wordInfos[i + 2].Text.Length == 1
                        && JapaneseTextHelper.IsKanji(wordInfos[i + 2].Text[0])
                        && wordInfos[i + 2].PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun)))
                word.ClearSections();

            // A trailing kanji that is no word alone is a stolen compound tail (敵陣|営 → 敵|陣営); a standalone one stays (東京|都).
            if (word.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                && word.Text.Length == 2 && word.PreMatchedWordId == null
                && JapaneseTextHelper.IsKanji(word.Text[0]) && JapaneseTextHelper.IsKanji(word.Text[1])
                && i + 1 < wordInfos.Count && HasNonNameCompoundLookup != null)
            {
                var tail = wordInfos[i + 1];
                if (tail.PartOfSpeech is PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                    && tail.Text.Length == 1 && JapaneseTextHelper.IsKanji(tail.Text[0])
                    && tail.PreMatchedWordId == null
                    && !HasNonNameCompoundLookup(tail.Text)
                    && HasNonNameCompoundLookup(word.Text[..1])
                    && HasNonNameCompoundLookup(word.Text[1..] + tail.Text))
                {
                    string newTail = word.Text[1..] + tail.Text;
                    tail.SetText(newTail);
                    tail.DictionaryForm = newTail;
                    tail.NormalizedForm = newTail;
                    // The stolen cut's readings are wrong on both sides; empty lets JMDict matching supply them.
                    tail.Reading = "";
                    tail.PartOfSpeech = PartOfSpeech.Noun;
                    word.SetText(word.Text[..1]);
                    word.DictionaryForm = word.Text;
                    word.NormalizedForm = word.Text;
                    word.Reading = "";
                    if (word.EndOffset >= 0)
                    {
                        tail.StartOffset = word.EndOffset - 1;
                        word.EndOffset -= 1;
                    }
                }
            }

            // 方々 + を/に + movement verb is ほうぼう, after の/adnominal かたがた (その方々); Sudachi's reading is unreliable.
            if (word.Text == "方々")
            {
                bool movementFollows = i + 2 < wordInfos.Count && wordInfos[i + 1].Text is "を" or "に"
                    && (wordInfos[i + 2].DictionaryForm is "歩く" or "巡る" or "旅する" or "走る" or "駆ける"
                           or "散る" or "散らばる" or "逃げる" or "飛ぶ"
                        || wordInfos[i + 2].DictionaryForm.EndsWith("回る", StringComparison.Ordinal)
                        || wordInfos[i + 2].DictionaryForm.EndsWith("散る", StringComparison.Ordinal));
                if (movementFollows)
                    word.PinTo(1584105);
                else if (i > 0 && (wordInfos[i - 1].Text == "の"
                                   || wordInfos[i - 1].PartOfSpeech == PartOfSpeech.PrenounAdjectival))
                    word.PinTo(1584100);
            }

            // Kana reciprocal 〜あう (憎みあって) can't reach its 合う entry and drops; surfaces that resolve (つきあって) skip the pin.
            if (word.PartOfSpeech == PartOfSpeech.Verb && !word.Text.Contains('合')
                && !string.IsNullOrEmpty(word.NormalizedForm)
                && word.NormalizedForm.EndsWith("合う", StringComparison.Ordinal)
                && word.NormalizedForm.Length >= 3
                && !KanaSurfaceResolvesViaLookup(word)
                && GetNonNameCompoundWordId?.Invoke(word.NormalizedForm) is { } reciprocalAuId)
            {
                word.PinTo(reciprocalAuId, conjugations: PinnedConjugationProcess(word.Text, word.DictionaryForm));
            }

            // あって after a verb 連用形 is reciprocal 合う (読みあって); ある follows a noun or idiom frame (実りあって, 命あっての).
            // Runs after the って re-cut; pinning earlier triggers the っ+て mora theft.
            if (word.PartOfSpeech == PartOfSpeech.Verb && word.NormalizedForm is "有る" or "在る"
                && word.Text.StartsWith("あっ", StringComparison.Ordinal)
                && !(i + 1 < wordInfos.Count && wordInfos[i + 1].Text is "の" or "も" or "こそ")
                && i > 0 && wordInfos[i - 1].PartOfSpeech == PartOfSpeech.Verb
                && RenyokeiSurfaceToVerb(wordInfos[i - 1].Text) != null)
            {
                word.DictionaryForm = "あう";
                word.NormalizedForm = "合う";
                word.PinTo(1284430, conjugations: PinnedConjugationProcess(word.Text, word.DictionaryForm));
            }

            // CombineInflections glues quotative って onto i-adjectives (硬いって); only 〜くって (嬉しくって) is a real te-form.
            if (word.PartOfSpeech == PartOfSpeech.IAdjective && word.Text.Length >= 4
                && word.Text.EndsWith("って", StringComparison.Ordinal)
                && word.Text[^3] != 'く'
                && HasNonNameCompoundLookup?.Invoke(word.Text[..^2]) == true)
            {
                int mid = word.FromEnd(2);
                var tte = word.Recut("って", "ッテ", pos: PartOfSpeech.Particle, start: mid).PinTo(2086960);
                word.SetText(word.Text[..^2]);
                word.EndOffset = mid;
                if (word.Reading.EndsWith("ッテ", StringComparison.Ordinal))
                    word.Reading = word.Reading[..^2];
                wordInfos.Insert(i + 1, tte);
            }

            ApplyCounterPins(wordInfos, i);

            if (word.Text == "だあ")
            {
                word.SetText("だ");
                word.DictionaryForm = "です";
                word.Reading = "ダ";
                word.PartOfSpeech = PartOfSpeech.Auxiliary;
            }
            else if (word.Text == "だー")
            {
                word.DictionaryForm = "です";
                word.PartOfSpeech = PartOfSpeech.Auxiliary;
            }
        }

        return wordInfos;
    }

    /// <summary>Rejects stems ending in た/だ: those are past forms, never a bare 連用形 (話した方 is ほう, not かた).</summary>
    private string? TryGetRenyoukeiVerb(string stem)
    {
        if (stem.Length == 0 || stem[^1] is 'た' or 'だ') return null;
        foreach (var f in PipelineCachedDeconjugate(NormalizeToHiragana(stem)))
            if (f.Tags.Contains("stem-ren") && f.Tags.Any(t => t.StartsWith('v'))
                && HasVerbOrAdjectiveLookup?.Invoke(f.Text) == true)
                return f.Text;
        return null;
    }

    private static readonly string[] IkenaiNegativeHeads = ["いけな", "いけね", "いけぬ", "いけん", "いけへん", "いけませ"];

    private void PinVerb(WordInfo word, int wordId, string lemma, string conjugationSurface, string? conjugationBase = null,
                         byte? readingIndex = null, [CallerMemberName] string source = "")
    {
        word.PartOfSpeech = PartOfSpeech.Verb;
        word.DictionaryForm = lemma;
        word.NormalizedForm = lemma;
        word.PinTo(wordId, readingIndex, PinnedConjugationProcess(conjugationSurface, conjugationBase ?? lemma), source: source);
    }

    private static void AbsorbNext(List<WordInfo> wordInfos, int i, string reading)
    {
        var word = wordInfos[i];
        var next = wordInfos[i + 1];
        word.SetText(word.Text + next.Text);
        word.Reading = reading;
        word.EndOffset = next.EndOffset;
        wordInfos.RemoveAt(i + 1);
    }

    private static bool AtClauseStart(List<WordInfo> wordInfos, int i) =>
        IsClauseBoundary(i > 0 ? wordInfos[i - 1] : null);

    private static bool FollowedByPunctuationOrEnd(List<WordInfo> wordInfos, int i) =>
        IsClauseEnd(i + 1 < wordInfos.Count ? wordInfos[i + 1] : null);

    private static int NextNonSplitMarker(List<WordInfo> wordInfos, int i)
    {
        int j = i + 1;
        while (j < wordInfos.Count && wordInfos[j].Text is "|" or "")
            j++;
        return j;
    }

    // A surface that reaches a lookup entry resolves through normal scoring; a pin would only degrade it.
    private bool KanaSurfaceResolvesViaLookup(WordInfo word)
    {
        if (HasNonNameCompoundLookup == null)
            return false;
        if (!string.IsNullOrEmpty(word.DictionaryForm) && HasNonNameCompoundLookup(word.DictionaryForm))
            return true;

        var hira = NormalizeToHiragana(word.Text);
        if (HasNonNameCompoundLookup(hira))
            return true;
        foreach (var form in PipelineCachedDeconjugate(hira))
        {
            if (form.Text.Length >= 3 && HasNonNameCompoundLookup(form.Text))
                return true;
        }

        return false;
    }

    // A PreMatchedWordId pin skips deconjugation, so without this chain every pin emits a bare lemma.
    private List<string>? PinnedConjugationProcess(string surface, string dictionaryForm)
    {
        var hiraSurface = NormalizeToHiragana(surface);
        var hiraDict = NormalizeToHiragana(dictionaryForm);
        if (hiraSurface == hiraDict)
            return null;

        foreach (var form in PipelineCachedDeconjugate(hiraSurface))
        {
            if (form.Text == hiraDict)
                return form.Process.ToList();
        }

        return null;
    }

    /// <summary>Fixes Sudachi readings of kanji homographs from context (directional 表へ → おもて, not ひょう).</summary>
    private List<WordInfo> FixReadingAmbiguity(List<WordInfo> wordInfos)
    {
        for (int i = 0; i < wordInfos.Count; i++)
        {
            var word = wordInfos[i];

            // Suffix ばり binds to an adjacent nominal (漱石張り); after a particle or clause start it is はり (声に張りがある).
            if (word is { Text: "張り", Reading: "バリ" })
            {
                // A quoted host still binds (「漱石」張り), so skip closing brackets and inserted blanks, not punctuation.
                int h = i - 1;
                while (h >= 0 && (wordInfos[h].PartOfSpeech == PartOfSpeech.BlankSpace
                                  || (wordInfos[h].Text.Length == 1 && "」』）】》〉".Contains(wordInfos[h].Text[0]))))
                    h--;
                var prevHost = h >= 0 ? wordInfos[h] : null;
                if (prevHost == null
                    || prevHost.PartOfSpeech is not (PartOfSpeech.Noun or PartOfSpeech.CommonNoun
                        or PartOfSpeech.Name or PartOfSpeech.Pronoun or PartOfSpeech.Numeral
                        or PartOfSpeech.Suffix))
                    word.Reading = "ハリ";
            }

            FixNumeralReadings(wordInfos, ref i);

            // 弾く is はじく (グラスを弾いた) unless a music word is near (ピアノが弾かれた); ヒケ* is left to the 弾ける block.
            if (word.DictionaryForm == "弾く"
                && word.Reading.StartsWith("ヒ", StringComparison.Ordinal)
                && !word.Reading.StartsWith("ヒケ", StringComparison.Ordinal))
            {
                bool musicContext = false;
                for (int k = Math.Max(0, i - 6); k < Math.Min(wordInfos.Count, i + 4) && !musicContext; k++)
                    musicContext = wordInfos[k].Text is "ピアノ" or "ギター" or "エレキギター" or "バイオリン"
                        or "ヴァイオリン" or "曲" or "演奏" or "コンサート" or "音楽" or "弦" or "楽器" or "バンド";
                if (!musicContext)
                    word.Reading = "ハジ" + word.Reading[1..];
            }

            // Sudachi reads every 素振り スブリ; "practice swing" needs a swing word nearby, else the scorer keeps そぶり.
            if (word is { Text: "素振り", Reading: "スブリ" })
            {
                bool swingContext = false;
                for (int k = Math.Max(0, i - 6); k < Math.Min(wordInfos.Count, i + 7) && !swingContext; k++)
                {
                    var t = wordInfos[k].Text;
                    swingContext = t is "竹刀" or "木刀" or "刀" or "剣" or "剣道" or "野球" or "打席" or "練習"
                                       or "稽古" or "部活" or "ゴルフ" or "テニス"
                                   || t.Contains("バット", StringComparison.Ordinal)
                                   || t.Contains("バッター", StringComparison.Ordinal)
                                   || t.Contains("ラケット", StringComparison.Ordinal)
                                   || t.Contains("スイング", StringComparison.Ordinal);
                }

                if (swingContext)
                    word.PinTo(1749550);
            }

            // Sudachi drops っ from some lemmas (かっこつけ→かこつける); onbin chains (言って→言う) keep their lemma.
            if (word.PartOfSpeech == PartOfSpeech.Verb && word.PreMatchedWordId == null
                && word.Text.Contains('っ')
                && word.DictionaryForm is { Length: > 0 } tsuDf && !tsuDf.Contains('っ'))
            {
                var tsuForms = PipelineCachedDeconjugate(word.Text);
                var currentLemma = word.DictionaryForm;
                var tsuBetter = tsuForms.Any(f => f.Text == currentLemma)
                    ? null
                    : tsuForms.FirstOrDefault(f => f.Text.Contains('っ')
                        && f.Tags.Any(t => t.StartsWith("v", StringComparison.Ordinal))
                        && HasNonNameCompoundLookup?.Invoke(f.Text) == true);
                if (tsuBetter != null)
                {
                    word.DictionaryForm = tsuBetter.Text;
                    word.NormalizedForm = tsuBetter.Text;
                }
            }

            // 札 is ふだ only with a game word AND a card verb; money changes hands in game scenes (麻雀に負けて札を渡した).
            if (word is { Text: "札", Reading: "サツ" })
            {
                bool cardVerb = i + 2 < wordInfos.Count && wordInfos[i + 1].Text == "を"
                    && wordInfos[i + 2].DictionaryForm is "出す" or "出せる" or "引く" or "切る" or "並べる" or "配る" or "見る";
                bool gameContext = false;
                for (int k = Math.Max(0, i - 30); k < Math.Min(wordInfos.Count, i + 5) && !gameContext; k++)
                    gameContext = wordInfos[k].Text is "麻雀" or "トランプ" or "カード" or "手札" or "切り札" or "カルタ";
                if (cardVerb && gameContext)
                    word.Reading = "フダ";
            }

            // Sudachi lemmatises 弄った to archaic 弄う (いらう); modern usage is 弄る (いじる).
            if (word.DictionaryForm == "弄う")
            {
                word.DictionaryForm = "弄る";
                word.NormalizedForm = "弄る";
                word.Reading = word.Reading!.Replace("イラ", "イジ");
            }

            // Sudachi always reads 角 カド; context picks つの (鬼の角, 角が生える) or かく (三角形の角, 角が90度).
            if (word is { Text: "角", Reading: "カド" })
            {
                var next = i + 1 < wordInfos.Count ? wordInfos[i + 1] : null;
                var prev = i > 0 ? wordInfos[i - 1] : null;
                var next2 = i + 2 < wordInfos.Count ? wordInfos[i + 2] : null;
                var prev2 = i >= 2 ? wordInfos[i - 2] : null;

                bool isHornVerb = next is { Text: "が" or "を" } && next2 != null &&
                                  next2.DictionaryForm is "生える" or "生やす" or "折れる" or "折る"
                                      or "研ぐ" or "磨く";

                bool afterCreature = prev is { Text: "の" } && prev2 != null &&
                                     IsHornBearerWord(prev2.Text);

                bool afterHead = prev is { Text: "に" or "の" } && prev2 != null &&
                                 prev2.Text is "頭" or "額" or "おでこ";

                bool afterGeometry = prev is { Text: "の" } && prev2 != null &&
                                     (prev2.Text.EndsWith("角形", StringComparison.Ordinal) || prev2.Text.EndsWith("多角", StringComparison.Ordinal));

                var next3 = i + 3 < wordInfos.Count ? wordInfos[i + 3] : null;
                bool beforeDegree = next is { Text: "が" or "は" or "も" } && next2 != null &&
                                    (next2.Text.Contains('度') || next2.DictionaryForm is "等しい"
                                     || (IsNumeralToken(next2) && next3 is { Text: "度" }));

                if (isHornVerb || afterCreature || afterHead)
                    word.Reading = "ツノ";
                else if (afterGeometry || beforeDegree)
                    word.Reading = "カク";
            }

            // いだく is literary; modern standalone 抱く is overwhelmingly だく.
            if (word is { DictionaryForm: "抱く", Reading: { } r } && r.StartsWith("イダ", StringComparison.Ordinal))
                word.Reading = r.Replace("イダ", "ダ");

            // ジ only occurs inside kango compounds (仕事); an orphaned 事 is the nominaliser こと.
            if (word is { Text: "事", Reading: "ジ", WasReclassifiedFromSuffix: true })
                word.Reading = "コト";

            // たった after a time unit (三年たった) is 経つ, not 断つ/立つ.
            if (word is { Text: "たった", PartOfSpeech: PartOfSpeech.Verb or PartOfSpeech.Auxiliary or PartOfSpeech.Unknown })
            {
                var prev = i > 0 ? wordInfos[i - 1] : null;
                if (prev != null && prev.PartOfSpeech != PartOfSpeech.SupplementarySymbol)
                {
                    bool precedingIsTimeUnit = prev.Text.EndsWith('年') || prev.Text.EndsWith('月')
                                              || prev.Text.EndsWith('日') || prev.Text.EndsWith('週')
                                              || prev.Text.EndsWith('間')
                                              || prev.Text is "どのくらい" or "どのぐらい" or "どれくらい" or "どれぐらい";
                    if (precedingIsTimeUnit)
                    {
                        word.PinTo(1251100, conjugations: ["past"]);
                        word.DictionaryForm = "たつ";
                    }
                }
            }

            // A kanji noun directly before a verb is an ichidan 連用中止 stem (体を支え立ち上がった: 支える, not 支え).
            if (word.PartOfSpeech == PartOfSpeech.Noun
                && word.DictionaryForm == word.Text
                && word.PreMatchedWordId == null
                && word.Text.Length >= 2
                && KanaScoringHelpers.ContainsKanji(word.Text)
                && IsIchidanStemEnding(word.Reading)
                && i + 1 < wordInfos.Count
                && wordInfos[i + 1].PartOfSpeech == PartOfSpeech.Verb
                // A suru-noun before できる is the potential pattern (真似できない), not a verb stem.
                && !(wordInfos[i + 1].DictionaryForm is "できる" or "出来る"
                     && HasSuruVerbCompoundLookup?.Invoke(word.Text) == true))
            {
                word.PartOfSpeech = PartOfSpeech.Verb;
                word.DictionaryForm = word.Text + "る";
            }

            // Clause-final あり after に/と is classical ある (貴女と共にあり――); the ant 蟻 takes が/は/を.
            if (word is { Text: "あり", PartOfSpeech: PartOfSpeech.Noun }
                && i > 0 && (wordInfos[i - 1].Text.EndsWith('に') || wordInfos[i - 1].Text.EndsWith('と'))
                && IsClauseBoundary(i + 1 < wordInfos.Count ? wordInfos[i + 1] : null))
            {
                word.PartOfSpeech = PartOfSpeech.Verb;
                word.DictionaryForm = "ある";
            }

            // Standalone 捩る is ねじる "twist"; もじる "parody" is rare and usually kana.
            if (word.DictionaryForm == "捩る" && word.Reading.StartsWith("モジ", StringComparison.Ordinal))
                word.Reading = word.Reading.Replace("モジ", "ネジ");

            // Kana いける is 行ける "go well" unless a flower object precedes (花をいける → 生ける).
            if (word is { Text: "いける", DictionaryForm: "いける" })
            {
                var prevTok = i > 0 ? wordInfos[i - 1] : null;
                var prev2Tok = i >= 2 ? wordInfos[i - 2] : null;
                bool flowerContext =
                    (prevTok != null && (prevTok.Text.Contains('花') || prevTok.Text.Contains('華')))
                    || (prev2Tok != null && (prev2Tok.Text.Contains('花') || prev2Tok.Text.Contains('華')));
                // DictionaryForm splits the context-blind DeckWord cache key; else the first sense parsed wins every いける.
                word.PinTo(flowerContext ? 1587190 : 1631370);
                word.DictionaryForm = flowerContext ? "生ける" : "行ける";
            }

            // Katakana ツイてる is 付いてる "lucky"; ついて "about" is never written in katakana.
            if (word.Text.StartsWith("ツイて", StringComparison.Ordinal))
            {
                word.DictionaryForm = "ツイてる";
                // The pin skips deconjugation; without an explicit chain ツイてた renders as the bare lemma.
                string[]? chain = word.Text["ツイて".Length..] switch
                {
                    "なかった" => ["negative", "past"],
                    "ない" => ["negative"],
                    "た" => ["past"],
                    _ => null
                };
                word.PinTo(1894260, conjugations: chain);
            }

            // A キタ reading on 来 (来た, or Sudachi's 文語 来たる) makes ReadingMatchScore pick きたる; 来り is genuinely きたる.
            if (word.NormalizedForm == "来たる" && word.Text is "来る" or "来")
            {
                word.Reading = word.Reading.Replace("キタ", "ク");
                word.NormalizedForm = "来る";
                word.DictionaryForm = "来る";
            }
            else if (word.Text.Length >= 2 && word.Text[0] == '来' && word.Text[1] != 'り'
                     && word.DictionaryForm == "来る" && word.Reading.StartsWith("キタ", StringComparison.Ordinal))
            {
                word.Reading = "ク" + word.Reading[2..];
            }
        }

        return wordInfos;
    }

    private static bool IsIchidanStemEnding(string reading)
    {
        if (string.IsNullOrEmpty(reading)) return false;
        char last = reading[^1];
        return last is 'エ' or 'ケ' or 'セ' or 'テ' or 'ネ' or 'ベ' or 'メ' or 'レ' or 'ゲ' or 'ペ' or 'ヘ' or 'ゼ'
            or 'イ' or 'キ' or 'シ' or 'チ' or 'ニ' or 'ビ' or 'ミ' or 'リ' or 'ギ' or 'ピ' or 'ヒ' or 'ジ';
    }

    private static bool IsHornBearerWord(string text) => text is
        "鬼" or "牛" or "鹿" or "羊" or "山羊" or "馬" or "竜" or "龍"
        or "悪魔" or "怪物" or "獣" or "魔物" or "魔族" or "動物"
        or "トナカイ" or "ドラゴン" or "モンスター" or "ユニコーン" or "サイ"
        or "カブトムシ" or "クワガタ" or "虫" or "デーモン";
}

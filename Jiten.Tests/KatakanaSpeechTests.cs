using FluentAssertions;
using Jiten.Core;
using Jiten.Parser;

namespace Jiten.Tests;

public class KatakanaSpeechTests
{
    private static readonly MorphologicalAnalyser Analyser = new()
    {
        IsLoanword = text => text is "ジャンプ" or "カウントダウン" or "ホテル" or "ボス" or "ラナイ",
        IsNameOnly = text => text is "ルイーズ" or "イリア" or "ガルー" or "ガルーダ" or "アマンダ"
    };

    [Theory]
    [InlineData("オマエニハ　コノ村ガ", "おまえには　この村が")]
    [InlineData("満足ニ　ジャンプモ　デキナイノカイ", "満足に　ジャンプも　できないのかい")]
    [InlineData("カウントダウンガ　ゼロニナル瞬間ヲ", "カウントダウンが　ぜろになる瞬間を")]
    [InlineData("心ハ　戻ラナイヨ", "心は　戻らないよ")]
    [InlineData("コノ町ニ詳シイ　ルイーズッテ方ヲ", "この町に詳しい　ルイーズって方を")]
    [InlineData("早ク　イリアノ所ヘ　行クンダヨ", "早く　イリアの所へ　行くんだよ")]
    [InlineData("怠惰デスね", "怠惰ですね")]
    [InlineData("そこまでデス", "そこまでです")]
    [InlineData("わかりマセン", "わかりません")]
    public void GrammarInKatakanaIsSpelledInHiragana(string written, string expected) =>
        Analyser.SpellKatakanaSpeechInHiragana(written).Should().Be(expected);

    [Theory]
    [InlineData("観光ホテル『セキララブライダル』")]
    [InlineData("赤ハチマキ　青ハチマキ　黄ハチマキ")]
    [InlineData("ベニマル、ディアブロ、シオン、ゴブタ")]
    [InlineData("高級デスクを使う")]
    [InlineData("アルキメデスの原理")]
    [InlineData("デス・ロード")]
    [InlineData("本当にスミマセン")]
    [InlineData("赤いマス目の中")]
    [InlineData("超星神ガルーダ")]
    [InlineData("風華チルヲ")]
    [InlineData("修復パンダカー")]
    [InlineData("侯爵アマンダ")]
    [InlineData("怠惰担当、ペテルギウス・ロマネコンティ、")]
    public void HeadingsAndNamesKeepTheirKatakana(string written) =>
        Analyser.SpellKatakanaSpeechInHiragana(written).Should().Be(written);

    [Theory]
    [InlineData("オマエハ誰だ", "おまえ", 0, 0)]
    [InlineData("オマエとおまえ", "おまえ", 1, 4)]
    [InlineData("おまえ", "オマエ", 0, -1)]
    [InlineData("小ハンバーグは", "は", 0, 6)]
    [InlineData("俺ハ、君は", "は", 1, 1)]
    [InlineData("猫", "猫犬", 0, -1)]
    public void ParsedWordIsFoundWhereItIsWrittenInKatakana(string text, string word, int start, int expected) =>
        JapaneseTextHelper.IndexOfIgnoringKanaScript(text, word, start).Should().Be(expected);
}

using FluentAssertions;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Parser.Scoring;
using Xunit;

namespace Jiten.Tests;

public class WsdScorerTests
{
    private static FormCandidate MakeCandidate(int wordId, string kanjiText, string kanaReading, int pass1Score = 0)
    {
        var kanjiForm = new JmDictWordForm
        {
            WordId = wordId,
            ReadingIndex = 0,
            Text = kanjiText,
            FormType = JmDictFormType.KanjiForm
        };
        var kanaForm = new JmDictWordForm
        {
            WordId = wordId,
            ReadingIndex = 1,
            Text = kanaReading,
            FormType = JmDictFormType.KanaForm
        };
        var word = new JmDictWord
        {
            WordId = wordId,
            PartsOfSpeech = ["n"],
            Priorities = [],
            Forms = [kanjiForm, kanaForm]
        };
        var c = new FormCandidate(word, kanjiForm, 0, kanaReading);
        c.SetScoreTrace(new FormScoreTrace(0, 0, 0, 0, 300, 0, 0, 0, false, pass1Score));
        return c;
    }

    [Fact]
    public void WsdModel_LoadsAndContainsCoreTargets()
    {
        var model = WsdModel.Current;
        model.Should().NotBeNull("Shared/resources/wsd_model.bin should be present and loadable");
        model!.EmbDim.Should().Be(128);
        model.VocabToIndex.Count.Should().BeGreaterThan(50_000);
        model.KanjiModels.Should().ContainKey("下");
        model.KanjiModels.Should().ContainKey("方");
        model.KanjiModels.Should().ContainKey("表");
        model.KanjiModels.Should().ContainKey("数");
        model.KanjiModels.Should().ContainKey("開く");
        model.KanaModels.Should().ContainKey("きく|V");
        model.KanaModels.Should().ContainKey("ひく|V");
        model.KanaModels.Should().ContainKey("あと|N");
        model.KanaModels.Should().ContainKey("はく|V");
    }

    [Fact]
    public void WsdScorer_KanjiContextDisambiguation_ClassicCases()
    {
        var model = WsdModel.Current;
        model.Should().NotBeNull();

        // 崖 の 下 で -> した
        var gake = new[]
        {
            new WsdToken("崖", "崖", "がけ", PartOfSpeech.Noun),
            new WsdToken("の", "の", "の", PartOfSpeech.Particle),
            new WsdToken("下", "下", "もと", PartOfSpeech.Noun),
            new WsdToken("で", "で", "で", PartOfSpeech.Particle),
        };
        var pGake = WsdScorer.Predict(gake, 2);
        pGake.Should().NotBeNull();
        pGake!.Value.BestClass.Should().Be("した");

        // カード の 表 を 見る -> おもて (even when Sudachi says ひょう)
        var card = new[]
        {
            new WsdToken("カード", "カード", "かーど", PartOfSpeech.Noun),
            new WsdToken("の", "の", "の", PartOfSpeech.Particle),
            new WsdToken("表", "表", "ひょう", PartOfSpeech.Noun),
            new WsdToken("を", "を", "を", PartOfSpeech.Particle),
            new WsdToken("見る", "見る", "みる", PartOfSpeech.Verb),
        };
        var pCard = WsdScorer.Predict(card, 2);
        pCard.Should().NotBeNull();
        pCard!.Value.BestClass.Should().Be("おもて");

        // データ を 表 に まとめる -> ひょう (even when Sudachi says おもて)
        var table = new[]
        {
            new WsdToken("データ", "データ", "でーた", PartOfSpeech.Noun),
            new WsdToken("を", "を", "を", PartOfSpeech.Particle),
            new WsdToken("表", "表", "おもて", PartOfSpeech.Noun),
            new WsdToken("に", "に", "に", PartOfSpeech.Particle),
            new WsdToken("まとめる", "まとめる", "まとめる", PartOfSpeech.Verb),
        };
        var pTable = WsdScorer.Predict(table, 2);
        pTable.Should().NotBeNull();
        pTable!.Value.BestClass.Should().Be("ひょう");

        // 人気 の ない 道 -> ひとけ
        var hitoke = new[]
        {
            new WsdToken("人気", "人気", "にんき", PartOfSpeech.Noun),
            new WsdToken("の", "の", "の", PartOfSpeech.Particle),
            new WsdToken("ない", "ない", "ない", PartOfSpeech.IAdjective),
            new WsdToken("道", "道", "みち", PartOfSpeech.Noun),
        };
        var pHitoke = WsdScorer.Predict(hitoke, 0);
        pHitoke.Should().NotBeNull();
        pHitoke!.Value.BestClass.Should().Be("ひとけ");
    }

    [Fact]
    public void WsdScorer_KanaHomophoneDisambiguation_ClassicCases()
    {
        var model = WsdModel.Current;
        model.Should().NotBeNull();

        // 薬 が きく -> 効く
        var kusuri = new[]
        {
            new WsdToken("薬", "薬", "くすり", PartOfSpeech.Noun),
            new WsdToken("が", "が", "が", PartOfSpeech.Particle),
            new WsdToken("きく", "きく", "きく", PartOfSpeech.Verb),
        };
        var pKusuri = WsdScorer.Predict(kusuri, 2);
        pKusuri.Should().NotBeNull();
        pKusuri!.Value.IsKanaHomophone.Should().BeTrue();
        pKusuri.Value.BestClass.Should().Be("効く");

        // 話 を きく -> 聞く
        var hanashi = new[]
        {
            new WsdToken("話", "話", "はなし", PartOfSpeech.Noun),
            new WsdToken("を", "を", "を", PartOfSpeech.Particle),
            new WsdToken("きく", "きく", "きく", PartOfSpeech.Verb),
        };
        var pHanashi = WsdScorer.Predict(hanashi, 2);
        pHanashi.Should().NotBeNull();
        pHanashi!.Value.IsKanaHomophone.Should().BeTrue();
        // パンツ を はく -> 履く (vs 吐く/掃く)
        var pants = new[]
        {
            new WsdToken("パンツ", "パンツ", "ぱんつ", PartOfSpeech.Noun),
            new WsdToken("を", "を", "を", PartOfSpeech.Particle),
            new WsdToken("はく", "はく", "はく", PartOfSpeech.Verb),
        };
        var pPants = WsdScorer.Predict(pants, 2);
        pPants.Should().NotBeNull();
        pPants!.Value.IsKanaHomophone.Should().BeTrue();
        pPants.Value.BestClass.Should().Be("履く");

        // 息 を はく -> 吐く
        var iki = new[]
        {
            new WsdToken("息", "息", "いき", PartOfSpeech.Noun),
            new WsdToken("を", "を", "を", PartOfSpeech.Particle),
            new WsdToken("はく", "はく", "はく", PartOfSpeech.Verb),
        };
        var pIki = WsdScorer.Predict(iki, 2);
        pIki.Should().NotBeNull();
        pIki!.Value.IsKanaHomophone.Should().BeTrue();
        pIki.Value.BestClass.Should().Be("吐く");

        // Auxiliary て + みる must NOT trigger kana homophone override
        var teMiru = new[]
        {
            new WsdToken("食べ", "食べる", "たべ", PartOfSpeech.Verb),
            new WsdToken("て", "て", "て", PartOfSpeech.Particle),
            new WsdToken("みる", "みる", "みる", PartOfSpeech.Verb),
        };
        WsdScorer.Predict(teMiru, 2).Should().BeNull();
    }

    [Fact]
    public void ComputePass2Bonus_RespectsTauThresholdAndRemovesPass1DoubleCount()
    {
        var cShita = MakeCandidate(1184640, "下", "した", pass1Score: 15);
        var cMoto = MakeCandidate(2004390, "下", "もと", pass1Score: -10);
        var all = new List<FormCandidate> { cShita, cMoto };
        var ctx = FormScoringContext.Create("下", "下", "下", false, "もと", sudachiPOS: PartOfSpeech.Noun);

        // Below tau -> zero bonus
        var lowConf = new WsdPrediction("した", 0.60f, false);
        WsdScorer.ComputePass2Bonus(lowConf, cShita, all, ctx, tauOverride: 0.75f).Should().Be(0);
        WsdScorer.ComputePass2Bonus(lowConf, cMoto, all, ctx, tauOverride: 0.75f).Should().Be(0);

        // Above tau -> +200 minus Pass 1 score on winner, -Pass 1 score on loser
        var highConf = new WsdPrediction("した", 0.90f, false);
        WsdScorer.ComputePass2Bonus(highConf, cShita, all, ctx, tauOverride: 0.75f).Should().Be(WsdScorer.KanjiOverrideBonus - 15);
        WsdScorer.ComputePass2Bonus(highConf, cMoto, all, ctx, tauOverride: 0.75f).Should().Be(10);
    }
}

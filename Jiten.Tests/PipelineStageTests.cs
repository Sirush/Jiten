using FluentAssertions;
using Jiten.Core.Data;
using Jiten.Parser;
using Jiten.Parser.Diagnostics;

namespace Jiten.Tests;

public class PipelineStageTests
{
    private static WordInfo Token(
        string text,
        PartOfSpeech partOfSpeech,
        string? dictionaryForm = null,
        string? normalizedForm = null,
        string? reading = null,
        PartOfSpeechSection section1 = PartOfSpeechSection.None,
        PartOfSpeechSection section2 = PartOfSpeechSection.None,
        PartOfSpeechSection section3 = PartOfSpeechSection.None) =>
        new()
        {
            Text = text,
            PartOfSpeech = partOfSpeech,
            DictionaryForm = dictionaryForm ?? text,
            NormalizedForm = normalizedForm ?? dictionaryForm ?? text,
            Reading = reading ?? text,
            PartOfSpeechSection1 = section1,
            PartOfSpeechSection2 = section2,
            PartOfSpeechSection3 = section3
        };

    [Fact]
    public void SplitStage_ShouldSplitTatteParticle()
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("出", PartOfSpeech.Verb, dictionaryForm: "出る", normalizedForm: "出る", reading: "で"),
            Token("たって", PartOfSpeech.Particle, section1: PartOfSpeechSection.ConjunctionParticle)
        };

        var output = analyser.ApplyStageForTesting("SplitTatteParticle", input);

        output.Select(t => t.Text).Should().Equal("出", "た", "って");
        output[1].PartOfSpeech.Should().Be(PartOfSpeech.Auxiliary);
        output[2].PartOfSpeech.Should().Be(PartOfSpeech.Particle);
    }

    [Fact]
    public void RepairStage_ShouldRecoverNdaPastTense_FromCorpusCase()
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("読ん", PartOfSpeech.Verb, dictionaryForm: "読む", normalizedForm: "読む", reading: "よん"),
            Token("だけど", PartOfSpeech.Conjunction, dictionaryForm: "だけど", normalizedForm: "だけど", reading: "だけど")
        };

        var output = analyser.ApplyStageForTesting("RepairNTokenisation", input);

        output.Select(t => t.Text).Should().Equal("読んだ", "けど");
        output[0].PartOfSpeech.Should().Be(PartOfSpeech.Verb);
    }

    [Theory]
    [InlineData("ごめんなさいよね", "ごめんなさい", "よね")]
    [InlineData("ごめんなさいのよ", "ごめんなさい", "のよ")]
    [InlineData("ごめんなさいねえ", "ごめんなさい", "ねえ")]
    public void RepairStage_FusedInterjection_PreservesMultiCharParticle(
        string surface, string expectedBase, string expectedParticle)
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo> { Token(surface, PartOfSpeech.Interjection) };

        var output = analyser.ApplyStageForTesting("RepairFusedInterjectionParticle", input);

        output.Select(t => t.Text).Should().Equal(expectedBase, expectedParticle);
        output[1].PartOfSpeech.Should().Be(PartOfSpeech.Particle);
    }

    [Fact]
    public void CombineStage_ShouldCombineParticlePairs()
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("に", PartOfSpeech.Particle),
            Token("は", PartOfSpeech.Particle)
        };

        var output = analyser.ApplyStageForTesting("CombineParticles", input);

        output.Select(t => t.Text).Should().Equal("には");
    }

    [Fact]
    public void DisambiguationStage_ShouldAdjustReadingByContext()
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("表", PartOfSpeech.Noun, reading: "ヒョウ"),
            Token("へ", PartOfSpeech.Particle, reading: "へ")
        };

        var output = analyser.ApplyStageForTesting("ApplyTokenRewriteRulesReading", input);

        output[0].Reading.Should().Be("オモテ");
    }

    [Fact]
    public void RepairStage_ColloquialNegativeNee_RecombinesSplitNeE_AfterTeParticle()
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("入っ", PartOfSpeech.Verb, dictionaryForm: "入る", reading: "ハイッ"),
            Token("て", PartOfSpeech.Particle),
            Token("ね", PartOfSpeech.Particle),
            Token("え", PartOfSpeech.Interjection)
        };

        var output = analyser.ApplyStageForTesting("RepairColloquialNegativeNee", input);

        output.Select(t => t.Text).Should().Equal("入っ", "て", "ねえ");
        output[2].PartOfSpeech.Should().Be(PartOfSpeech.Auxiliary);
        output[2].DictionaryForm.Should().Be("ない");
    }

    [Fact]
    public void RepairStage_ColloquialNegativeNee_RecombinesSplitNeE_AfterMergedDeForm()
    {
        // After RepairNTokenisation merges 飲ん+で → 飲んで, the で is no longer standalone
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("飲んで", PartOfSpeech.Verb, dictionaryForm: "飲む", reading: "ノンデ"),
            Token("ね", PartOfSpeech.Particle),
            Token("え", PartOfSpeech.Interjection)
        };

        var output = analyser.ApplyStageForTesting("RepairColloquialNegativeNee", input);

        output.Select(t => t.Text).Should().Equal("飲んで", "ねえ");
        output[1].PartOfSpeech.Should().Be(PartOfSpeech.Auxiliary);
        output[1].DictionaryForm.Should().Be("ない");
    }

    [Fact]
    public void RepairStage_ColloquialNegativeNee_DoesNotRecombine_WithoutTeDeContext()
    {
        // ね + え after a noun should NOT be recombined
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("学校", PartOfSpeech.Noun),
            Token("ね", PartOfSpeech.Particle),
            Token("え", PartOfSpeech.Interjection)
        };

        var output = analyser.ApplyStageForTesting("RepairColloquialNegativeNee", input);

        output.Select(t => t.Text).Should().Equal("学校", "ね", "え");
    }

    [Fact]
    public void StageDiagnostics_ShouldRecordStageInfo()
    {
        var analyser = new MorphologicalAnalyser();
        var diagnostics = new ParserDiagnostics();
        var input = new List<WordInfo>
        {
            Token("に", PartOfSpeech.Particle),
            Token("は", PartOfSpeech.Particle)
        };

        analyser.ApplyStageForTesting("CombineParticles", input, diagnostics);

        diagnostics.TokenStages.Should().HaveCount(1);
        var stage = diagnostics.TokenStages[0];
        stage.StageName.Should().Be("CombineParticles");
        stage.StageGroup.Should().Be("Combine");
    }

    [Fact]
    public void RepairVowelElongation_StripsInternalChoonpu_WhenNormalizedHasKanji()
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("なーい", PartOfSpeech.IAdjective, dictionaryForm: "なーい", normalizedForm: "無い", reading: "なーい")
        };

        var output = analyser.ApplyStageForTesting("RepairVowelElongation", input);

        output.Should().HaveCount(1);
        output[0].Text.Should().Be("ない");
        output[0].DictionaryForm.Should().Be("ない");
        output[0].Reading.Should().Be("ない");
    }

    [Fact]
    public void RepairVowelElongation_PreservesTrailingChoonpu()
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("すげー", PartOfSpeech.IAdjective, dictionaryForm: "すごい", normalizedForm: "凄い", reading: "すげー")
        };

        var output = analyser.ApplyStageForTesting("RepairVowelElongation", input);

        output.Should().HaveCount(1);
        output[0].Text.Should().Be("すげー", "trailing ー is a valid colloquial form marker");
    }

    [Fact]
    public void RepairVowelElongation_PreservesKanaOnlyNormalized()
    {
        // おーい has NormalizedForm=おおい (kana-only) — it's a real JMDict interjection
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("おーい", PartOfSpeech.Interjection, dictionaryForm: "おーい", normalizedForm: "おおい", reading: "おーい")
        };

        var output = analyser.ApplyStageForTesting("RepairVowelElongation", input);

        output.Should().HaveCount(1);
        output[0].Text.Should().Be("おーい", "kana-only NormalizedForm means it's a real word");
    }

    [Fact]
    public void RepairVowelElongation_PreservesKatakanaTokens()
    {
        // Katakana tokens with ー are standard long vowel marks, not expressive
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("スーパー", PartOfSpeech.Noun, dictionaryForm: "スーパー", normalizedForm: "スーパー", reading: "スーパー")
        };

        var output = analyser.ApplyStageForTesting("RepairVowelElongation", input);

        output.Should().HaveCount(1);
        output[0].Text.Should().Be("スーパー", "katakana ー is standard, not stripped");
    }

    [Fact]
    public void RepairVowelElongation_StripsMultipleInternalChoonpu()
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>
        {
            Token("なーーい", PartOfSpeech.IAdjective, dictionaryForm: "なーーい", normalizedForm: "無い", reading: "なーーい")
        };

        var output = analyser.ApplyStageForTesting("RepairVowelElongation", input);

        output.Should().HaveCount(1);
        output[0].Text.Should().Be("ない");
    }

    [Theory]
    [InlineData("し", PartOfSpeech.Verb, "する", "て", PartOfSpeech.Particle, PartOfSpeech.Noun, "たわけ")]
    [InlineData("ある", PartOfSpeech.Verb, "ある", "っ", PartOfSpeech.SupplementarySymbol, PartOfSpeech.Noun, "たわけ")]
    [InlineData(null, null, null, "どうして", PartOfSpeech.Adverb, PartOfSpeech.Noun, "たわけ")]
    [InlineData(null, null, null, "チクッ", PartOfSpeech.Adverb, PartOfSpeech.Verb, "たわける")]
    public void SplitStage_SplitsTawake_AfterPredicateOrAdverb(
        string? priorText, PartOfSpeech? priorPos, string? priorDict,
        string prevText, PartOfSpeech prevPos,
        PartOfSpeech tawakePos, string tawakeDict)
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>();
        if (priorText is not null)
            input.Add(Token(priorText, priorPos!.Value, dictionaryForm: priorDict));
        input.Add(Token(prevText, prevPos));
        input.Add(Token("たわけ", tawakePos, dictionaryForm: tawakeDict));

        var output = analyser.ApplyStageForTesting("SplitTawakeNoun", input);

        var expected = priorText is not null
            ? new[] { priorText, prevText, "た", "わけ" }
            : new[] { prevText, "た", "わけ" };
        output.Select(t => t.Text).Should().Equal(expected);
        output[^2].PartOfSpeech.Should().Be(PartOfSpeech.Auxiliary);
        output[^1].PartOfSpeech.Should().Be(PartOfSpeech.Noun);
    }

    [Theory]
    [InlineData("大", PartOfSpeech.Prefix)]
    [InlineData("この", PartOfSpeech.Adnominal)]
    [InlineData(null, null)]
    public void SplitStage_PreservesTawake_WhenNotPrecededByPredicateOrAdverb(
        string? prevText, PartOfSpeech? prevPos)
    {
        var analyser = new MorphologicalAnalyser();
        var input = new List<WordInfo>();
        if (prevText is not null)
            input.Add(Token(prevText, prevPos!.Value));
        input.Add(Token("たわけ", PartOfSpeech.Noun, dictionaryForm: "たわけ"));

        var output = analyser.ApplyStageForTesting("SplitTawakeNoun", input);

        var expected = prevText is not null ? new[] { prevText, "たわけ" } : new[] { "たわけ" };
        output.Select(t => t.Text).Should().Equal(expected);
    }
}

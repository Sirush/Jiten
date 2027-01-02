using FluentAssertions;
using Jiten.Api.Helpers;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Parser;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Jiten.Tests;

public class ParagraphParserFuriganaTests
{
    private static IDbContextFactory<JitenDbContext>? _contextFactory;

    private static IDbContextFactory<JitenDbContext> GetContextFactory()
    {
        if (_contextFactory == null)
        {
            var configuration = new ConfigurationBuilder()
                                .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                                .AddJsonFile("sharedsettings.json", optional: false)
                                .AddEnvironmentVariables()
                                .Build();

            var optionsBuilder = new DbContextOptionsBuilder<JitenDbContext>();
            optionsBuilder.UseNpgsql(configuration.GetConnectionString("JitenDatabase"));

            _contextFactory = new PooledDbContextFactory<JitenDbContext>(optionsBuilder.Options);
        }

        return _contextFactory;
    }

    private static async Task<string?> RubyTextOf(DeckWord word)
    {
        await using var context = await GetContextFactory().CreateDbContextAsync();
        return await context.WordForms
                            .Where(f => f.WordId == word.WordId && f.ReadingIndex == word.ReadingIndex)
                            .Select(f => f.RubyText)
                            .FirstOrDefaultAsync();
    }

    [Fact]
    public async Task KatakanaSpeech_KeepsItsWordsAsWritten()
    {
        var paragraphs = await ParagraphParser.ParseAsync(GetContextFactory(), ["オマエニハ　コノ村ガ　似合ウ。", "怠惰デスね"]);

        paragraphs[0].Select(w => w.OriginalText).Should().Equal("オマエ", "ニハ", "コノ", "村", "ガ", "似合ウ");
        paragraphs[1].Select(w => w.OriginalText).Should().Equal("怠惰", "デス", "ね");
    }

    [Theory]
    [InlineData("窓が{開'あ}いた。", "開いた", "開[あ]く")]
    [InlineData("本を{開'ひら}いた。", "開いた", "開[ひら]く")]
    [InlineData("{辛'から}いカレーを食べた。", "辛い", "辛[から]い")]
    [InlineData("{辛'つら}い思いをした。", "辛い", "辛[つら]い")]
    [InlineData("{一'つい}{日'たち}に会おう。", "一日", "一日[ついたち]")]
    [InlineData("この店は{人気'ひとけ}がない。", "人気", "人[ひと]気[け]")]
    [InlineData("{最中'もなか}を食べた。", "最中", "最[も]中[なか]")]
    [InlineData("{会議'かいぎ}を{行'おこな}った。", "行った", "行[おこな]う")]
    [InlineData("{学校'がっこう}へ{行'い}った。", "行った", "行[い]く")]
    [InlineData("{仕事'しごと}が{辛'つら}かった。", "辛かった", "辛[つら]い")]
    [InlineData("カレーが{辛'から}かった。", "辛かった", "辛[から]い")]
    public async Task AnnotatedWord_ResolvesToTheHintedReading(string text, string surface, string expectedRubyText)
    {
        var words = (await ParagraphParser.ParseAsync(GetContextFactory(), [text]))[0];

        var word = words.FirstOrDefault(w => w.OriginalText == surface);
        word.Should().NotBeNull($"expected '{surface}' among [{string.Join(", ", words.Select(w => w.OriginalText))}]");
        (await RubyTextOf(word!)).Should().Be(expectedRubyText);
    }

    [Fact]
    public async Task AnnotationsNeverLeakIntoWordText()
    {
        var texts = new[] { "{彼女'かのじょ}の{家'いえ}に{行'い}った。", "ふりがなのない文。", "{男'おとこ}と{話'はな}した。" };

        var paragraphs = await ParagraphParser.ParseAsync(GetContextFactory(), texts);

        paragraphs.Should().HaveCount(3);
        for (int i = 0; i < texts.Length; i++)
        {
            var clean = FuriganaHintExtractor.Strip(texts[i]);
            int position = 0;
            foreach (var word in paragraphs[i])
            {
                int at = clean.IndexOf(word.OriginalText, position, StringComparison.Ordinal);
                at.Should().BeGreaterThanOrEqualTo(0, $"'{word.OriginalText}' should follow offset {position} of '{clean}'");
                position = at + word.OriginalText.Length;
            }
        }

        paragraphs[0].Select(w => w.OriginalText).Should().ContainInOrder("彼女", "の", "家", "に", "行った");
        paragraphs[2].Select(w => w.OriginalText).Should().ContainInOrder("男", "と", "話した");
    }

    [Fact]
    public async Task AnnotatedAndPlainText_SplitIntoTheSameWords()
    {
        const string annotated = "{朝'あさ}ご{飯'はん}を{食'た}べてから{学校'がっこう}へ{行'い}く。";

        var withHints = (await ParagraphParser.ParseAsync(GetContextFactory(), [annotated]))[0];
        var plain = (await ParagraphParser.ParseAsync(GetContextFactory(), [FuriganaHintExtractor.Strip(annotated)]))[0];

        withHints.Select(w => w.OriginalText).Should().Equal(plain.Select(w => w.OriginalText));
    }

    [Fact]
    public async Task ExpressionMergedAcrossASpace_KeepsItsSourceSpanAndTheNextParagraph()
    {
        var paragraphs = await ParagraphParser.ParseAsync(GetContextFactory(), ["{頭'あたま}  が痛い。", "開いた窓から風が入る。"]);

        paragraphs[0].Select(w => w.OriginalText).Should().Equal("頭  が痛い");
        paragraphs[1].Select(w => w.OriginalText).Should().Equal("開いた", "窓", "から", "風", "が", "入る");
    }

    [Fact]
    public async Task ReadingWithASpace_KeepsItsAnnotationIntact()
    {
        var words = (await ParagraphParser.ParseAsync(GetContextFactory(), ["{宿命'さ だ め}に{従'したが}う。"]))[0];

        words.Select(w => w.OriginalText).Should().ContainInOrder("宿命", "に", "従う");
    }
}

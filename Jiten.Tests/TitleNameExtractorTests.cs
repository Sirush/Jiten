using FluentAssertions;
using Jiten.Api.Services.Transcription;
using Jiten.Parser.NameDiscovery;

namespace Jiten.Tests;

public class TitleNameExtractorTests
{
    [Theory]
    [InlineData("2023年7月4日 パートナー：小島慶子", "小島慶子")]
    [InlineData("【青木理/タブレット純】大晦日特別企画「青木理とタブレット純が好きだった曲」", "青木理", "タブレット純")]
    [InlineData("【塩見なゆ(青木理)】2026年12月31日", "塩見なゆ", "青木理")]
    [InlineData("島康彦（編集委員） 松田果穂（社会部）", "島康彦", "松田果穂")]
    [InlineData("MC：福田浩士 / 渡邉 侑", "福田浩士", "渡邉侑")]
    [InlineData("今日は天才なネテロさんと対談", "ネテロ")]
    [InlineData("荻上チキ・Session", "荻上チキ")]
    [InlineData("山﨑ケイ📻平野ノラ", "山﨑ケイ", "平野ノラ")]
    public async Task People_AreFoundInTitlesAndCredits(string text, params string[] expected) =>
        (await TitleNameExtractor.PeopleAsync(text)).Should().Equal(expected);

    [Theory]
    [InlineData("AI時代にスモールビジネスが集中すべき3つのコンテンツと導線設計")]
    [InlineData("（月木金）20:00〜")]
    [InlineData("Session with you and Michael")]
    [InlineData("高野山真言宗")]
    [InlineData("")]
    public async Task TextWithoutPeople_GivesNoNames(string text) =>
        (await TitleNameExtractor.PeopleAsync(text)).Should().BeEmpty();

    [Fact]
    public async Task ChannelNames_AreKeptOnlyWhenTheyAreNotOrdinaryWords()
    {
        HashSet<string> dictionary = ["ゴールデン", "アワー"];

        (await CoinedAsync("ゴールデンアワー")).Should().BeEmpty();
        (await CoinedAsync("続・麺通団のうどん")).Should().Equal("麺通団");
        (await CoinedAsync("ニッポン放送")).Should().Equal("ニッポン放送");

        async Task<List<string>> CoinedAsync(string channel) =>
            (await TitleNameExtractor.PhrasesAsync(channel)).Where(p => TranscriptionVocabularyBuilder.IsCoined(p, dictionary))
                                                            .Select(p => p.Text).ToList();
    }

    [Fact]
    public void Align_KeepsPositions()
    {
        const string text = "A髙塚📻\n：b";
        TitleNameExtractor.Align(text).Should().HaveLength(text.Length).And.Contain("高塚").And.Contain("。");
    }
}

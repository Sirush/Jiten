using System.Text.Json;
using FluentAssertions;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Core.Data.JMDict;

namespace Jiten.Tests;

public class AnkiWordIdGuardTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static JmDictWordForm Kanji(int wordId, short index, string text, string rubyText, bool searchOnly = false, bool active = true) =>
        new() { WordId = wordId, ReadingIndex = index, Text = text, RubyText = rubyText, FormType = JmDictFormType.KanjiForm, IsSearchOnly = searchOnly, IsActiveInLatestSource = active };

    private static JmDictWordForm Kana(int wordId, short index, string text, bool searchOnly = false, bool active = true) =>
        new() { WordId = wordId, ReadingIndex = index, Text = text, RubyText = text, FormType = JmDictFormType.KanaForm, IsSearchOnly = searchOnly, IsActiveInLatestSource = active };

    [Fact]
    public void Matches_KanjiForm_WithMatchingReadingOrEmptyReading()
    {
        var form = Kanji(100, 0, "食べる", "食[た]べる");
        var forms = new[] { form, Kana(100, 1, "たべる") };

        AnkiWordIdGuard.Matches(form, forms, "食べる", "たべる").Should().BeTrue();
        AnkiWordIdGuard.Matches(form, forms, "食べる", "タベル").Should().BeTrue();
        AnkiWordIdGuard.Matches(form, forms, "食べる", "").Should().BeTrue();
        AnkiWordIdGuard.Matches(form, forms, "食べる", null).Should().BeTrue();
    }

    [Fact]
    public void Matches_KanjiForm_AcceptsAlternateKanaReadingOfSameWord()
    {
        var form = Kanji(200, 0, "行く", "行[い]く");
        var forms = new[] { form, Kana(200, 1, "いく"), Kana(200, 2, "ゆく") };

        AnkiWordIdGuard.Matches(form, forms, "行く", "いく").Should().BeTrue();
        AnkiWordIdGuard.Matches(form, forms, "行く", "ゆく").Should().BeTrue();
        AnkiWordIdGuard.Matches(form, forms, "行く", "いく; ゆく").Should().BeTrue();
        AnkiWordIdGuard.Matches(form, forms, "行く", "おこなう").Should().BeFalse();
    }

    [Fact]
    public void Matches_NormalizesLongVowelAndSmallKanaHints()
    {
        var coffee = Kana(300, 0, "コーヒー");
        AnkiWordIdGuard.Matches(coffee, [coffee], "コーヒー", "こーひー").Should().BeTrue();
        AnkiWordIdGuard.Matches(coffee, [coffee], "コーヒー", "こうひい").Should().BeTrue();

        var ramen = Kana(302, 0, "ラーメン");
        AnkiWordIdGuard.Matches(ramen, [ramen], "ラーメン", "らあめん").Should().BeTrue();

        var dotted = Kana(303, 0, "パー・セント");
        AnkiWordIdGuard.Matches(dotted, [dotted], "パー・セント", "ぱー・せんと").Should().BeTrue();

        var issho = Kanji(301, 0, "一緒", "一[いっ]緒[しょ]");
        var isshoForms = new[] { issho, Kana(301, 1, "いっしょ") };
        AnkiWordIdGuard.Matches(issho, isshoForms, "一緒", "いつしよ").Should().BeTrue();
    }

    [Fact]
    public void Matches_RejectsEditedWordExpression()
    {
        var bridge = Kanji(400, 0, "橋", "橋[はし]");
        var forms = new[] { bridge, Kana(400, 1, "はし") };

        AnkiWordIdGuard.Matches(bridge, forms, "箸", "はし").Should().BeFalse();
        AnkiWordIdGuard.Matches(bridge, forms, "はし", "はし").Should().BeFalse();
    }

    [Fact]
    public void Matches_RejectsEditedReadingOnHomograph()
    {
        var sora = Kanji(500, 0, "空", "空[そら]");
        var forms = new[] { sora, Kana(500, 1, "そら") };

        AnkiWordIdGuard.Matches(sora, forms, "空", "から").Should().BeFalse();
    }

    [Fact]
    public void Matches_KanaForm_ChecksOwnReadingNotSiblingKana()
    {
        var iku = Kana(600, 0, "いく");
        var yuku = Kana(600, 1, "ゆく");
        var forms = new[] { iku, yuku };

        AnkiWordIdGuard.Matches(iku, forms, "いく", "いく").Should().BeTrue();
        AnkiWordIdGuard.Matches(iku, forms, "いく", "ゆく").Should().BeFalse();
    }

    [Fact]
    public void Matches_UnenrichedKanjiRuby_DoesNotAcceptBareOkurigana()
    {
        var form = Kanji(700, 0, "食べる", "食べる");
        var forms = new[] { form, Kana(700, 1, "たべる") };

        AnkiWordIdGuard.Matches(form, forms, "食べる", "べる").Should().BeFalse();
        AnkiWordIdGuard.Matches(form, forms, "食べる", "たべる").Should().BeTrue();
    }

    [Fact]
    public void Matches_RejectsSearchOnlyAndInactiveForms()
    {
        var searchOnly = Kanji(800, 0, "猫", "猫[ねこ]", searchOnly: true);
        var forms = new[] { searchOnly, Kana(800, 1, "ねこ") };

        AnkiWordIdGuard.Matches(searchOnly, forms, "猫", "ねこ").Should().BeFalse();
        AnkiWordIdGuard.Matches(searchOnly, forms, "猫", "").Should().BeFalse();

        var moved = Kanji(801, 0, "猫", "猫[ねこ]", active: false);
        AnkiWordIdGuard.Matches(moved, [moved, Kana(801, 1, "ねこ")], "猫", "ねこ").Should().BeFalse();
        AnkiWordIdGuard.Matches(moved, [moved], "猫", "").Should().BeFalse();
    }

    [Fact]
    public void AnkiImportRequest_DeserializesOptionalWordIdAndOutOfByteReadingIndex()
    {
        const string json = """
            {"cards":[
              {"card":{"word":"はし","reading":"はし","wordId":1001,"readingIndex":1}},
              {"card":{"word":"猫","reading":"ねこ"}},
              {"card":{"word":"猫","reading":"ねこ","wordId":1001,"readingIndex":999}}
            ]}
            """;

        var cards = JsonSerializer.Deserialize<AnkiImportRequest>(json, Web)!.Cards;

        cards[0].Card.WordId.Should().Be(1001);
        cards[0].Card.ReadingIndex.Should().Be(1);
        cards[1].Card.WordId.Should().BeNull();
        cards[1].Card.ReadingIndex.Should().BeNull();
        cards[2].Card.ReadingIndex.Should().Be(999);
    }
}

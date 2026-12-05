using FluentAssertions;
using Jiten.Core.Data.JMDict;

namespace Jiten.Tests;

public class KanjiAnchorWordFileTests
{
    private static KanjiAnchorWordFile.Row Row(string kanji, int wordId, byte readingIndex, string word,
                                               KanjiAnchorWordSource source = KanjiAnchorWordSource.Auto, string? notes = null) =>
        new(kanji, wordId, readingIndex, word, "よみ", source, notes);

    [Fact]
    public void WriteThenRead_KeepsEveryFieldAndSortsByKanji()
    {
        var path = Path.Combine(Path.GetTempPath(), $"anchor-{Guid.NewGuid():N}.csv");
        try
        {
            KanjiAnchorWordFile.Write(path, [
                Row("食", 1358280, 0, "食べる"),
                Row("時", 1315840, 2, "時", KanjiAnchorWordSource.Curated, "komorebi86: teach とき, not じ")
            ]);

            var rows = KanjiAnchorWordFile.Read(path);

            rows.Should().Equal(Row("時", 1315840, 2, "時", KanjiAnchorWordSource.Curated, "komorebi86: teach とき, not じ"),
                                Row("食", 1358280, 0, "食べる"));
            File.ReadAllLines(path)[0].Should().Be("Kanji,WordId,ReadingIndex,Word,Reading,Source,Notes");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Resolve_KeepsRowsWhoseFormStillMatches()
    {
        var resolution = KanjiAnchorWordFile.Resolve([Row("時", 10, 0, "時", KanjiAnchorWordSource.Curated, "note")],
                                                     [new(10, 0, "時"), new(10, 1, "とき")]);

        resolution.Warnings.Should().BeEmpty();
        resolution.Anchors.Should().ContainSingle()
                  .Which.Should().BeEquivalentTo(new KanjiAnchorWord
                                                 {
                                                     KanjiCharacter = "時", WordId = 10, ReadingIndex = 0,
                                                     Source = KanjiAnchorWordSource.Curated, Notes = "note"
                                                 });
    }

    [Fact]
    public void Resolve_FollowsAFormThatWasRenumbered()
    {
        var resolution = KanjiAnchorWordFile.Resolve([Row("食", 20, 0, "食べる")], [new(20, 0, "喰べる"), new(20, 1, "食べる")]);

        resolution.Anchors.Should().ContainSingle().Which.ReadingIndex.Should().Be(1);
        resolution.Warnings.Should().ContainSingle().Which.Should().Contain("moved from form 0 to 1");
    }

    [Fact]
    public void Resolve_SkipsAWordThatLeftTheDictionaryAndASecondRowForTheSameKanji()
    {
        var resolution = KanjiAnchorWordFile.Resolve([Row("寺", 30, 0, "寺"), Row("時", 10, 0, "時"), Row("時", 11, 0, "時計")],
                                                     [new(10, 0, "時"), new(11, 0, "時計")]);

        resolution.Anchors.Select(a => (a.KanjiCharacter, a.WordId)).Should().Equal(("時", 10));
        resolution.Warnings.Should().HaveCount(2);
    }
}

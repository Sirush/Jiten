using FluentAssertions;
using Jiten.Core.Jimaku;
using Xunit;

namespace Jiten.Tests;

public class JimakuPatternSuggesterTests
{
    private static readonly string[] Titles = ["春の日", "夏の日", "秋の声", "冬の夜", "朝", "夕方"];

    private static JimakuRemoteFile Remote(string name) => new(name, $"https://jimaku.cc/entry/1/download/{name}", 1000, null);
    private static string Netflix(int e, int season = 1) => $"題名.S{season:D2}E{e:D2}.{Titles[e - 1]}.WEBRip.Netflix.ja[cc].srt";
    private static string Amazon(int e) => $"題名.S01E{e:D2}.{Titles[e - 1]}.WEBRip.Amazon.ja-jp[sdh].srt";
    private static string Raws(int e) => $"[NanakoRaws] Daimei - {e:D2} (CTV TV 1080p HEVC AAC).ass";

    private static List<JimakuFileGroup> Suggest(IEnumerable<string> names, IEnumerable<string>? inDeck = null, int? expected = null) =>
        JimakuPatternSuggester.Suggest(names.Select(Remote).ToList(), (inDeck ?? []).ToHashSet(), expected);

    [Fact]
    public void SeparatesReleasesAndPutsTheMostCompleteFirst()
    {
        var groups = Suggest(Enumerable.Range(1, 6).Select(e => Netflix(e))
                                       .Concat(Enumerable.Range(1, 4).Select(Amazon))
                                       .Concat(Enumerable.Range(1, 5).Select(Raws)));

        groups.Select(g => (g.Label, g.Episodes, g.Held)).Should().Equal(("Netflix", 6, 0), ("NanakoRaws", 5, 0), ("Amazon", 4, 0));
        groups[0].Pattern.Should().Be("題名.S01E*.WEBRip.Netflix.ja[cc].srt");
        groups[0].Season.Should().Be(1);
        groups[1].Season.Should().BeNull();
    }

    [Fact]
    public void ALoneFileFromAnotherProviderDoesNotLoosenThePattern()
    {
        var groups = Suggest(Enumerable.Range(1, 6).Select(e => Netflix(e)).Append(Amazon(1)));

        groups[0].Pattern.Should().Be("題名.S01E*.WEBRip.Netflix.ja[cc].srt");
        groups[0].Episodes.Should().Be(6);
        groups.Should().Contain(g => g.Label == "Amazon" && g.Episodes == 1);
    }

    [Fact]
    public void TheReleaseAlreadyInTheDeckComesFirst()
    {
        var groups = Suggest(Enumerable.Range(1, 6).Select(e => Netflix(e)).Concat(Enumerable.Range(1, 4).Select(Amazon)),
                             inDeck: [Amazon(1), Amazon(2)]);

        groups[0].Should().Match<JimakuFileGroup>(g => g.Label == "Amazon" && g.InDeck == 2 && g.Episodes == 4);
    }

    [Fact]
    public void SeasonsStaySeparate()
    {
        var groups = Suggest(Enumerable.Range(1, 5).Select(e => Netflix(e, 1)).Concat(Enumerable.Range(1, 6).Select(e => Netflix(e, 2))));

        groups.Select(g => (g.Season, g.Episodes)).Should().Equal((2, 6), (1, 5));
    }

    [Fact]
    public void ReleaseWithoutASharedEndingFallsBackToTheExtension()
    {
        var groups = Suggest(Enumerable.Range(1, 5).Select(e => $"Show - {e:D2} 「{Titles[e - 1]}」.srt"));

        groups.Should().ContainSingle();
        groups[0].Episodes.Should().Be(5);
    }

    [Fact]
    public void ArchivesAndUnnumberedFilesGiveNoGroup()
    {
        Suggest(["Show 01-12.zip", "Show.srt"]).Should().BeEmpty();
        Suggest([]).Should().BeEmpty();
    }
}

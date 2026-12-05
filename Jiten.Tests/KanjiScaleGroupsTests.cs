using System.Text.RegularExpressions;
using FluentAssertions;
using Jiten.Core.Data.JMDict;

namespace Jiten.Tests;

public class KanjiScaleGroupsTests
{
    private static string WebDataFile(string scale)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Jiten.sln")))
            root = root.Parent;
        root.Should().NotBeNull("the test runs inside the repository");
        return File.ReadAllText(Path.Combine(root!.FullName, "Jiten.Web", "app", "data", $"{scale}.ts"));
    }

    private static List<(string Name, List<string> Characters)> PageGroups(string scale)
        => Regex.Matches(WebDataFile(scale), @"name:\s*'([^']*)',\s*characters:\s*'([^']*)'")
                .Select(m => (m.Groups[1].Value, m.Groups[2].Value.EnumerateRunes().Select(r => r.ToString()).ToList()))
                .ToList();

    [Theory]
    [InlineData(KanjiScaleGroups.Jlpt, 5)]
    [InlineData(KanjiScaleGroups.Kanken, 13)]
    [InlineData(KanjiScaleGroups.WaniKani, 60)]
    [InlineData(KanjiScaleGroups.Rtk, 4)]
    [InlineData(KanjiScaleGroups.Klc, 9)]
    [InlineData(KanjiScaleGroups.Tmw, 10)]
    public void ServerCopy_MatchesThePageList(string scale, int groupCount)
    {
        var page = PageGroups(scale);
        var server = KanjiScaleGroups.Of(scale);

        page.Should().HaveCount(groupCount);
        server.Select(g => g.Name).Should().Equal(page.Select(g => g.Name),
                                                  "run scripts/kanji_scales/generate_kanji_scale_groups.py after changing a list in Jiten.Web/app/data");
        for (var i = 0; i < page.Count; i++)
            server[i].Characters.Should().Equal(page[i].Characters, $"group {page[i].Name} of {scale} must keep the page's order");
    }

    [Fact]
    public void JlptLevels_TakeTheFirstGroupOfEachKanji_AsTheKanjiPagesDo()
    {
        var expected = new Dictionary<string, short>(StringComparer.Ordinal);
        foreach (var (name, characters) in PageGroups(KanjiScaleGroups.Jlpt))
        foreach (var character in characters)
            expected.TryAdd(character, short.Parse(name[1..]));

        var levels = KanjiScaleGroups.JlptLevels();
        levels.Should().BeEquivalentTo(expected);
        levels["日"].Should().Be(5);
        levels.Should().NotContainKey("鬱");
    }
}

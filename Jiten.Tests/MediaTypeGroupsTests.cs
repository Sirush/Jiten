using FluentAssertions;
using Jiten.Core.Data;

namespace Jiten.Tests;

public class MediaTypeGroupsTests
{
    [Theory]
    [InlineData(MediaType.Novel, MediaType.Novel, true)]
    [InlineData(MediaType.Novel, MediaType.WebNovel, true)]
    [InlineData(MediaType.Manga, MediaType.Novel, true)]
    [InlineData(MediaType.Novel, MediaType.Anime, false)]
    [InlineData(MediaType.Anime, MediaType.Drama, true)]
    public void AreComparable_MatchesExpected(MediaType a, MediaType b, bool expected)
    {
        MediaTypeGroups.AreComparable(a, b).Should().Be(expected);
    }

    [Theory]
    [InlineData(MediaType.Anime, MediaType.Anime, 1.0)]
    [InlineData(MediaType.Novel, MediaType.WebNovel, 0.7)]
    [InlineData(MediaType.Audio, MediaType.Anime, 0.3)]
    [InlineData(MediaType.Manga, MediaType.Novel, 0.5)]
    [InlineData(MediaType.NonFiction, MediaType.Novel, 0.3)]
    [InlineData(MediaType.Novel, MediaType.Anime, 0.0)]
    public void GetComparisonWeight_MatchesExpected(MediaType a, MediaType b, double expected)
    {
        MediaTypeGroups.GetComparisonWeight(a, b).Should().Be((decimal)expected);
    }
}

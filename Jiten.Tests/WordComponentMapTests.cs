using FluentAssertions;
using Jiten.Api.Services;
using Xunit;

namespace Jiten.Tests;

public class WordComponentMapTests
{
    [Theory]
    [InlineData(1_000, 5_000, 20_000, true)]
    [InlineData(1_000, 20_000, 20_000, true)]
    [InlineData(1_000, 20_001, 20_000, false)]
    [InlineData(15_000, 30_000, 20_000, true)]
    [InlineData(15_000, 30_001, 20_000, false)]
    [InlineData(50_000, 40_000, 20_000, true)]
    [InlineData(0, 90_000, 20_000, true)]
    [InlineData(1_000, 0, 20_000, false)]
    [InlineData(1_000, 5_000, 3_000, false)]
    [InlineData(1_000, 90_000, 0, true)]
    [InlineData(1_000, 0, 0, false)]
    public void AComponentCounts_WhenUnderTheRankLimitOrWithinTwiceItsCompoundsRank(int compoundRank, int componentRank, int maxRank, bool counts)
        => WordComponentMap.Counts(compoundRank, componentRank, maxRank).Should().Be(counts);
}

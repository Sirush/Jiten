using FluentAssertions;
using Jiten.Api.Helpers;

namespace Jiten.Tests;

public class AnkiWordIdGuardTests
{
    [Fact]
    public void PickReadingIndex_PrefersEmbeddedIndexWhenItHoldsTheCardText()
    {
        AnkiWordIdGuard.PickReadingIndex([1, 3], 3).Should().Be(3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    [InlineData(null)]
    public void PickReadingIndex_FallsBackToLowestIndexWithTheCardText(int? embeddedIndex)
    {
        AnkiWordIdGuard.PickReadingIndex([4, 2], embeddedIndex).Should().Be(2);
    }

    [Fact]
    public void PickReadingIndex_ReturnsNullWhenNoFormHasTheCardText()
    {
        AnkiWordIdGuard.PickReadingIndex([], 0).Should().BeNull();
    }
}

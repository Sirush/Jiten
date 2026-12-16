using FluentAssertions;
using Jiten.Api.Controllers;
using Xunit;

namespace Jiten.Tests;

public class CommunityListSlugTests
{
    [Theory]
    [InlineData("Café au lait", "cafe-au-lait")]
    [InlineData("よつばと！", "")]
    [InlineData("  N4 -- reading!! ", "n4-reading")]
    public void Slug_FoldsAccentsAndDropsOtherScripts(string name, string expected) =>
        CommunityListController.MakeSlug(name).Should().Be(expected);
}

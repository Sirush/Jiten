using FluentAssertions;
using Jiten.Api.Helpers;
using Xunit;

namespace Jiten.Tests;

public class UsernameValidatorTests
{
    [Theory]
    [InlineData("valid_user1")]
    [InlineData("tony@aol.com")]
    [InlineData("Benjamin_")]
    [InlineData("ab")]
    [InlineData("google.user+1")]
    public void Validate_ValidUsername_ReturnsNull(string username)
    {
        UsernameValidator.Validate(username).Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a")]
    [InlineData("たなか")]
    [InlineData("タナカ")]
    [InlineData("user name")]
    [InlineData("user#name")]
    [InlineData("___")]
    [InlineData("...")]
    [InlineData("ааа")]
    public void Validate_InvalidUsername_ReturnsUsernameError(string? username)
    {
        var error = UsernameValidator.Validate(username);
        error.Should().NotBeNull();
        error.Should().StartWith("Username");
        error.Should().NotContainEquivalentOf("password");
    }

    [Fact]
    public void Validate_LengthBounds_AreEnforced()
    {
        UsernameValidator.Validate(new string('a', UsernameValidator.MaxLength)).Should().BeNull();
        UsernameValidator.Validate(new string('a', UsernameValidator.MaxLength + 1)).Should().StartWith("Username");
    }
}

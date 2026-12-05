using FluentAssertions;
using Jiten.Api.Services.Worker;
using Microsoft.Extensions.Options;
using Moq;

namespace Jiten.Tests.Worker;

public class WorkerTokenAuthenticatorTests
{
    private static WorkerTokenAuthenticator Create(params (string Id, string Token)[] tokens)
    {
        var options = new WorkerOptions
        {
            Tokens = tokens.Select(t => new WorkerTokenEntry { Id = t.Id, TokenSha256 = WorkerTokenAuthenticator.HashToken(t.Token) }).ToList()
        };
        var monitor = Mock.Of<IOptionsMonitor<WorkerOptions>>(m => m.CurrentValue == options);
        return new WorkerTokenAuthenticator(monitor);
    }

    [Fact]
    public void KnownToken_ResolvesItsWorker()
    {
        var auth = Create(("a", "token-a"), ("b", "token-b"));

        auth.Authenticate("Bearer token-b").Should().Be("b");
        auth.Authenticate("bearer token-a").Should().Be("a");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Bearer ")]
    [InlineData("Bearer token-c")]
    [InlineData("ApiKey token-a")]
    [InlineData("token-a")]
    public void UnknownOrMalformedHeaders_AreRejected(string? header)
    {
        Create(("a", "token-a")).Authenticate(header).Should().BeNull();
    }

    [Fact]
    public void MalformedConfiguredHash_IsIgnored()
    {
        var options = new WorkerOptions { Tokens = [new WorkerTokenEntry { Id = "bad", TokenSha256 = "not-hex" }] };
        var auth = new WorkerTokenAuthenticator(Mock.Of<IOptionsMonitor<WorkerOptions>>(m => m.CurrentValue == options));

        auth.Authenticate("Bearer not-hex").Should().BeNull();
    }
}

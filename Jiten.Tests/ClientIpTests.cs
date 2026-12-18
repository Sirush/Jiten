using System.Net;
using FluentAssertions;
using Jiten.Api.Helpers;
using Jiten.Api.Telemetry;
using Microsoft.AspNetCore.Http;

namespace Jiten.Tests;

public class ClientIpTests
{
    [Fact]
    public void Resolve_PrefersPublicRemoteIpOverForgedProxyHeaders()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.42");
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.1, 198.51.100.42";
        context.Request.Headers["X-Real-IP"] = "203.0.113.2";

        ClientIp.Resolve(context).Should().Be("198.51.100.42");
        VisitorKeyHelper.For(context).Should().Be("198.51.100.42");
    }

    [Fact]
    public void Resolve_NormalisesIpv4MappedIpv6Addresses()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:198.51.100.7");

        ClientIp.Resolve(context).Should().Be("198.51.100.7");
    }

    [Fact]
    public void Resolve_FallsBackToRightmostForwardedForWhenPeerIsInternal()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.4.2");
        context.Request.Headers["X-Forwarded-For"] = "1.2.3.4, 198.51.100.99";

        ClientIp.Resolve(context).Should().Be("198.51.100.99");
    }

    [Fact]
    public void Resolve_PrefersXRealIpOverXForwardedForWhenPeerIsInternal()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("172.18.0.2");
        context.Request.Headers["X-Real-IP"] = "198.51.100.55";
        context.Request.Headers["X-Forwarded-For"] = "1.2.3.4, 198.51.100.88";

        ClientIp.Resolve(context).Should().Be("198.51.100.55");
    }

    [Fact]
    public void Resolve_SkipsInternalRealIpAndForwardedHopsForSsrCalls()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.1.1");
        context.Request.Headers["X-Real-IP"] = "10.0.1.1";
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.23, 10.0.1.1";

        ClientIp.Resolve(context).Should().Be("198.51.100.23");
        VisitorKeyHelper.For(context).Should().Be("198.51.100.23");
    }

    [Fact]
    public void Resolve_UsesRemainingForwardedHopAfterForwardedHeadersConsumedTheInternalOne()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.1.1");
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.23";

        ClientIp.Resolve(context).Should().Be("198.51.100.23");
    }

    [Fact]
    public void Resolve_FallsBackToPeerWhenEveryHeaderIsInternalOrInvalid()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.1.1");
        context.Request.Headers["X-Real-IP"] = "unknown";
        context.Request.Headers["X-Forwarded-For"] = "garbage, 172.18.0.5";

        ClientIp.Resolve(context).Should().Be("10.0.1.1");
    }

    [Fact]
    public void Resolve_FallsBackToLoopbackWhenNoHeadersPresent()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;

        ClientIp.Resolve(context).Should().Be("127.0.0.1");
    }
}

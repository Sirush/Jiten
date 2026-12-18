using System.Net;
using System.Net.Sockets;

namespace Jiten.Api.Telemetry;

public static class ClientIp
{
    /// <summary>A public peer address wins; behind an internal peer, the first public address in X-Real-IP, then X-Forwarded-For read right to left, since SSR calls arrive with internal hops after the visitor.</summary>
    public static string Resolve(HttpContext context)
    {
        var remote = Normalise(context.Connection.RemoteIpAddress);
        if (remote != null && !IsInternal(remote))
            return remote.ToString();

        if (PublicAddress(context.Request.Headers["X-Real-IP"].FirstOrDefault()) is { } realIp)
            return realIp;

        var forwardedFor = context.Request.Headers["X-Forwarded-For"].LastOrDefault();
        if (!string.IsNullOrEmpty(forwardedFor))
        {
            var hops = forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = hops.Length - 1; i >= 0; i--)
            {
                if (PublicAddress(hops[i]) is { } hop)
                    return hop;
            }
        }

        return remote?.ToString() ?? "unknown";
    }

    private static IPAddress? Normalise(IPAddress? ip) =>
        ip is { IsIPv4MappedToIPv6: true } ? ip.MapToIPv4() : ip;

    private static string? PublicAddress(string? value) =>
        IPAddress.TryParse(value?.Trim(), out var parsed) && Normalise(parsed) is { } ip && !IsInternal(ip) ? ip.ToString() : null;

    private static bool IsInternal(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }
}

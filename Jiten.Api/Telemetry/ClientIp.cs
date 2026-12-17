using System.Net;
using System.Net.Sockets;

namespace Jiten.Api.Telemetry;

public static class ClientIp
{
    /// <summary>
    /// Prefers the proxy-resolved connection address (which clients cannot forge once UseForwardedHeaders runs);
    /// falls back to X-Real-IP and the rightmost X-Forwarded-For hop only when the peer is still an internal proxy
    /// address (e.g. OTel request enrichment before UseForwardedHeaders or local dev).
    /// </summary>
    public static string Resolve(HttpContext context)
    {
        var remote = Normalise(context.Connection.RemoteIpAddress);
        if (remote != null && !IsInternal(remote))
            return remote.ToString();

        var realIp = context.Request.Headers["X-Real-IP"].FirstOrDefault()?.Trim();
        if (!string.IsNullOrEmpty(realIp) && !string.Equals(realIp, "unknown", StringComparison.OrdinalIgnoreCase))
            return NormaliseString(realIp);

        var forwardedFor = context.Request.Headers["X-Forwarded-For"].LastOrDefault();
        if (!string.IsNullOrEmpty(forwardedFor))
        {
            var hops = forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = hops.Length - 1; i >= 0; i--)
            {
                if (!string.Equals(hops[i], "unknown", StringComparison.OrdinalIgnoreCase))
                    return NormaliseString(hops[i]);
            }
        }

        return remote?.ToString() ?? "unknown";
    }

    private static IPAddress? Normalise(IPAddress? ip) =>
        ip is { IsIPv4MappedToIPv6: true } ? ip.MapToIPv4() : ip;

    private static string NormaliseString(string value) =>
        IPAddress.TryParse(value, out var parsed) ? Normalise(parsed)!.ToString() : value;

    private static bool IsInternal(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }
}

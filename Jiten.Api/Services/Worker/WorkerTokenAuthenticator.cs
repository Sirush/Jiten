using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Services.Worker;

public sealed class WorkerTokenAuthenticator(IOptionsMonitor<WorkerOptions> options)
{
    public string? Authenticate(string? authorizationHeader)
    {
        const string scheme = "Bearer ";
        if (string.IsNullOrEmpty(authorizationHeader) || !authorizationHeader.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            return null;

        var token = authorizationHeader[scheme.Length..].Trim();
        if (token.Length == 0) return null;

        var presented = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        string? match = null;
        foreach (var entry in options.CurrentValue.Tokens)
        {
            if (string.IsNullOrEmpty(entry.Id) || !TryParseHash(entry.TokenSha256, out var expected)) continue;
            if (CryptographicOperations.FixedTimeEquals(presented, expected) && match == null)
                match = entry.Id;
        }
        return match;
    }

    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static bool TryParseHash(string hex, out byte[] bytes)
    {
        bytes = [];
        if (hex.Length != 64) return false;
        try
        {
            bytes = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

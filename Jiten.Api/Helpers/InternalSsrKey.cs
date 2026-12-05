using System.Security.Cryptography;
using System.Text;

namespace Jiten.Api.Helpers;

/// <summary>Shared secret the Nuxt SSR server sends as X-Internal-Ssr-Key; an empty setting trusts nobody.</summary>
public sealed class InternalSsrKey(string? key)
{
    public const string HeaderName = "X-Internal-Ssr-Key";

    private readonly byte[]? _keyBytes = string.IsNullOrEmpty(key) ? null : Encoding.UTF8.GetBytes(key);

    public bool IsTrusted(HttpContext context)
    {
        if (_keyBytes == null) return false;
        if (!context.Request.Headers.TryGetValue(HeaderName, out var provided)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided.ToString()), _keyBytes);
    }
}

using System.Text.Json;

namespace Jiten.Api.Helpers;

public static class RecaptchaValidator
{
    private const string SecretKey = "Google:RecapatchaSecret";

    public static bool IsConfigured(IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration[SecretKey]);

    public static async Task<bool> ValidateAsync(IConfiguration configuration, IHttpClientFactory httpClientFactory, string? remoteIp,
                                                 string recaptchaToken)
    {
        var recaptchaSecret = configuration[SecretKey];
        if (string.IsNullOrWhiteSpace(recaptchaToken))
        {
            return false;
        }

        using (var http = httpClientFactory.CreateClient())
        {
            var form = new FormUrlEncodedContent([
                new KeyValuePair<string, string>("secret", recaptchaSecret!),
                new KeyValuePair<string, string>("response", recaptchaToken),
                new KeyValuePair<string, string>("remoteip", remoteIp ?? string.Empty)
            ]);

            var verifyResponse = await http.PostAsync("https://www.google.com/recaptcha/api/siteverify", form);
            if (!verifyResponse.IsSuccessStatusCode)
            {
                return false;
            }

            var verifyJson = await verifyResponse.Content.ReadAsStringAsync();
            try
            {
                using var doc = JsonDocument.Parse(verifyJson);
                var root = doc.RootElement;
                if (!root.TryGetProperty("success", out var successProperty) || !successProperty.GetBoolean() ||
                    root.TryGetProperty("score", out var scoreProperty) &&
                    scoreProperty.ValueKind == JsonValueKind.Number &&
                    scoreProperty.GetDouble() < 0.5)
                {
                    return false;
                }

                var hostname = root.TryGetProperty("hostname", out var hostnameProperty) ? hostnameProperty.GetString() : null;
                if (!IsAllowedHostname(configuration["Google:RecaptchaHostnames"], hostname))
                    return false;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The setting is a comma-separated list that also covers subdomains; an empty one accepts any site.</summary>
    public static bool IsAllowedHostname(string? allowed, string? hostname)
    {
        var hosts = (allowed ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return hosts.Length == 0 ||
               hostname != null && hosts.Any(host => hostname.Equals(host, StringComparison.OrdinalIgnoreCase) ||
                                                     hostname.EndsWith($".{host}", StringComparison.OrdinalIgnoreCase));
    }
}

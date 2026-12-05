namespace Jiten.Api.Helpers;

public static class DownloadFileName
{
    private const int MaxLength = 80;

    /// <summary>A file name without an extension that Windows, macOS and Linux all accept, whatever the server runs on, at most 80 characters.</summary>
    public static string From(string name, string fallback)
    {
        var cleaned = new string(name.Select(c => char.IsControl(c) || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? '_' : c)
                                     .ToArray()).Trim(' ', '.');
        if (cleaned.Length > MaxLength)
            cleaned = cleaned[..(char.IsHighSurrogate(cleaned[MaxLength - 1]) ? MaxLength - 1 : MaxLength)].Trim(' ', '.');
        return cleaned.Length == 0 ? fallback : cleaned;
    }
}

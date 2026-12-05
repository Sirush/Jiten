using System.Text.RegularExpressions;

namespace Jiten.Api.Helpers;

/// <summary>A saved example sentence marks its word as **word**.</summary>
public static partial class SentenceMarkers
{
    [GeneratedRegex(@"\*\*([^*]+)\*\*")]
    public static partial Regex Marked();

    public static string Remove(string text) => text.Replace("**", "");
}

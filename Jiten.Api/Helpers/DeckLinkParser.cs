using System.Globalization;
using System.Text.RegularExpressions;

namespace Jiten.Api.Helpers;

public static partial class DeckLinkParser
{
    /// <summary>Must match everything DECK_LINK in splitDeckLinks.ts matches, or the page has no title for the link. ASCII classes only: Japanese text can follow a URL without a space.</summary>
    [GeneratedRegex(@"https?://(?:www\.)?jiten\.moe/decks/media/([0-9]{1,9})(?:/detail)?/?(?:\?[A-Za-z0-9_\-=&%]*)?(?:#[A-Za-z0-9_\-=&%]*)?(?![A-Za-z0-9_/-])",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeckLinkRegex();

    public static List<int> ExtractDeckIds(string? text) =>
        string.IsNullOrEmpty(text)
            ? []
            : DeckLinkRegex().Matches(text)
                             .Select(m => int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture))
                             .Distinct()
                             .ToList();
}

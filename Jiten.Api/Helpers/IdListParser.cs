using System.Globalization;

namespace Jiten.Api.Helpers;

public static class IdListParser
{
    /// <summary>The ids of a comma separated list; null when one does not parse under <paramref name="styles"/> or there are more than <paramref name="max"/>.</summary>
    public static HashSet<long>? ParseCapped(string text, NumberStyles styles, int max)
    {
        var ids = new HashSet<long>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!long.TryParse(part, styles, CultureInfo.InvariantCulture, out var id) || ids.Count >= max)
                return null;
            ids.Add(id);
        }

        return ids;
    }
}

using System.Globalization;

namespace Jiten.Api.Helpers;

public static class TextElementHelper
{
    /// <summary>The text elements of the text; null when there are more than <paramref name="max"/>, without reading the rest.</summary>
    public static List<string>? SplitCapped(string text, int max)
    {
        var elements = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            if (elements.Count == max)
                return null;
            elements.Add(enumerator.GetTextElement());
        }

        return elements;
    }
}

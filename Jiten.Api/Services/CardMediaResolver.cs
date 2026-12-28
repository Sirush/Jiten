using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;

namespace Jiten.Api.Services;

/// <summary>
/// Display-time fallback across sibling forms of a word. Exact-form media always wins. When a kind is
/// missing on the requested form, images inherit from the most recent sibling image; audio inherits only
/// from a form with the same known pronunciation, so 明日's あした/あす/みょうにち never share audio while
/// 喉/のど/ノド do.
/// </summary>
public static class CardMediaResolver
{
    public record Resolved(UserCardMedia Media, bool Inherited, byte SourceReadingIndex);

    /// <param name="wordMedia">All of the user's media rows for this WordId (any form, any kind).</param>
    /// <param name="pronunciations">The word's <see cref="Pronunciations"/>; forms missing from it never share audio.</param>
    public static (Resolved? Image, Resolved? Audio) Resolve(
        byte readingIndex, IReadOnlyList<UserCardMedia> wordMedia, IReadOnlyDictionary<short, string> pronunciations)
    {
        return (
            ResolveKind(readingIndex, wordMedia, CardMediaKind.Image, _ => true),
            ResolveKind(readingIndex, wordMedia, CardMediaKind.Audio, SoundsTheSame));

        bool SoundsTheSame(UserCardMedia sibling) =>
            pronunciations.TryGetValue(readingIndex, out var requested)
            && pronunciations.TryGetValue(sibling.ReadingIndex, out var other)
            && requested == other;
    }

    /// <summary>
    /// Pronunciation by reading index. Kanji forms are left out when the word has several current readings, because
    /// the user's clip could be any of them; obsolete and search-only readings do not count towards that.
    /// </summary>
    public static Dictionary<short, string> Pronunciations(IReadOnlyCollection<JmDictWordForm> forms)
    {
        var kanaForms = forms.Where(f => f.FormType == JmDictFormType.KanaForm).ToList();
        var result = kanaForms.ToDictionary(f => f.ReadingIndex, f => JapaneseTextHelper.KatakanaToHiragana(f.Text));

        var currentForms = kanaForms.Where(f => !f.IsObsolete && !f.IsSearchOnly).ToList();
        var readings = (currentForms.Count > 0 ? currentForms : kanaForms)
                       .Select(f => result[f.ReadingIndex])
                       .Distinct()
                       .ToList();
        if (readings.Count != 1)
            return result;

        foreach (var form in forms.Where(f => f.FormType == JmDictFormType.KanjiForm))
            result[form.ReadingIndex] = readings[0];

        return result;
    }

    private static Resolved? ResolveKind(
        byte readingIndex, IReadOnlyList<UserCardMedia> wordMedia, CardMediaKind kind,
        Func<UserCardMedia, bool> canInheritFrom)
    {
        var exact = wordMedia.FirstOrDefault(m => m.Kind == kind && m.ReadingIndex == readingIndex);
        if (exact != null)
            return new Resolved(exact, false, readingIndex);

        var sibling = wordMedia
                      .Where(m => m.Kind == kind && m.ReadingIndex != readingIndex && canInheritFrom(m))
                      .OrderByDescending(m => m.CreatedAt)
                      .FirstOrDefault();

        return sibling == null ? null : new Resolved(sibling, true, sibling.ReadingIndex);
    }
}

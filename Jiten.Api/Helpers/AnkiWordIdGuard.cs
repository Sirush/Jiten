using Jiten.Api.Dtos.Requests;
using Jiten.Core;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Helpers;

public static class AnkiWordIdGuard
{
    /// <summary>
    /// Resolves a card to its embedded WordId only when that word has an active, non search-only form with
    /// the card's exact text. Cards left out fall back to text lookup.
    /// </summary>
    public static async Task<Dictionary<AnkiCardWrapper, (int WordId, byte ReadingIndex)>> ResolveAsync(
        JitenDbContext jitenContext, IReadOnlyList<AnkiCardWrapper> cards)
    {
        var resolved = new Dictionary<AnkiCardWrapper, (int WordId, byte ReadingIndex)>();
        var hinted = cards.Where(c => c.Card.WordId > 0 && !string.IsNullOrWhiteSpace(c.Card.Word)).ToList();
        if (hinted.Count == 0)
            return resolved;

        var wordIds = hinted.Select(c => c.Card.WordId!.Value).Distinct().ToList();
        var forms = await jitenContext.WordForms
                                      .AsNoTracking()
                                      .Where(f => wordIds.Contains(f.WordId) && f.IsActiveInLatestSource && !f.IsSearchOnly)
                                      .Select(f => new { f.WordId, f.Text, f.ReadingIndex })
                                      .ToListAsync();
        var indexesByText = forms.ToLookup(f => (f.WordId, f.Text), f => f.ReadingIndex);

        foreach (var wrapper in hinted)
        {
            var wordId = wrapper.Card.WordId!.Value;
            if (PickReadingIndex(indexesByText[(wordId, wrapper.Card.Word.Trim())], wrapper.Card.ReadingIndex) is { } readingIndex)
                resolved[wrapper] = (wordId, readingIndex);
        }

        return resolved;
    }

    /// <summary>The embedded index is only a preference: a form that moved inside its word since the deck was exported resolves to where its text is now.</summary>
    internal static byte? PickReadingIndex(IEnumerable<short> indexesWithCardText, int? embeddedIndex)
    {
        short? best = null;
        foreach (var index in indexesWithCardText)
        {
            if (index == embeddedIndex)
                return (byte)index;
            if (best == null || index < best)
                best = index;
        }

        return (byte?)best;
    }
}

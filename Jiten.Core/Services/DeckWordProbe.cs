using Microsoft.EntityFrameworkCore;

namespace Jiten.Core.Services;

/// <summary>Answers which of a set of decks contain given word forms, always starting from the decks.</summary>
public static class DeckWordProbe
{
    public sealed class HeldForm
    {
        public int WordId { get; set; }
        public short ReadingIndex { get; set; }
        public int DeckId { get; set; }
        public int Occurrences { get; set; }
    }

    /// <summary>
    /// A parent deck holds every word of its subdecks, so subdecks are only probed under a title that holds the form.
    /// OFFSET 0 keeps each probe on the unique deck index: the word index would read every row of a common word.
    /// </summary>
    private const string HeldFormsQuery = """
        WITH members AS MATERIALIZED (
            SELECT d."DeckId" AS id, COALESCE(d."ParentDeckId", d."DeckId") AS root
            FROM jiten."Decks" d
            WHERE d."DeckId" = ANY({2})
        ),
        held_roots AS MATERIALIZED (
            SELECT v.wid, v.ri, r.root
            FROM unnest({0}::int[], {1}::smallint[]) AS v(wid, ri)
            CROSS JOIN (SELECT DISTINCT root FROM members) r
            CROSS JOIN LATERAL (
                SELECT 1 FROM jiten."DeckWords" dw
                WHERE dw."DeckId" = r.root AND dw."WordId" = v.wid AND dw."ReadingIndex" = v.ri
                OFFSET 0
            ) held
        )
        SELECT h.wid AS "WordId", h.ri AS "ReadingIndex", m.id AS "DeckId", held."Occurrences"
        FROM held_roots h
        JOIN members m ON m.root = h.root
        CROSS JOIN LATERAL (
            SELECT dw."Occurrences" FROM jiten."DeckWords" dw
            WHERE dw."DeckId" = m.id AND dw."WordId" = h.wid AND dw."ReadingIndex" = h.ri
            OFFSET 0
        ) held
        """;

    public static async Task<List<HeldForm>> HeldFormsAsync(JitenDbContext context, IReadOnlyCollection<(int WordId, byte ReadingIndex)> forms,
                                                            int[] deckIds)
    {
        if (forms.Count == 0 || deckIds.Length == 0) return [];

        var distinct = forms.Distinct().ToList();
        var wordIds = distinct.Select(f => f.WordId).ToArray();
        if (context.Database.IsNpgsql())
            return await context.Database
                                .SqlQueryRaw<HeldForm>(HeldFormsQuery, wordIds, distinct.Select(f => (short)f.ReadingIndex).ToArray(), deckIds)
                                .ToListAsync();

        var wanted = distinct.ToHashSet();
        var rows = await context.DeckWords.AsNoTracking()
                                .Where(dw => deckIds.Contains(dw.DeckId) && wordIds.Contains(dw.WordId))
                                .Select(dw => new { dw.WordId, dw.ReadingIndex, dw.DeckId, dw.Occurrences })
                                .ToListAsync();
        return rows.Where(r => wanted.Contains((r.WordId, r.ReadingIndex)))
                   .Select(r => new HeldForm { WordId = r.WordId, ReadingIndex = r.ReadingIndex, DeckId = r.DeckId, Occurrences = r.Occurrences })
                   .ToList();
    }

    public static async Task<int[]> DecksHoldingAsync(JitenDbContext context, int wordId, byte readingIndex, int[] deckIds) =>
        (await HeldFormsAsync(context, [(wordId, readingIndex)], deckIds)).Select(h => h.DeckId).Distinct().ToArray();
}

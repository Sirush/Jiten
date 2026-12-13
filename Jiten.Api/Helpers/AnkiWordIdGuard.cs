using Jiten.Api.Dtos.Requests;
using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Jiten.Parser;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Helpers;

/// <summary>
/// Validates optional embedded (WordId, ReadingIndex) hints on Anki imports against each card's
/// current Word and Reading so stale or moved IDs fall back to normal lookup.
/// </summary>
public static class AnkiWordIdGuard
{
    /// <summary>
    /// Validates every card carrying a (WordId, ReadingIndex) pair in one batched WordForms query.
    /// Cards that fail validation are omitted so the caller falls back to normal lookup.
    /// </summary>
    public static async Task<Dictionary<AnkiCardWrapper, (int WordId, byte ReadingIndex)>> ResolveAsync(
        JitenDbContext jitenContext, IReadOnlyList<AnkiCardWrapper> reviewedCards)
    {
        var resolved = new Dictionary<AnkiCardWrapper, (int WordId, byte ReadingIndex)>();
        var candidateWordIds = reviewedCards
            .Where(c => c.Card is { WordId: > 0, ReadingIndex: >= 0 and <= byte.MaxValue }
                        && !string.IsNullOrWhiteSpace(c.Card.Word))
            .Select(c => c.Card.WordId!.Value)
            .Distinct()
            .ToList();

        if (candidateWordIds.Count == 0)
            return resolved;

        var candidateForms = await jitenContext.WordForms
            .AsNoTracking()
            .Where(wf => candidateWordIds.Contains(wf.WordId))
            .Select(wf => new JmDictWordForm
            {
                WordId = wf.WordId,
                ReadingIndex = wf.ReadingIndex,
                Text = wf.Text,
                RubyText = wf.RubyText,
                FormType = wf.FormType,
                IsSearchOnly = wf.IsSearchOnly,
                IsActiveInLatestSource = wf.IsActiveInLatestSource,
            })
            .ToDictionaryAsync(wf => (wf.WordId, wf.ReadingIndex));

        RubyTextHelper.EnrichForms(candidateForms);

        var formsByWordId = candidateForms.Values
            .GroupBy(f => f.WordId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var wrapper in reviewedCards)
        {
            if (wrapper.Card is not { WordId: > 0 and var wordId, ReadingIndex: >= 0 and <= byte.MaxValue and var rawIndex })
                continue;

            var word = wrapper.Card.Word?.Trim();
            if (string.IsNullOrWhiteSpace(word))
                continue;

            var readingIndex = (byte)rawIndex;
            if (!candidateForms.TryGetValue((wordId, readingIndex), out var form))
                continue;

            if (Matches(form, formsByWordId[wordId], word, wrapper.Card.Reading))
                resolved[wrapper] = (wordId, readingIndex);
        }

        return resolved;
    }

    internal static bool Matches(JmDictWordForm form, IReadOnlyList<JmDictWordForm> wordForms, string word, string? reading)
    {
        if (form.IsSearchOnly || !form.IsActiveInLatestSource)
            return false;

        var trimmedWord = word?.Trim();
        if (string.IsNullOrEmpty(trimmedWord) || !string.Equals(form.Text, trimmedWord, StringComparison.Ordinal))
            return false;

        var trimmedReading = reading?.Trim();
        if (string.IsNullOrEmpty(trimmedReading))
            return true;

        var candidateReadings = CollectCandidateReadings(form, wordForms);
        if (candidateReadings.Count == 0)
            return false;

        foreach (var hint in KanaNormalizer.SplitReadingHints(trimmedReading))
        {
            var hintHira = NormalizeKana(hint);
            foreach (var candidate in candidateReadings)
            {
                if (candidate == hintHira || KanaNormalizer.MatchesIgnoringKanaSize(candidate, hintHira))
                    return true;
            }
        }

        return false;
    }

    private static List<string> CollectCandidateReadings(JmDictWordForm form, IReadOnlyList<JmDictWordForm> wordForms)
    {
        var results = new List<string>();

        void Add(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var normalized = NormalizeKana(raw);
            if (normalized.Length > 0 && !results.Contains(normalized))
                results.Add(normalized);
        }

        Add(RubyTextHelper.KanaFromRubyText(form.RubyText));

        if (form.FormType == JmDictFormType.KanaForm)
        {
            Add(form.Text);
            return results;
        }

        foreach (var sibling in wordForms)
        {
            if (sibling.FormType == JmDictFormType.KanaForm && sibling.IsActiveInLatestSource)
                Add(sibling.Text);
        }

        return results;
    }

    private static string NormalizeKana(string text) =>
        KanaNormalizer.Normalize(JapaneseTextHelper.KatakanaToHiragana(text));
}

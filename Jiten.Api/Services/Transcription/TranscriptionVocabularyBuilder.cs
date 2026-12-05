using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Services.Transcription;

public sealed record TranscriptionVocabularyEntry(string Text, string Reading, IReadOnlyList<string> Confusions);

public sealed class TranscriptionVocabularyBuilder(
    IDbContextFactory<JitenDbContext> contextFactory,
    IOptions<TranscriptionOptions> options,
    ILogger<TranscriptionVocabularyBuilder> logger)
{
    private const int MaxSourceChars = 2000;

    /// <summary>Null when the ruby leaves a base character without a reading; such a form is left out rather than matched on a guess.</summary>
    private static string? ReadingOf(string rubyText) =>
        RubyTextHelper.KanaFromRubyText(rubyText) is { } kana ? JapaneseTextHelper.ToHiragana(kana, false) : null;

    private static bool HasKanji(string text) => text.Any(JapaneseTextHelper.IsKanji);

    /// <summary>Never throws: a transcription without a vocabulary is still a transcription.</summary>
    public async Task<List<TranscriptionVocabularyEntry>> BuildAsync(string? title, string? channel, IReadOnlyList<string> terms, CancellationToken ct)
    {
        try
        {
            var source = string.Join('\n', new[] { title, channel }.Concat(terms).Where(s => !string.IsNullOrWhiteSpace(s)));
            if (source.Length == 0) return [];
            if (source.Length > MaxSourceChars) source = source[..MaxSourceChars];

            var parsed = await Parser.Parser.ParseText(contextFactory, source);
            var keys = parsed.Select(w => (w.WordId, ReadingIndex: (short)w.ReadingIndex)).Distinct().ToList();
            if (keys.Count == 0) return [];

            await using var db = await contextFactory.CreateDbContextAsync(ct);
            var wordIds = keys.Select(k => k.WordId).Distinct().ToList();
            var forms = await db.WordForms.AsNoTracking()
                                .Where(f => wordIds.Contains(f.WordId) && f.FormType == JmDictFormType.KanjiForm)
                                .Select(f => new { f.WordId, f.ReadingIndex, f.Text, f.RubyText })
                                .ToListAsync(ct);

            var targets = keys.Select(k => forms.FirstOrDefault(f => f.WordId == k.WordId && f.ReadingIndex == k.ReadingIndex))
                              .Where(f => f != null && f.Text.Length >= 2 && HasKanji(f.Text))
                              .Select(f => new { f!.WordId, f.Text, Reading = ReadingOf(f.RubyText) })
                              .Where(f => f.Reading != null)
                              .DistinctBy(f => f.Text)
                              .Take(options.Value.MaxTerms)
                              .ToList();
            if (targets.Count == 0) return [];

            var readings = targets.Select(t => t.Reading!).Distinct().ToList();
            var sameReading = await (from lookup in db.Lookups.AsNoTracking()
                                     where readings.Contains(lookup.LookupKey)
                                     join form in db.WordForms.AsNoTracking() on lookup.WordId equals form.WordId
                                     where form.FormType == JmDictFormType.KanjiForm && !form.IsObsolete && !form.IsSearchOnly
                                     join frequency in db.WordFormFrequencies.AsNoTracking()
                                         on new { form.WordId, form.ReadingIndex } equals new { frequency.WordId, frequency.ReadingIndex } into ranks
                                     from rank in ranks.DefaultIfEmpty()
                                     select new { form.WordId, form.Text, form.RubyText, Rank = rank == null ? int.MaxValue : rank.FrequencyRank })
                .ToListAsync(ct);

            var byReading = sameReading.Where(f => HasKanji(f.Text))
                                       .Select(f => (Form: f, Reading: ReadingOf(f.RubyText)))
                                       .Where(f => f.Reading != null)
                                       .GroupBy(f => f.Reading!, f => f.Form)
                                       .ToDictionary(g => g.Key, g => g.OrderBy(f => f.Rank).ToList());

            return targets.Select(t => new TranscriptionVocabularyEntry(
                                      t.Text, t.Reading!,
                                      byReading.GetValueOrDefault(t.Reading!, [])
                                               .Where(f => f.WordId != t.WordId && f.Text != t.Text && f.Text.Length == t.Text.Length)
                                               .Select(f => f.Text).Distinct()
                                               .Take(options.Value.MaxConfusionsPerTerm).ToList()))
                          .ToList();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Building a transcription vocabulary failed");
            return [];
        }
    }
}

using Jiten.Core;
using Jiten.Parser.NameDiscovery;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services.Transcription;

/// <summary>Sent without a reading: a listed reading makes the model write the name over ordinary speech that sounds alike.</summary>
public sealed record TranscriptionVocabularyEntry(string Text);

public sealed class TranscriptionVocabularyBuilder(
    IDbContextFactory<JitenDbContext> contextFactory,
    ILogger<TranscriptionVocabularyBuilder> logger)
{
    private const int MaxSourceChars = 2000;

    /// <summary>The worker favours listed words less once the list is longer than this, so generated names only fill what the user's own terms leave.</summary>
    private const int FullStrengthTerms = 20;

    /// <summary>Never throws: a transcription without a vocabulary is still a transcription.</summary>
    public async Task<List<TranscriptionVocabularyEntry>> BuildAsync(string? title, string? channel, IReadOnlyList<string> terms, CancellationToken ct)
    {
        var words = terms.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
        try
        {
            var names = await NamesAsync(title, channel, ct);
            words.AddRange(names.Except(words).Take(Math.Max(0, FullStrengthTerms - words.Count)).ToList());
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Finding names for a transcription failed");
        }

        return words.Select(w => new TranscriptionVocabularyEntry(w)).ToList();
    }

    private async Task<List<string>> NamesAsync(string? title, string? channel, CancellationToken ct)
    {
        var source = string.Join('\n', new[] { title, channel }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (source.Length == 0) return [];
        if (source.Length > MaxSourceChars) source = source[..MaxSourceChars];

        var names = await TitleNameExtractor.PeopleAsync(source, ct);
        if (string.IsNullOrWhiteSpace(channel)) return names;

        var phrases = await TitleNameExtractor.PhrasesAsync(channel, ct);
        var pieces = phrases.Where(p => !p.IsName).SelectMany(p => p.Words).Distinct().ToList();
        HashSet<string> known = [];
        if (pieces.Count > 0)
        {
            await using var db = await contextFactory.CreateDbContextAsync(ct);
            known = await db.Lookups.AsNoTracking().Where(l => pieces.Contains(l.LookupKey)).Select(l => l.LookupKey).ToHashSetAsync(ct);
        }

        names.AddRange(phrases.Where(p => IsCoined(p, known)).Select(p => p.Text));
        return names;
    }

    /// <summary>A phrase of dictionary words (ゴールデンアワー) is left out: the model would write it over every similar phrase.</summary>
    internal static bool IsCoined(TitlePhrase phrase, IReadOnlySet<string> known) =>
        phrase.IsName || phrase.Words.Any(w => !known.Contains(w));
}

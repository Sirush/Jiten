using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.Speech;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Services.Worker;

public sealed class SpeechWordInputService(JitenDbContext db, SpeechWordInputCatalog catalog, TimeProvider time)
{
    public const int MaxTextLength = 128;
    public const int MaxReadingLength = 256;
    public const int MaxRevisionLength = 64;
    public const int MaxScanWords = 200_000;

    /// <summary>The key a word is stored and looked up under, or null when the pair cannot name a word written in kanji with a kana reading.</summary>
    public static (string Text, string Reading)? Normalise(string? text, string? reading)
    {
        text = text?.Trim() ?? "";
        reading = JapaneseTextHelper.ToHiragana(reading?.Trim() ?? "");
        if (text.Length is 0 or > MaxTextLength || reading.Length is 0 or > MaxReadingLength) return null;
        if (!reading.All(IsHiragana) || text.All(c => IsHiragana(c) || IsKatakana(c))) return null;
        return (text, reading);
    }

    private static bool IsHiragana(char c) => c is >= 'ぁ' and <= 'ゖ' or 'ー';

    private static bool IsKatakana(char c) => c is >= 'ァ' and <= 'ヺ';

    /// <summary>Null when no dictionary word is written and read this way, so a typing mistake never leaves a row that matches nothing.</summary>
    public async Task<SpeechWordInput?> SetManualAsync(string text, string reading, SpeechWordInputForm form, CancellationToken ct)
    {
        var wordIds = await db.WordForms.AsNoTracking()
                              .Where(f => f.Text == text && f.FormType == JmDictFormType.KanjiForm && !f.IsSearchOnly)
                              .Select(f => f.WordId).Distinct().ToListAsync(ct);
        if (wordIds.Count == 0) return null;

        var forms = await db.WordForms.AsNoTracking().Where(f => wordIds.Contains(f.WordId)).ToListAsync(ct);
        var known = forms.GroupBy(f => f.WordId).Any(group =>
        {
            var wordForms = group.ToList();
            return wordForms.Any(f => f.FormType == JmDictFormType.KanjiForm && f.Text == text
                                      && JapaneseTextHelper.ToHiragana(RubyTextHelper.FormReading(f, wordForms)) == reading);
        });
        if (!known) return null;

        var row = await db.SpeechWordInputs.FirstOrDefaultAsync(w => w.Text == text && w.Reading == reading, ct);
        if (row == null)
        {
            row = new SpeechWordInput { Text = text, Reading = reading };
            db.SpeechWordInputs.Add(row);
        }

        row.Form = form;
        row.Source = SpeechWordInputSource.Manual;
        row.Revision = null;
        row.CreatedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        catalog.Invalidate();
        return row;
    }

    public async Task<bool> RemoveAsync(string text, string reading, CancellationToken ct)
    {
        var removed = await db.SpeechWordInputs.Where(w => w.Text == text && w.Reading == reading).ExecuteDeleteAsync(ct);
        if (removed > 0) catalog.Invalidate();
        return removed > 0;
    }

    /// <summary>Scan rows are replaced as a whole; a word added by hand keeps its row, whatever the scan says about it.</summary>
    public async Task<(int Imported, int KeptManual)> ReplaceScanAsync(string revision, IReadOnlyCollection<(string Text, string Reading)> words,
                                                                       CancellationToken ct)
    {
        var manual = (await db.SpeechWordInputs.AsNoTracking().Where(w => w.Source == SpeechWordInputSource.Manual)
                              .Select(w => new { w.Text, w.Reading }).ToListAsync(ct))
                     .Select(w => (w.Text, w.Reading)).ToHashSet();
        var now = time.GetUtcNow().UtcDateTime;
        var distinct = words.Distinct().ToList();
        var rows = distinct.Where(w => !manual.Contains(w))
                           .Select(w => new SpeechWordInput
                           {
                               Text = w.Text, Reading = w.Reading, Form = SpeechWordInputForm.Kana, Source = SpeechWordInputSource.Scan,
                               Revision = revision, CreatedAt = now
                           })
                           .ToList();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SpeechWordInputs.Where(w => w.Source == SpeechWordInputSource.Scan).ExecuteDeleteAsync(ct);
        db.SpeechWordInputs.AddRange(rows);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        catalog.Invalidate();
        return (rows.Count, distinct.Count - rows.Count);
    }
}

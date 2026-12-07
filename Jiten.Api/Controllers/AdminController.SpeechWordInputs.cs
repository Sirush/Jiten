using System.Text.Json;
using Jiten.Api.Dtos;
using Jiten.Api.Services.Worker;
using Jiten.Core;
using Jiten.Core.Data.Speech;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Controllers;

public partial class AdminController
{
    private const int SpeechWordInputPageSize = 50;
    private const int SpeechWordInputImportMaxBytes = 16_000_000;

    [HttpGet("speech-word-inputs")]
    public async Task<IResult> GetSpeechWordInputs([FromQuery] bool scan = false, [FromQuery] string? search = null, [FromQuery] int offset = 0)
    {
        var query = dbContext.SpeechWordInputs.AsNoTracking();
        if (!scan) query = query.Where(w => w.Source == SpeechWordInputSource.Manual);

        search = search?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            var reading = JapaneseTextHelper.ToHiragana(search);
            query = query.Where(w => w.Text.StartsWith(search) || w.Reading.StartsWith(reading));
        }

        var rows = await query.OrderByDescending(w => w.Source).ThenByDescending(w => w.CreatedAt).ThenBy(w => w.Text).ThenBy(w => w.Reading)
                              .Skip(Math.Max(0, offset)).Take(SpeechWordInputPageSize + 1)
                              .ToListAsync();
        var scanRows = dbContext.SpeechWordInputs.Where(w => w.Source == SpeechWordInputSource.Scan);

        return Results.Ok(new
        {
            items = rows.Take(SpeechWordInputPageSize).Select(SpeechWordInputDto.From),
            hasMore = rows.Count > SpeechWordInputPageSize,
            manualCount = await dbContext.SpeechWordInputs.CountAsync(w => w.Source == SpeechWordInputSource.Manual),
            scanCount = await scanRows.CountAsync(),
            scanRevision = await scanRows.Select(w => w.Revision).FirstOrDefaultAsync()
        });
    }

    [HttpPost("speech-word-inputs")]
    public async Task<IResult> SetSpeechWordInput([FromBody] SaveSpeechWordInputRequest request, [FromServices] SpeechWordInputService inputs,
                                                  CancellationToken ct)
    {
        if (SpeechWordInputDto.ParseForm(request.Form) is not { } form)
            return Results.BadRequest(new { error = "Choose kana or kanji" });
        if (SpeechWordInputService.Normalise(request.Text, request.Reading) is not { } key)
            return Results.BadRequest(new { error = "Enter a word written with kanji and its reading in kana" });

        var row = await inputs.SetManualAsync(key.Text, key.Reading, form, ct);
        if (row == null) return Results.NotFound(new { error = "No dictionary word has this spelling and reading" });

        logger.LogInformation("Admin set the spoken form of {Text} ({Reading}) to {Form}", row.Text, row.Reading, row.Form);
        return Results.Ok(SpeechWordInputDto.From(row));
    }

    [HttpPost("speech-word-inputs/remove")]
    public async Task<IResult> RemoveSpeechWordInput([FromBody] RemoveSpeechWordInputRequest request, [FromServices] SpeechWordInputService inputs,
                                                     CancellationToken ct)
    {
        if (SpeechWordInputService.Normalise(request.Text, request.Reading) is not { } key) return Results.NotFound();
        if (!await inputs.RemoveAsync(key.Text, key.Reading, ct)) return Results.NotFound();

        logger.LogInformation("Admin removed the spoken form of {Text} ({Reading})", key.Text, key.Reading);
        return Results.NoContent();
    }

    [HttpPost("speech-word-inputs/import")]
    [RequestSizeLimit(SpeechWordInputImportMaxBytes)]
    public async Task<IResult> ImportSpeechWordInputs([FromBody] ImportSpeechWordInputsRequest request,
                                                      [FromServices] SpeechWordInputService inputs, CancellationToken ct)
    {
        var revision = request.Revision?.Trim() ?? "";
        if (revision.Length is 0 or > SpeechWordInputService.MaxRevisionLength)
            return Results.BadRequest(new { error = "The file has no revision" });
        if (request.Words is not { Count: > 0 and <= SpeechWordInputService.MaxScanWords })
            return Results.BadRequest(new { error = $"The file must list between 1 and {SpeechWordInputService.MaxScanWords} words" });

        var words = new List<(string Text, string Reading)>(request.Words.Count);
        foreach (var entry in request.Words)
        {
            if (entry is not { Count: 2 } || SpeechWordInputService.Normalise(entry[0], entry[1]) is not { } key)
                return Results.BadRequest(new { error = "Every entry must be a word written with kanji followed by its reading in kana" });
            words.Add(key);
        }

        var (imported, keptManual) = await inputs.ReplaceScanAsync(revision, words, ct);
        logger.LogInformation("Admin imported {Count} scanned spoken forms at revision {Revision}", imported, revision);
        return Results.Ok(new { imported, keptManual });
    }

    /// <summary>A misread belongs to the word on every voice, so the fix is stored for the word instead of regenerating one more clip.</summary>
    [HttpPost("speech-reports/{id:int}/word-input")]
    public async Task<IResult> SetReportWordInput(int id, [FromBody] SetReportWordInputRequest request,
                                                  [FromServices] SpeechWordInputService inputs, CancellationToken ct)
    {
        if (SpeechWordInputDto.ParseForm(request.Form) is not { } form)
            return Results.BadRequest(new { error = "Choose kana or kanji" });

        var report = await SharedVoiceReports().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (report == null) return Results.NotFound();
        if (ReportedWord(report) is not { } word)
            return Results.BadRequest(new { error = "Only a word written with kanji has a choice of spoken form" });

        var row = await inputs.SetManualAsync(word.Key.Text, word.Key.Reading, form, ct);
        if (row == null) return Results.NotFound(new { error = "No dictionary word has this spelling and reading" });

        logger.LogInformation("Admin set the spoken form of {Text} ({Reading}) to {Form} from report {ReportId}", row.Text, row.Reading, row.Form, id);
        return Results.Ok(SpeechWordInputDto.From(row));
    }

    private sealed record ReportedWordInput((string Text, string Reading) Key, SpeechWordInputForm Computed);

    /// <summary>The word a report is about and the form the worker was told to speak, read from the payload the clip was made from.</summary>
    private static ReportedWordInput? ReportedWord(SpeechClipReport report)
    {
        if (report.Kind != SpeechClipKind.Word) return null;

        try
        {
            using var payload = JsonDocument.Parse(report.PayloadJson);
            var root = payload.RootElement;
            var text = root.TryGetProperty("text", out var t) ? t.GetString() : null;
            var reading = root.TryGetProperty("reading", out var r) ? r.GetString() : null;
            if (SpeechWordInputService.Normalise(text, reading) is not { } key) return null;

            var unambiguous = root.TryGetProperty("readingUnambiguous", out var u) && u.ValueKind == JsonValueKind.True;
            var usuallyKana = root.TryGetProperty("usuallyKana", out var k) && k.ValueKind == JsonValueKind.True;
            return new ReportedWordInput(key, unambiguous && !usuallyKana ? SpeechWordInputForm.Kanji : SpeechWordInputForm.Kana);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

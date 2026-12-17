using System.Text;
using Jiten.Api.Helpers;
using Jiten.Api.Services.ExternalMediaList;
using Jiten.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

public partial class UserController
{
    private const int MaxImportFileBytes = 8 * 1024 * 1024;

    /// <summary>
    /// Reads back a media list export (CSV or JSON) and matches it against the catalogue
    /// </summary>
    [HttpPost("media-list/import/file-preview")]
    [Consumes("multipart/form-data")]
    [EnableRateLimiting("import-export")]
    [RequestSizeLimit(MaxImportFileBytes + 4096)]
    [SwaggerOperation(Summary = "Preview a media list import from an exported Jiten file")]
    public async Task<IResult> PreviewMediaListFileImport(IFormFile? file)
    {
        var userId = userService.UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

        if (file == null || file.Length == 0)
            return Results.BadRequest(new { message = "Choose a file to import." });
        if (file.Length > MaxImportFileBytes)
            return Results.BadRequest(new { message = $"File exceeds the {MaxImportFileBytes / (1024 * 1024)} MB limit." });

        string content;
        using (var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            content = await reader.ReadToEndAsync(HttpContext.RequestAborted);

        var parsed = JitenExportParser.Parse(content);
        if (parsed.Error != null)
            return Results.BadRequest(new { message = parsed.Error });
        if (parsed.Entries.Count > MaxImportApplyEntries)
            return Results.BadRequest(new { message = $"File has more than {MaxImportApplyEntries:N0} entries." });

        var byDeck = new Dictionary<int, JitenExportEntry>();
        foreach (var entry in parsed.Entries)
        {
            if (!byDeck.TryGetValue(entry.DeckId, out var existing))
            {
                byDeck[entry.DeckId] = entry;
                continue;
            }

            var strongest = entry.MappedStatus.Rank() > existing.MappedStatus.Rank() ? entry : existing;
            byDeck[entry.DeckId] = strongest with
                                   {
                                       IsFavourite = existing.IsFavourite || entry.IsFavourite,
                                       Progress = (existing.Progress ?? 0) > (entry.Progress ?? 0) ? existing.Progress : entry.Progress,
                                   };
        }

        var fileDeckIds = byDeck.Keys.ToList();

        var decks = await jitenContext.Decks
                                      .AsNoTracking()
                                      .Where(d => fileDeckIds.Contains(d.DeckId) && d.ParentDeckId == null)
                                      .Select(d => new { d.DeckId, d.OriginalTitle, d.RomajiTitle, d.EnglishTitle, d.CoverName, d.MediaType })
                                      .ToDictionaryAsync(d => d.DeckId);

        var matchedDeckIds = decks.Keys.ToList();

        var preferences = await userContext.UserDeckPreferences
                                           .AsNoTracking()
                                           .Where(p => p.UserId == userId && matchedDeckIds.Contains(p.DeckId))
                                           .Select(p => new { p.DeckId, p.Status, p.IsIgnored, p.IsFavourite, p.CurrentEntryId })
                                           .ToDictionaryAsync(p => p.DeckId);

        var passesByDeck = await PassesByDeckAsync(userId, matchedDeckIds);

        var units = await UnitCountsAsync(userId, matchedDeckIds);

        var matched = byDeck
                      .Where(kv => decks.ContainsKey(kv.Key))
                      .Select(kv =>
                      {
                          var deck = decks[kv.Key];
                          var pref = preferences.GetValueOrDefault(kv.Key);
                          var currentStatus = pref != null && pref.Status != DeckStatus.None ? pref.Status : (DeckStatus?)null;
                          var datesTarget = currentStatus is { } status && pref is { IsIgnored: false }
                              ? DatesTarget(status, pref.CurrentEntryId, passesByDeck.GetValueOrDefault(kv.Key) ?? [], kv.Value.MappedStatus)
                              : null;
                          var (startedOn, completedOn) = SourcePassDates(kv.Value);
                          return new
                                 {
                                     deckId = deck.DeckId,
                                     originalTitle = deck.OriginalTitle,
                                     romajiTitle = deck.RomajiTitle,
                                     englishTitle = deck.EnglishTitle,
                                     coverName = deck.CoverName,
                                     mediaType = deck.MediaType,
                                     externalStatus = kv.Value.SourceStatus,
                                     mappedStatus = kv.Value.MappedStatus,
                                     finishedAt = (DateOnly?)null,
                                     startedOn,
                                     completedOn,
                                     startedPrecision = "day",
                                     completedPrecision = "day",
                                     datesTarget = datesTarget == null
                                         ? null
                                         : new
                                           {
                                               inProgress = datesTarget.State == MediaListEntryState.InProgress,
                                               startedOn = datesTarget.StartedOn,
                                               finishedOn = datesTarget.FinishedOn,
                                               hasCharacters = datesTarget.CharactersRead != null,
                                           },
                                     currentCompletions = CompletionDays(passesByDeck.GetValueOrDefault(kv.Key)),
                                     repeatCount = RepeatsBeforeFromTimesCompleted(kv.Value.TimesCompleted, kv.Value.MappedStatus),
                                     charactersRead = kv.Value.CharactersRead,
                                     history = kv.Value.History,
                                     volumes = kv.Value.Volumes,
                                     progress = kv.Value.Progress,
                                     subdeckCount = units.TryGetValue(deck.DeckId, out var unitCount) ? unitCount.Total : (int?)null,
                                     completedUnits = unitCount.Completed,
                                     currentStatus,
                                     isIgnored = pref?.IsIgnored ?? false,
                                     isFavourite = kv.Value.IsFavourite,
                                     score = kv.Value.Score,
                                     note = kv.Value.Note,
                                     currentFavourite = pref?.IsFavourite ?? false,
                                 };
                      })
                      .OrderBy(m => m.originalTitle)
                      .ToList();

        var unmatched = byDeck
                        .Where(kv => !decks.ContainsKey(kv.Key))
                        .Select(kv => new
                                      {
                                          title = kv.Value.Title.Length > 0 ? kv.Value.Title : $"Deck {kv.Key}",
                                          url = (string?)null,
                                          externalStatus = kv.Value.SourceStatus,
                                          mappedStatus = kv.Value.MappedStatus,
                                      })
                        .OrderBy(u => u.title)
                        .ToList();

        var conflicts = matched.Count(m => !m.isIgnored && m.currentStatus != null && m.currentStatus != m.mappedStatus);

        logger.LogInformation("Media list file import preview: UserId={UserId}, Parsed={Parsed}, Matched={Matched}",
                              userId, parsed.Entries.Count, matched.Count);

        return Results.Ok(new
                          {
                              fileName = FileLabel(file.FileName),
                              matched,
                              unmatched,
                              counts = new { total = parsed.Entries.Count, matched = matched.Count, unmatched = unmatched.Count, conflicts },
                          });
    }

    private static (DateOnly? StartedOn, DateOnly? FinishedOn) SourcePassDates(JitenExportEntry entry)
    {
        if (entry.History is not { Count: > 0 } history)
            return (entry.StartedOn, entry.FinishedOn);

        var state = MediaListEntryHelper.EntryStateFor(entry.MappedStatus);
        var pass = history.LastOrDefault(r => r.IsCurrent && r.State == state) ?? history.LastOrDefault(r => r.State == state);
        return (pass?.StartedOn, pass?.FinishedOn);
    }

    /// <summary>A completed title's count includes the entry the status opens; any other title's completions all came before it.</summary>
    private static int? RepeatsBeforeFromTimesCompleted(int timesCompleted, DeckStatus status)
    {
        var before = status == DeckStatus.Completed ? timesCompleted - 1 : timesCompleted;
        return before > 0 ? before : null;
    }

    private static string FileLabel(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).Trim();
        return name.Length > 80 ? name[..80] : name;
    }
}

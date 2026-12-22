using System.Globalization;
using System.Text.RegularExpressions;
using Jiten.Api.Dtos;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Jiten.Core.Utils;

namespace Jiten.Api.Controllers;

public partial class UserController
{
    [GeneratedRegex(@"[\s<>]+")]
    private static partial Regex KeywordSeparators();

    private static bool IsSingleCharacter(string? value) =>
        !string.IsNullOrEmpty(value) && new StringInfo(value).LengthInTextElements == 1;

    /// <summary>Angle brackets are dropped: keywords reach tooltips, which render their content as HTML.</summary>
    private static string? CleanKanjiKeyword(string? keyword)
    {
        var cleaned = KeywordSeparators().Replace(keyword ?? "", " ").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static UserKanjiNoteDto ToDto(UserKanjiNote note) =>
        new() { Character = note.KanjiCharacter, Keyword = note.Keyword, Text = note.Text, CardNote = note.CardNote };

    [HttpGet("kanji-keywords")]
    public async Task<IResult> GetKanjiKeywords()
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        var keywords = await userContext.UserKanjiNotes
                                        .AsNoTracking()
                                        .Where(n => n.UserId == userId && n.Keyword != null)
                                        .ToDictionaryAsync(n => n.KanjiCharacter, n => n.Keyword!);

        return Results.Ok(keywords);
    }

    [HttpGet("kanji-notes/{character}")]
    public async Task<IResult> GetKanjiNote(string character)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();

        var note = await userContext.UserKanjiNotes
                                    .AsNoTracking()
                                    .Where(n => n.UserId == userId && n.KanjiCharacter == character)
                                    .Select(n => new UserKanjiNoteDto { Character = n.KanjiCharacter, Keyword = n.Keyword, Text = n.Text, CardNote = n.CardNote })
                                    .FirstOrDefaultAsync();

        return Results.Ok(note);
    }

    /// <summary>Saves the keyword and the notes together; a request that leaves them all empty removes the row.</summary>
    [HttpPut("kanji-notes/{character}")]
    public async Task<IResult> UpsertKanjiNote(string character, [FromBody] UpsertUserKanjiNoteRequest request)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!IsSingleCharacter(character)) return Results.BadRequest("Not a single kanji.");

        var keyword = CleanKanjiKeyword(request.Keyword);
        var text = request.Text.NullIfBlank();
        if (keyword?.Length > UserKanjiNote.KeywordMaxLength)
            return Results.BadRequest($"Keyword must be {UserKanjiNote.KeywordMaxLength} characters or fewer.");
        var cardNote = request.CardNote.NullIfBlank();
        if (cardNote?.Length > UserKanjiNote.CardNoteMaxLength)
            return Results.BadRequest($"Card note must be {UserKanjiNote.CardNoteMaxLength} characters or fewer.");
        if (text?.Length > UserKanjiNote.TextMaxLength)
            return Results.BadRequest($"Notes must be {UserKanjiNote.TextMaxLength} characters or fewer.");

        var note = await userContext.UserKanjiNotes.FirstOrDefaultAsync(n => n.UserId == userId && n.KanjiCharacter == character);

        if (request.CardNote == null)
            cardNote = note?.CardNote;
        else if (request.Keyword == null && request.Text == null)
            (keyword, text) = (note?.Keyword, note?.Text);

        if (keyword == null && text == null && cardNote == null)
        {
            if (note != null)
            {
                userContext.UserKanjiNotes.Remove(note);
                await userContext.SaveChangesAsync();
            }

            return Results.Ok((UserKanjiNoteDto?)null);
        }

        if (note == null)
        {
            if (!await jitenContext.Kanjis.AnyAsync(k => k.Character == character)) return Results.NotFound();

            note = new UserKanjiNote { UserId = userId, KanjiCharacter = character, Keyword = keyword, Text = text, CardNote = cardNote };
            userContext.UserKanjiNotes.Add(note);
        }
        else
        {
            note.Keyword = keyword;
            note.Text = text;
            note.CardNote = cardNote;
            note.UpdatedAt = DateTime.UtcNow;
        }

        await userContext.SaveChangesAsync();

        return Results.Ok(ToDto(note));
    }

    /// <summary>
    /// Restores the kanji keywords and notes of a backup. An existing field is only replaced when the import overwrites, and one the backup lacks is kept.
    /// </summary>
    private async Task<(int Imported, int Skipped)> ImportKanjiNotesSection(string userId, List<UserKanjiNoteExportDto>? section, bool overwrite)
    {
        if (section is not { Count: > 0 })
            return (0, 0);

        var characters = section.Select(n => n.Character).Where(IsSingleCharacter).Distinct().ToList();

        var existing = await userContext.UserKanjiNotes
                                        .Where(n => n.UserId == userId && characters.Contains(n.KanjiCharacter))
                                        .ToDictionaryAsync(n => n.KanjiCharacter);

        var known = (await jitenContext.Kanjis
                                       .AsNoTracking()
                                       .Where(k => characters.Contains(k.Character))
                                       .Select(k => k.Character)
                                       .ToListAsync()).ToHashSet();

        var imported = 0;
        var skipped = 0;

        foreach (var dto in section)
        {
            var keyword = CleanKanjiKeyword(dto.Keyword);
            var text = dto.Text.NullIfBlank();
            var cardNote = dto.CardNote.NullIfBlank();

            if ((keyword == null && text == null && cardNote == null) || cardNote?.Length > UserKanjiNote.CardNoteMaxLength || keyword?.Length > UserKanjiNote.KeywordMaxLength
                                                  || text?.Length > UserKanjiNote.TextMaxLength || !known.Contains(dto.Character))
            {
                skipped++;
                continue;
            }

            if (existing.TryGetValue(dto.Character, out var row))
            {
                var mergedKeyword = overwrite ? keyword ?? row.Keyword : row.Keyword ?? keyword;
                var mergedText = overwrite ? text ?? row.Text : row.Text ?? text;
                var mergedCardNote = overwrite ? cardNote ?? row.CardNote : row.CardNote ?? cardNote;
                if (row.Keyword == mergedKeyword && row.Text == mergedText && row.CardNote == mergedCardNote)
                {
                    skipped++;
                    continue;
                }

                row.Keyword = mergedKeyword;
                row.Text = mergedText;
                row.CardNote = mergedCardNote;
                row.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                row = new UserKanjiNote
                      {
                          UserId = userId,
                          KanjiCharacter = dto.Character,
                          Keyword = keyword,
                          Text = text,
                          CardNote = cardNote,
                          CreatedAt = dto.CreatedAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(dto.CreatedAt).UtcDateTime : DateTime.UtcNow,
                          UpdatedAt = dto.UpdatedAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(dto.UpdatedAt).UtcDateTime : DateTime.UtcNow
                      };
                userContext.UserKanjiNotes.Add(row);
                existing[dto.Character] = row;
            }

            imported++;
        }

        if (imported > 0)
            await userContext.SaveChangesAsync();

        return (imported, skipped);
    }
}

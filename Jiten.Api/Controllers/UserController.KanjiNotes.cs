using System.Globalization;
using System.Text.RegularExpressions;
using Jiten.Api.Dtos;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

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

    private static string? CleanKanjiNoteText(string? text)
    {
        var cleaned = text?.Trim() ?? "";
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static UserKanjiNoteDto ToDto(UserKanjiNote note) =>
        new() { Character = note.KanjiCharacter, Keyword = note.Keyword, Text = note.Text };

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
                                    .Select(n => new UserKanjiNoteDto { Character = n.KanjiCharacter, Keyword = n.Keyword, Text = n.Text })
                                    .FirstOrDefaultAsync();

        return Results.Ok(note);
    }

    /// <summary>Saves the keyword and the note together; a request that leaves both empty removes the row.</summary>
    [HttpPut("kanji-notes/{character}")]
    public async Task<IResult> UpsertKanjiNote(string character, [FromBody] UpsertUserKanjiNoteRequest request)
    {
        var userId = userService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!IsSingleCharacter(character)) return Results.BadRequest("Not a single kanji.");

        var keyword = CleanKanjiKeyword(request.Keyword);
        var text = CleanKanjiNoteText(request.Text);
        if (keyword?.Length > UserKanjiNote.KeywordMaxLength)
            return Results.BadRequest($"Keyword must be {UserKanjiNote.KeywordMaxLength} characters or fewer.");
        if (text?.Length > UserKanjiNote.TextMaxLength)
            return Results.BadRequest($"Notes must be {UserKanjiNote.TextMaxLength} characters or fewer.");

        var note = await userContext.UserKanjiNotes.FirstOrDefaultAsync(n => n.UserId == userId && n.KanjiCharacter == character);

        if (keyword == null && text == null)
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

            note = new UserKanjiNote { UserId = userId, KanjiCharacter = character, Keyword = keyword, Text = text };
            userContext.UserKanjiNotes.Add(note);
        }
        else
        {
            note.Keyword = keyword;
            note.Text = text;
            note.UpdatedAt = DateTime.UtcNow;
        }

        await userContext.SaveChangesAsync();

        return Results.Ok(ToDto(note));
    }

    /// <summary>
    /// Restores the kanji keywords and notes of a backup. An existing row is only replaced when the import overwrites.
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
            var text = CleanKanjiNoteText(dto.Text);

            if ((keyword == null && text == null) || keyword?.Length > UserKanjiNote.KeywordMaxLength
                                                  || text?.Length > UserKanjiNote.TextMaxLength || !known.Contains(dto.Character))
            {
                skipped++;
                continue;
            }

            if (existing.TryGetValue(dto.Character, out var row))
            {
                if (!overwrite || (row.Keyword == keyword && row.Text == text))
                {
                    skipped++;
                    continue;
                }

                row.Keyword = keyword;
                row.Text = text;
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

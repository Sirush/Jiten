using System.Globalization;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core;
using Jiten.Core.Data.JMDict;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

/// <summary>
/// Reference data for the kanji writing test. Grading happens in the browser.
/// </summary>
[ApiController]
[Route("api/kanji/writing")]
[EnableRateLimiting("fixed")]
[Produces("application/json")]
public class KanjiWritingController(
    JitenDbContext context,
    IKanjiKnowledgeService kanjiKnowledge,
    IKanjiConfusableService kanjiConfusables,
    ICurrentUserService currentUserService) : ControllerBase
{
    public const int MaxPromptCharacters = 40;
    private const int MaxMeanings = 3;
    private const int MinGrade = 1;
    private const int MaxGrade = 6;

    [HttpGet("prompts")]
    [SwaggerOperation(Summary = "Get writing prompts for several kanji",
                      Description = "Returns, for each character that has KanjiVG data, its meanings and readings, the reference strokes on a 109x109 viewBox, every KanjiVG variant (alternative stroke orders and written forms), up to four look-alike kanji with their strokes, and an example word. Characters without stroke data are left out. Stroke data come from KanjiVG (CC BY-SA 3.0).")]
    [ProducesResponseType(typeof(List<KanjiWritingPromptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ResponseCache(Duration = 3600, VaryByQueryKeys = ["characters"])]
    public async Task<IResult> GetPrompts([FromQuery] string characters = "")
    {
        var requested = new List<string>();
        var elements = StringInfo.GetTextElementEnumerator(characters);
        while (elements.MoveNext() && requested.Count <= MaxPromptCharacters)
            requested.Add(elements.GetTextElement());
        if (requested.Count > MaxPromptCharacters)
            return Results.BadRequest(new { message = $"Ask for up to {MaxPromptCharacters} characters." });

        var distinct = requested.Distinct().ToList();
        var strokes = await context.KanjiStrokes.AsNoTracking()
                                   .Where(k => distinct.Contains(k.Character))
                                   .Select(k => new { k.Character, k.Paths, k.StrokeTypes, k.NumberPositions })
                                   .ToDictionaryAsync(k => k.Character);
        var found = distinct.Where(strokes.ContainsKey).ToList();
        if (found.Count == 0)
            return Results.Ok(new List<KanjiWritingPromptDto>());

        var variants = (await context.KanjiStrokeVariants.AsNoTracking()
                                     .Where(v => found.Contains(v.Character))
                                     .Select(v => new { v.Character, v.Variant, v.Paths, v.StrokeTypes })
                                     .ToListAsync())
            .ToLookup(v => v.Character);

        var kanji = await context.Kanjis.AsNoTracking()
                                 .Where(k => found.Contains(k.Character))
                                 .Select(k => new { k.Character, k.Meanings, k.OnReadings, k.KunReadings })
                                 .ToDictionaryAsync(k => k.Character);

        var exampleWords = await LoadExampleWords(found);
        var confusables = await LoadConfusables(found);

        var prompts = found.Select(character =>
        {
            var reference = strokes[character];
            var info = kanji.GetValueOrDefault(character);
            return new KanjiWritingPromptDto
                   {
                       Character = character,
                       Meanings = info?.Meanings.Take(MaxMeanings).ToList() ?? [],
                       OnReadings = info?.OnReadings ?? [],
                       KunReadings = info?.KunReadings ?? [],
                       Reference = new KanjiWritingReferenceDto
                                   {
                                       Paths = reference.Paths, StrokeTypes = reference.StrokeTypes,
                                       NumberPositions = reference.NumberPositions
                                   },
                       Variants = variants[character]
                                  .OrderBy(v => v.Variant, StringComparer.Ordinal)
                                  .Select(v => new KanjiWritingVariantDto { Name = v.Variant, Paths = v.Paths, StrokeTypes = v.StrokeTypes })
                                  .ToList(),
                       Confusables = confusables.GetValueOrDefault(character) ?? [],
                       ExampleWord = exampleWords.GetValueOrDefault(character)
                   };
        }).ToList();

        return Results.Ok(prompts);
    }

    [HttpGet("grade/{grade:int}")]
    [SwaggerOperation(Summary = "Get the kanji of a school grade",
                      Description = "Returns the kanji taught in a Japanese elementary school grade (1 to 6) that have KanjiVG data, most frequent first.")]
    [ProducesResponseType(typeof(List<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ResponseCache(Duration = 60 * 60 * 24)]
    public async Task<IResult> GetGradeKanji([FromRoute] int grade)
    {
        if (grade is < MinGrade or > MaxGrade)
            return Results.BadRequest(new { message = $"Grade must be between {MinGrade} and {MaxGrade}." });

        var characters = await context.Kanjis.AsNoTracking()
                                      .Where(k => k.Grade == grade && context.KanjiStrokes.Any(s => s.Character == k.Character))
                                      .OrderBy(k => k.FrequencyRank == null)
                                      .ThenBy(k => k.FrequencyRank)
                                      .ThenBy(k => k.Character)
                                      .Select(k => k.Character)
                                      .ToListAsync();
        return Results.Ok(characters);
    }

    [HttpGet("known")]
    [Authorize]
    [SwaggerOperation(Summary = "Get the kanji the current user knows",
                      Description = "Returns the kanji the user knows through an anchor word or through known vocabulary, limited to those with KanjiVG data, in learning order.")]
    [ProducesResponseType(typeof(List<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IResult> GetKnownKanji()
    {
        var userId = currentUserService.UserId;
        if (userId == null)
            return Results.Unauthorized();

        var known = (await kanjiKnowledge.GetKnownKanji(userId)).ToList();
        if (known.Count == 0)
            return Results.Ok(new List<string>());

        var characters = await context.Kanjis.AsNoTracking()
                                      .Where(k => known.Contains(k.Character) && context.KanjiStrokes.Any(s => s.Character == k.Character))
                                      .OrderBy(k => k.ComponentOrder == null)
                                      .ThenBy(k => k.ComponentOrder)
                                      .ThenBy(k => k.Character)
                                      .Select(k => k.Character)
                                      .ToListAsync();
        return Results.Ok(characters);
    }

    private async Task<Dictionary<string, List<KanjiWritingConfusableDto>>> LoadConfusables(List<string> characters)
    {
        var lookAlikes = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var character in characters)
            lookAlikes[character] = await kanjiConfusables.GetConfusables(character);

        var wanted = lookAlikes.Values.SelectMany(c => c).Distinct().ToList();
        if (wanted.Count == 0)
            return [];

        var strokes = await context.KanjiStrokes.AsNoTracking()
                                   .Where(k => wanted.Contains(k.Character))
                                   .Select(k => new { k.Character, k.Paths, k.StrokeTypes })
                                   .ToDictionaryAsync(k => k.Character);

        return lookAlikes.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Where(strokes.ContainsKey)
                        .Select(c => new KanjiWritingConfusableDto { Character = c, Paths = strokes[c].Paths, StrokeTypes = strokes[c].StrokeTypes })
                        .ToList());
    }

    /// <summary>The anchor word of each kanji, or its most frequent word when it has none.</summary>
    private async Task<Dictionary<string, KanjiWritingWordDto>> LoadExampleWords(List<string> characters)
    {
        var picks = (await context.KanjiAnchorWords.AsNoTracking()
                                  .Where(a => characters.Contains(a.KanjiCharacter))
                                  .Select(a => new { a.KanjiCharacter, a.WordId, a.ReadingIndex })
                                  .ToListAsync())
            .ToDictionary(a => a.KanjiCharacter, a => (a.WordId, ReadingIndex: (short)a.ReadingIndex));

        foreach (var character in characters.Where(c => !picks.ContainsKey(c)))
        {
            var top = await context.WordKanjis.AsNoTracking()
                                   .Where(wk => wk.KanjiCharacter == character)
                                   .Select(wk => new { wk.WordId, wk.ReadingIndex })
                                   .Distinct()
                                   .Join(context.WordFormFrequencies.AsNoTracking(),
                                         wk => new { wk.WordId, wk.ReadingIndex },
                                         wff => new { wff.WordId, wff.ReadingIndex },
                                         (wk, wff) => new { wk.WordId, wk.ReadingIndex, Rank = wff.FrequencyRank })
                                   .Where(x => x.Rank > 0)
                                   .OrderBy(x => x.Rank)
                                   .FirstOrDefaultAsync();
            if (top != null)
                picks[character] = (top.WordId, top.ReadingIndex);
        }

        if (picks.Count == 0)
            return [];

        var wordIds = picks.Values.Select(p => p.WordId).Distinct().ToList();
        var forms = await WordFormHelper.LoadWordForms(context, wordIds);
        var glosses = new Dictionary<int, string?>();
        var definitions = await context.Definitions.AsNoTracking()
                                       .Where(d => wordIds.Contains(d.WordId))
                                       .OrderBy(d => d.WordId).ThenBy(d => d.SenseIndex)
                                       .Select(d => new { d.WordId, Meaning = d.EnglishMeanings.FirstOrDefault() })
                                       .ToListAsync();
        foreach (var definition in definitions)
            glosses.TryAdd(definition.WordId, definition.Meaning);

        var words = new Dictionary<string, KanjiWritingWordDto>();
        foreach (var (character, pick) in picks)
        {
            if (!forms.TryGetValue((pick.WordId, pick.ReadingIndex), out var form))
                continue;

            var kanjiStart = form.Text.IndexOf(character, StringComparison.Ordinal);
            var reading = RubyTextHelper.KanaFromRubyText(form.RubyText);
            if (kanjiStart < 0 || reading == null)
                continue;

            words[character] = new KanjiWritingWordDto
                               {
                                   WordId = pick.WordId, ReadingIndex = (byte)pick.ReadingIndex, Text = form.Text, Reading = reading,
                                   KanjiStart = kanjiStart, Gloss = glosses.GetValueOrDefault(pick.WordId)
                               };
        }

        return words;
    }
}

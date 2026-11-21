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

/// <summary>Reference data for the kanji writing test. Grading happens in the browser.</summary>
[ApiController]
[Route("api/kanji/writing")]
[EnableRateLimiting("fixed")]
[Produces("application/json")]
public class KanjiWritingController(
    JitenDbContext context,
    IKanjiKnowledgeService kanjiKnowledge,
    IKanjiConfusableService kanjiConfusables,
    IKanjiWritingWordService writingWords,
    ICurrentUserService currentUserService) : ControllerBase
{
    public const int MaxPromptCharacters = 40;
    private const int MaxMeanings = 3;
    private const int MinGrade = 1;
    private const int MaxGrade = 6;
    private const int MaxBlankedKanji = 12;
    private const int MaxExcludedSentences = 100;

    [HttpGet("prompts")]
    [SwaggerOperation(Summary = "Get writing prompts for several kanji",
                      Description = "Returns, for each character that has KanjiVG data, its meanings and readings, the reference strokes on a 109x109 viewBox, every KanjiVG variant (alternative stroke orders and written forms), up to four look-alike kanji with their strokes, and an example word. Characters without stroke data are left out. Stroke data come from KanjiVG (CC BY-SA 3.0).")]
    [ProducesResponseType(typeof(List<KanjiWritingPromptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ResponseCache(Duration = 3600, VaryByQueryKeys = ["characters"])]
    public async Task<IResult> GetPrompts([FromQuery] string characters = "")
    {
        var requested = TextElementHelper.SplitCapped(characters, MaxPromptCharacters);
        if (requested == null)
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

    [HttpGet("words")]
    [Authorize]
    [SwaggerOperation(Summary = "Get words to write whole",
                      Description = "Returns words whose kanji all have KanjiVG data, each with its reading, first meaning and kanji positions. Source 'known' draws from the words the user has learned; source 'deck' draws from a media deck, limited to learned words unless includeUnknown is set. Order is 'random' or 'frequency' (most frequent first). A page holds up to 50 words; pass nextOffset back as 'offset' for the following page, with the same 'seed' when the order is random.")]
    [ProducesResponseType(typeof(KanjiWritingWordPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IResult> GetWords([FromQuery] string source = "known", [FromQuery] int? deckId = null, [FromQuery] int count = 10,
                                        [FromQuery] string order = "random", [FromQuery] bool includeUnknown = false,
                                        [FromQuery] int? seed = null, [FromQuery] int offset = 0)
    {
        if (currentUserService.UserId == null)
            return Results.Unauthorized();

        if (source is not ("known" or "deck"))
            return Results.BadRequest(new { message = "Source must be 'known' or 'deck'." });
        if (source == "deck" && deckId == null)
            return Results.BadRequest(new { message = "A deck source needs a deckId." });
        if (order is not ("random" or "frequency"))
            return Results.BadRequest(new { message = "Order must be 'random' or 'frequency'." });

        var words = await writingWords.GetWords(source == "deck" ? deckId : null, count, order == "frequency", includeUnknown,
                                                seed ?? Random.Shared.Next(), offset);
        return Results.Ok(words);
    }

    [HttpGet("sentences")]
    [SwaggerOperation(Summary = "Get sentence prompts for a word",
                      Description = "Returns up to five short example sentences that use the word form, each with the position of the word and its reading in kana as inflected there. A sentence is left out when a kanji listed in 'kanji' appears outside the word, since it would show the answer. Sentences from deckId come first. Pass the ids already shown in 'exclude' (comma separated) to get others.")]
    [ProducesResponseType(typeof(List<KanjiWritingSentenceDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IResult> GetSentences([FromQuery] int wordId, [FromQuery] byte readingIndex, [FromQuery] string kanji = "",
                                            [FromQuery] int? deckId = null, [FromQuery] string exclude = "")
    {
        var blanked = TextElementHelper.SplitCapped(kanji, MaxBlankedKanji);
        if (blanked == null)
            return Results.BadRequest(new { message = $"List up to {MaxBlankedKanji} kanji." });

        var excluded = new HashSet<long>();
        foreach (var part in exclude.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || excluded.Count >= MaxExcludedSentences)
                return Results.BadRequest(new { message = $"Exclude takes up to {MaxExcludedSentences} sentence ids." });
            excluded.Add(id);
        }

        return Results.Ok(await writingWords.GetSentences(wordId, readingIndex, blanked.Distinct().ToList(), deckId, excluded));
    }

    [HttpGet("decks")]
    [Authorize]
    [SwaggerOperation(Summary = "Get the decks the current user can draw words from",
                      Description = "Returns the media decks among the user's study decks, in the user's own order.")]
    [ProducesResponseType(typeof(List<KanjiWritingDeckDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IResult> GetDecks()
    {
        var userId = currentUserService.UserId;
        return userId == null ? Results.Unauthorized() : Results.Ok(await writingWords.GetDecks(userId));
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

        var unanchored = characters.Where(c => !picks.ContainsKey(c)).ToList();
        foreach (var (character, top) in await KanjiWordRanking.TopWords(context, unanchored))
            picks[character] = top;

        if (picks.Count == 0)
            return [];

        var wordIds = picks.Values.Select(p => p.WordId).Distinct().ToList();
        var forms = await WordFormHelper.LoadWordForms(context, wordIds);
        var glosses = await KanjiWritingWordService.LoadGlosses(context, wordIds);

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

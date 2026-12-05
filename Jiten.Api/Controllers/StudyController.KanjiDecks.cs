using Jiten.Api.Dtos.Requests;
using Jiten.Api.Enums;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Core.Data;
using Jiten.Core.Data.FSRS;
using Jiten.Core.Data.JMDict;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

public partial class StudyController
{
    private const int MaxKanjiPerRequest = 10_000;
    private const int MaxKanjiTextLength = 200_000;

    [HttpPost("study-decks/{id:int}/kanji/batch")]
    [SwaggerOperation(Summary = "Add several kanji to a kanji list deck",
                      Description = "Adds the listed characters, then every kanji in the pasted text, in order. Kanji already in the list and repeats are skipped; characters missing from the kanji dictionary are counted as unknown.")]
    public async Task<IResult> BatchAddDeckKanji(int id, BatchDeckKanjiRequest request)
    {
        var (requested, inputError) = RequestedKanji(request.Characters, request.Text);
        if (inputError != null) return Results.BadRequest(inputError);
        if (requested.Count == 0)
            return Results.BadRequest("No kanji provided.");

        var error = await ValidateKanjiListDeck(id, "Kanji can only be added to kanji list decks.");
        if (error != null) return error;

        await using var transaction = await userContext.Database.BeginTransactionAsync();
        var existing = (await userContext.UserStudyDeckKanji.Where(k => k.UserStudyDeckId == id).Select(k => k.KanjiCharacter).ToListAsync())
            .ToHashSet(StringComparer.Ordinal);
        var sortOrder = await userContext.UserStudyDeckKanji.Where(k => k.UserStudyDeckId == id).MaxAsync(k => (int?)k.SortOrder) ?? -1;

        var plan = await PlanDeckKanji(requested, existing);
        foreach (var character in plan.Added)
            userContext.UserStudyDeckKanji.Add(new UserStudyDeckKanji { UserStudyDeckId = id, KanjiCharacter = character, SortOrder = ++sortOrder });

        if (plan.Added.Count > 0)
        {
            await userContext.SaveChangesAsync();
            await transaction.CommitAsync();
            await sessionService.BumpStudyOverviewVersion(currentUserService.UserId!);
        }

        return Results.Ok(new { added = plan.Added.Count, skipped = plan.Skipped, unknown = plan.Unknown });
    }

    private sealed record KanjiListPlan(List<string> Added, int Skipped, int Unknown);

    private static (List<string> Requested, string? Error) RequestedKanji(IEnumerable<string>? characters, string? text)
    {
        if (text is { Length: > MaxKanjiTextLength })
            return ([], $"Text can be at most {MaxKanjiTextLength:N0} characters.");

        var requested = (characters ?? []).Concat(KanjiCharacters.In(text ?? "")).ToList();
        return requested.Count > MaxKanjiPerRequest
            ? ([], $"Maximum of {MaxKanjiPerRequest:N0} kanji per batch.")
            : (requested, null);
    }

    /// <summary>The batch-add rules, shared with deck creation: repeats and kanji already listed are skipped, characters outside the kanji dictionary are unknown.</summary>
    private async Task<KanjiListPlan> PlanDeckKanji(List<string> requested, HashSet<string> existing)
    {
        var inDictionary = await kanjiDeckResolver.Describe(requested.Where(KanjiCharacters.IsSingle));

        var added = new List<string>();
        int skipped = 0, unknown = 0;
        foreach (var character in requested)
        {
            if (!inDictionary.ContainsKey(character))
                unknown++;
            else if (!existing.Add(character))
                skipped++;
            else
                added.Add(character);
        }

        return new KanjiListPlan(added, skipped, unknown);
    }

    [HttpPost("study-decks/{id:int}/kanji/batch-delete")]
    [SwaggerOperation(Summary = "Remove several kanji from a kanji list deck")]
    public async Task<IResult> BatchRemoveDeckKanji(int id, BatchDeckKanjiRequest request)
    {
        if (request.Characters.Count == 0)
            return Results.BadRequest("No kanji provided.");
        if (request.Characters.Count > MaxKanjiPerRequest)
            return Results.BadRequest($"Maximum of {MaxKanjiPerRequest:N0} kanji per batch.");

        var error = await ValidateKanjiListDeck(id, "Kanji can only be removed from kanji list decks.");
        if (error != null) return error;

        var characters = request.Characters.Distinct(StringComparer.Ordinal).ToList();
        var removed = await userContext.UserStudyDeckKanji
                                       .Where(k => k.UserStudyDeckId == id && characters.Contains(k.KanjiCharacter))
                                       .ExecuteDeleteAsync();
        if (removed > 0)
            await sessionService.BumpStudyOverviewVersion(currentUserService.UserId!);

        return Results.Ok(new { removed });
    }

    [HttpGet("study-decks/{id:int}/kanji")]
    [SwaggerOperation(Summary = "List the kanji of a kanji deck",
                      Description = "A page of the deck's kanji, each with its first meaning, school grade, JLPT level (5 = N5), frequency rank, occurrences in the deck's media (media decks only) and the user's status for it (new without a card, then learning, young, mature, mastered, suspended or blacklisted) with the card state, if any. Known kanji stay in the list. A deck that includes components lists them before the kanji they belong to, with componentOf naming that kanji. search takes kanji, a meaning, or a reading in kana; sortBy is frequency, occurrences, jlpt, grade or kanken (level 10 first), anything else is deck order; status and jlpt are comma-separated statuses and JLPT levels; jouyou is only or exclude. total counts the kanji that match, deckTotal the whole deck.")]
    public async Task<IResult> GetDeckKanji(int id, [FromQuery] int offset = 0, [FromQuery] int limit = 200, [FromQuery] string? search = null,
                                            [FromQuery] string sortBy = "", [FromQuery] SortOrder sortOrder = SortOrder.Ascending,
                                            [FromQuery] string? status = null, [FromQuery] string? jlpt = null,
                                            [FromQuery] KanjiJouyouFilter? jouyou = null)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();

        var studyDeck = await userContext.UserStudyDecks.AsNoTracking()
                                         .FirstOrDefaultAsync(sd => sd.UserStudyDeckId == id && sd.UserId == userId);
        if (studyDeck == null) return Results.NotFound();
        if (studyDeck.DeckType != StudyDeckType.KanjiDynamic)
            return Results.BadRequest("Only kanji decks have a kanji list.");

        var page = await kanjiDeckList.GetPage(await kanjiDeckResolver.SpecOf(studyDeck), userId,
                                               new KanjiDeckListQuery(offset, limit, search, sortBy, sortOrder, status, jlpt, jouyou));
        return Results.Ok(page);
    }

    [HttpGet("kanji/{character}/decks")]
    [SwaggerOperation(Summary = "Get the user's kanji list decks for a kanji",
                      Description = "Every kanji list deck of the user, in deck order, with whether it holds the kanji.")]
    public async Task<IResult> GetKanjiListDecks(string character)
    {
        var userId = currentUserService.UserId;
        if (userId == null) return Results.Unauthorized();
        if (!KanjiCharacters.IsSingle(character)) return Results.BadRequest(KanjiCharacters.SingleRequiredError);

        var decks = await userContext.UserStudyDecks.AsNoTracking()
                                     .Where(sd => sd.UserId == userId && sd.DeckType == StudyDeckType.KanjiDynamic
                                                                      && sd.KanjiSource == KanjiDeckSource.List)
                                     .OrderByDescending(sd => sd.IsActive)
                                     .ThenBy(sd => sd.SortOrder)
                                     .Select(sd => new
                                                   {
                                                       userStudyDeckId = sd.UserStudyDeckId,
                                                       name = sd.Name,
                                                       contains = sd.KanjiList.Any(k => k.KanjiCharacter == character)
                                                   })
                                     .ToListAsync();
        return Results.Ok(decks);
    }

    private async Task<IResult?> ValidateKanjiListDeck(int id, string wrongTypeMessage)
        => (await GetOwnedStudyDeck(id, sd => sd is { DeckType: StudyDeckType.KanjiDynamic, KanjiSource: KanjiDeckSource.List }, wrongTypeMessage)).Error;
}

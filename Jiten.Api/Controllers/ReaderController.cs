using System.Globalization;
using Jiten.Api.Dtos;
using Jiten.Api.Dtos.Requests;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Api.Telemetry;
using Jiten.Core;
using Jiten.Core.Data;
using Jiten.Core.Data.JMDict;
using Jiten.Parser;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

[ApiController]
[Route("api/reader")]
[Authorize]
public class ReaderController(
    JitenDbContext context,
    IDbContextFactory<JitenDbContext> contextFactory,
    ICurrentUserService currentUserService,
    IParseThrottleService parseThrottle,
    IStudyDeckMembershipService deckMembership,
    IFrequencySourceResolver frequencySource,
    IParseVersionProvider parseVersionProvider,
    ILogger<ReaderController> logger) : ControllerBase
{
    [HttpPost("ping")]
    public IResult Ping()
    {
        return Results.Ok(new { success = true });
    }

    [HttpGet("version")]
    [AllowAnonymous]
    [ResponseCache(Duration = 60, Location = ResponseCacheLocation.Any)]
    [SwaggerOperation(Summary = "Current parser version",
                      Description = "Opaque string compared by equality with the parseVersion returned by reader/parse. A different value means saved parse results are outdated and should be parsed again.")]
    [ProducesResponseType(typeof(ReaderVersionResponse), StatusCodes.Status200OK)]
    public async Task<IResult> Version(CancellationToken ct)
    {
        return Results.Ok(new ReaderVersionResponse(await parseVersionProvider.GetAsync(ct)));
    }

    /// <summary>
    /// Parses the provided text and returns a sequence of parsed and unparsed segments as deck words.
    /// </summary>
    /// <param name="request">Request containing text to parse.</param>
    /// <returns>List of parsed and unparsed segments preserving original order.</returns>
    [HttpPost("parse")]
    [SwaggerOperation(Summary = "Parse text into words",
                      Description = "Parses the provided text and returns parsed words and any gaps as separate items, preserving order. A vocabulary entry carries isLeech: true when the user's card for it is an active leech under their leech threshold; the field is omitted otherwise. Text may carry furigana as {base'reading}, which steers the choice of reading; token offsets index the text as sent, so a token spanning annotated and plain characters includes the markup between them.")]
    // [ProducesResponseType(typeof(List<DeckWordDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IResult> Parse(ReaderParseRequest request)
    {
        var totalLength = request.Text.Sum(t => t.Length);
        if (totalLength > 81000)
            return Results.BadRequest("Text is too long");

        var extracted = request.Text.Select(FuriganaHintExtractor.Extract).ToArray();
        var parsedLength = extracted.Sum(e => e.CleanText.Length);

        var userId = currentUserService.UserId;
        if (userId != null && !parseThrottle.TryConsume(userId, parsedLength, out var retryAfter))
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", "reader-parse"),
                                            new KeyValuePair<string, object?>("partition", "user"));
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        var parseVersion = await parseVersionProvider.GetAsync();

        List<List<ReaderToken>> allTokens = new();
        List<ReaderWord> allWords = new();
        HashSet<(int WordId, byte ReadingIndex)> emittedWords = new();
        var parsedParagraphs = await ParagraphParser.ParseAsync(contextFactory, request.Text);

        var wordIds = parsedParagraphs.SelectMany(p => p).Select(w => w.WordId).Distinct().ToList();
        var jmdictWords = await context.JMDictWords.Where(w => wordIds.Contains(w.WordId)).Include(w => w.Definitions.OrderBy(d => d.SenseIndex)).ToDictionaryAsync(w => w.WordId);
        var readerForms = await WordFormHelper.LoadWordForms(context, wordIds);
        var readerFormFreqs = await frequencySource.LoadFrequencies(context, wordIds);

        var distinctKeys = parsedParagraphs.SelectMany(p => p.Select(dw => (dw.WordId, dw.ReadingIndex))).Distinct().ToList();
        var knownStates = await currentUserService.GetKnownWordsState(distinctKeys);
        var leechKeys = await currentUserService.GetLeechKeys(distinctKeys);
        var deckMembershipMap = await deckMembership.GetDeckMembership(distinctKeys);

        for (var i = 0; i < parsedParagraphs.Count; i++)
        {
            List<DeckWord>? parsedWords = parsedParagraphs[i];
            List<ReaderToken> tokens = new();
            var (cleanText, hints) = extracted[i];
            var sourceOffsets = hints.Length > 0 ? new FuriganaOffsetMap(hints) : null;
            int currentPosition = 0;

            foreach (var word in parsedWords)
            {
                int position = JapaneseTextHelper.IndexOfIgnoringKanaScript(cleanText, word.OriginalText, currentPosition);
                if (position >= 0)
                {
                    int end = position + word.OriginalText.Length;
                    var (sourceStart, sourceEnd) = sourceOffsets?.ToAnnotated(position, end) ?? (position, end);
                    tokens.Add(new ReaderToken
                               {
                                   WordId = word.WordId, ReadingIndex = word.ReadingIndex, Start = sourceStart,
                                   End = sourceEnd, Length = sourceEnd - sourceStart,
                                   Conjugations = word.Conjugations
                               });
                    currentPosition = end;
                    if (!emittedWords.Add((word.WordId, word.ReadingIndex)))
                        continue;

                    var jmdictWord = jmdictWords[word.WordId];
                    knownStates.TryGetValue((word.WordId, word.ReadingIndex), out var knownState);
                    deckMembershipMap.TryGetValue((word.WordId, word.ReadingIndex), out var studyDeckIds);
                    var rdrForm = readerForms.GetValueOrDefault((word.WordId, (short)word.ReadingIndex));
                    var rdrFormFreq = readerFormFreqs.Resolve(word.WordId, (short)word.ReadingIndex);
                    var readerWord = new ReaderWord()
                                     {
                                         WordId = word.WordId, ReadingIndex = word.ReadingIndex,
                                         Spelling = rdrForm?.Text ?? "", Reading = rdrForm?.RubyText ?? "",
                                         PartsOfSpeech = jmdictWord.PartsOfSpeech.ToHumanReadablePartsOfSpeech(), MeaningsChunks =
                                             jmdictWord.Definitions.Where(d => d.EnglishMeanings.Count > 0)
                                                       .Select(d => d.EnglishMeanings).ToList(),
                                         MeaningsPartOfSpeech = jmdictWord.Definitions.SelectMany(d => d.PartsOfSpeech).ToList() ?? [""],
                                         FrequencyRank = rdrFormFreq.Rank,
                                         FrequencyRankSource = rdrFormFreq.Source,
                                         IsFrequencyFallback = rdrFormFreq.IsFallback ? true : null,
                                         KnownState = knownState ?? [KnownState.New],
                                         IsLeech = leechKeys.Contains((word.WordId, word.ReadingIndex)) ? true : null,
                                         PitchAccents = PitchAccentResolver.For(jmdictWord, rdrForm) ?? new(),
                                         StudyDeckIds = studyDeckIds ?? new(),
                                     };
                    allWords.Add(readerWord);
                }
            }

            allTokens.Add(tokens);
        }

        logger.LogInformation("Reader parsed text: ParagraphCount={ParagraphCount}, TotalWords={TotalWords}, TotalLength={TotalLength}",
                              request.Text.Length, parsedParagraphs.Sum(p => p.Count), totalLength);
        return Results.Ok(new { tokens = allTokens, vocabulary = allWords, parseVersion });
    }

    [HttpPost("lookup-vocabulary")]
    [SwaggerOperation(Summary = "Lookup vocabulary known states",
                      Description = "Returns the known state for each word/reading combination for the authenticated user. result, decks and leeches are in request order; leeches[i] is true when the user's card for that word is an active leech under their leech threshold.")]
    public async Task<IResult> LookupVocabulary(LookupVocabularyRequest request)
    {
        var keys = request.Words.Select(w => (w[0], (byte)w[1])).ToList();
        var knownStates = await currentUserService.GetKnownWordsState(keys);
        var leechKeys = await currentUserService.GetLeechKeys(keys);
        var deckMembershipMap = await deckMembership.GetDeckMembership(keys);

        var result = request.Words.Select(w =>
                                              knownStates.TryGetValue((w[0], (byte)w[1]), out var state)
                                                  ? state.Select(s => (int)s)
                                                  : [0]
                                         ).ToList();

        var decks = request.Words.Select(w =>
                                             deckMembershipMap.TryGetValue((w[0], (byte)w[1]), out var deckIds)
                                                 ? deckIds
                                                 : new List<int>()
                                        ).ToList();

        var leeches = keys.Select(leechKeys.Contains).ToList();

        return Results.Ok(new { result = result, decks = decks, leeches = leeches });
    }
}
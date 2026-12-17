using System.Security.Claims;
using System.Globalization;
using System.Text.Json;
using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Api.Services.UserVoices;
using Jiten.Api.Services.Worker;
using Jiten.Api.Telemetry;
using Jiten.Core.Data.Authentication;
using Jiten.Core.Data.Billing;
using Jiten.Core.Data.Speech;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Jiten.Api.Controllers;

[ApiController]
[Route("api/tts")]
[AllowAnonymous]
[EnableRateLimiting("fixed")]
public class TtsController(
    ITtsService ttsService,
    SpeechVoiceCatalog voiceCatalog,
    WorkerSpeechService workerSpeech,
    UserVoiceService userVoices,
    IJitenPlusService jitenPlusService,
    InternalSsrKey internalSsrKey) : ControllerBase
{
    public const string FallbackHeader = "X-Tts-Fallback";

    private WorkerRequester? _requester;

    private string? UserId => User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

    /// <summary>The list is the same for every caller, so browsers may keep it for a few minutes.</summary>
    [HttpGet("voices")]
    public async Task<IResult> GetVoices()
    {
        var voices = await voiceCatalog.GetEnabledAsync();
        Response.Headers.CacheControl = "public, max-age=300";
        return Results.Ok(voices.Select(v => new SpeechVoiceDto(v.Id, v.Label,
                                                                 v.Gender == SpeechVoiceGender.Male ? "male" : "female",
                                                                 v.SupportsWords, v.SupportsSentences,
                                                                 v.Tier == SpeechVoiceTier.Plus)));
    }

    [HttpGet("word/{wordId:int}/{readingIndex:int}")]
    public Task<IResult> GetWordAudio(int wordId, int readingIndex, [FromQuery] string voice = TtsService.DefaultVoice, CancellationToken ct = default) =>
        ServeAsync(voice, WordSource(wordId, readingIndex, "Word not found", ct), sample: false, ct);

    [HttpGet("sentence/{sentenceId:long}")]
    public Task<IResult> GetSentenceAudio(long sentenceId, [FromQuery] string voice = TtsService.DefaultVoice, CancellationToken ct = default) =>
        ServeAsync(voice, SentenceSource(() => LoadContentAsync(SpeechItem.ForSentence(sentenceId), ct), cacheable: true, "Sentence not found", ct),
                   sample: false, ct);

    [HttpGet("custom-sentence/{id:int}")]
    public async Task<IResult> GetCustomSentenceAudio(int id, [FromQuery] string voice = TtsService.DefaultVoice, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(UserId)) return Results.Unauthorized();

        return await ServeAsync(voice, SentenceSource(() => LoadContentAsync(SpeechItem.ForCustomSentence(id), ct), cacheable: false,
                                                      "Sentence not found", ct), sample: false, ct);
    }

    [HttpGet("sample/word/{index:int}")]
    public Task<IResult> GetSampleWordAudio(int index, [FromQuery] string voice = TtsService.DefaultVoice, CancellationToken ct = default)
    {
        if (index < 0 || index >= TtsSamples.Words.Count) return Task.FromResult(Results.NotFound(new { error = "Sample not found" }));

        var (wordId, readingIndex) = TtsSamples.Words[index];
        return ServeAsync(voice, WordSource(wordId, readingIndex, "Sample not found", ct), sample: true, ct);
    }

    [HttpGet("sample/sentence/{index:int}")]
    public Task<IResult> GetSampleSentenceAudio(int index, [FromQuery] string voice = TtsService.DefaultVoice, CancellationToken ct = default)
    {
        if (index < 0 || index >= TtsSamples.Sentences.Count) return Task.FromResult(Results.NotFound(new { error = "Sample not found" }));

        return ServeAsync(voice, SentenceSource(() => Task.FromResult(SpeechContent.Sentence(TtsSamples.Sentences[index])), cacheable: true,
                                                "Sample not found", ct), sample: true, ct);
    }

    private SpeechSource SentenceSource(Func<Task<SpeechContent>> load, bool cacheable, string notFoundError, CancellationToken ct)
    {
        var rateLimitKey = GetRateLimitKey();
        return new SpeechSource(SpeechClipKind.Sentence, load,
            async (source, legacyVoice) => await ttsService.GetSentenceAudioAsync((await source.ContentAsync()).SentenceText!, legacyVoice, rateLimitKey, ct),
            cacheable, notFoundError);
    }

    /// <summary>A legacy voice that never loaded the facts resolves the word itself, so playing it costs no fact queries.</summary>
    private SpeechSource WordSource(int wordId, int readingIndex, string notFoundError, CancellationToken ct)
    {
        var rateLimitKey = GetRateLimitKey();
        return new SpeechSource(SpeechClipKind.Word, () => LoadContentAsync(SpeechItem.ForWord(wordId, readingIndex), ct),
            (source, legacyVoice) => source.Loaded?.Facts?.Legacy is { } legacy
                ? ttsService.GetWordAudioAsync(legacy, legacyVoice, rateLimitKey, ct, IsTrustedInternal())
                : ttsService.GetWordAudioAsync(wordId, readingIndex, legacyVoice, rateLimitKey, ct, IsTrustedInternal()),
            cacheable: true, notFoundError);
    }

    /// <summary>The content is loaded once, so a fallback to a legacy voice speaks the same text the generated voice was asked for.</summary>
    private sealed class SpeechSource(
        SpeechClipKind kind,
        Func<Task<SpeechContent>> load,
        Func<SpeechSource, string, Task<byte[]>> legacyAudio,
        bool cacheable,
        string notFoundError)
    {
        public SpeechClipKind Kind => kind;
        public bool Cacheable => cacheable;
        public string NotFoundError => notFoundError;
        public SpeechContent? Loaded { get; private set; }

        public async Task<SpeechContent> ContentAsync() => Loaded ??= await load();

        public Task<byte[]> LegacyAudio(string legacyVoice) => legacyAudio(this, legacyVoice);
    }

    private sealed record SpeechContent(WordSpeechFacts? Facts, string? SentenceText)
    {
        public static SpeechContent Word(WordSpeechFacts facts) => new(facts, null);

        public static SpeechContent Sentence(string text) => new(null, text);

        public string ReportText => Facts == null ? SentenceText!
            : Facts.Reading.Length > 0 && Facts.Reading != Facts.Text ? $"{Facts.Text} ({Facts.Reading})" : Facts.Text;

        public SpeechJobRequest ToJob(string voice, UserVoiceReference? own) =>
            Facts != null ? WorkerSpeechService.ForWord(voice, Facts, own) : WorkerSpeechService.ForSentence(voice, SentenceText!, own);
    }

    private async Task<SpeechContent> LoadContentAsync(SpeechItem item, CancellationToken ct) => item switch
    {
        { Kind: SpeechClipKind.Word } => SpeechContent.Word(await ttsService.GetWordSpeechFactsAsync(item.WordId, item.ReadingIndex, ct)),
        { IsCustomSentence: true } => SpeechContent.Sentence(await ttsService.GetCustomSentenceTextAsync(item.CustomSentenceId, UserId!, ct)),
        _ => SpeechContent.Sentence(await ttsService.GetSentenceTextAsync(item.SentenceId, ct))
    };

    /// <summary>Null where an item was null or its word or sentence no longer exists. Custom sentences are read for the signed-in user only.</summary>
    private async Task<SpeechContent?[]> LoadContentsAsync(IReadOnlyList<SpeechItem?> items, CancellationToken ct)
    {
        var present = items.OfType<SpeechItem>().ToList();
        var wordTask = ttsService.GetWordSpeechFactsAsync(
            present.Where(i => i.Kind == SpeechClipKind.Word).Select(i => (i.WordId, i.ReadingIndex)).ToList(), ct);
        var sentenceTask = ttsService.GetSentenceTextsAsync(
            present.Where(i => i is { Kind: SpeechClipKind.Sentence, IsCustomSentence: false }).Select(i => i.SentenceId).ToList(), ct);
        var customIds = present.Where(i => i.IsCustomSentence).Select(i => i.CustomSentenceId).ToList();
        var customTask = customIds.Count == 0 || string.IsNullOrEmpty(UserId)
            ? Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string>())
            : ttsService.GetCustomSentenceTextsAsync(customIds, UserId, ct);
        await Task.WhenAll(wordTask, sentenceTask, customTask);
        var (wordFacts, sentenceTexts, customTexts) = (wordTask.Result, sentenceTask.Result, customTask.Result);

        return items.Select(item => item switch
        {
            null => null,
            { Kind: SpeechClipKind.Word } => wordFacts.TryGetValue((item.WordId, item.ReadingIndex), out var facts) ? SpeechContent.Word(facts) : null,
            { IsCustomSentence: true } => customTexts.TryGetValue(item.CustomSentenceId, out var text) ? SpeechContent.Sentence(text) : null,
            _ => sentenceTexts.TryGetValue(item.SentenceId, out var text) ? SpeechContent.Sentence(text) : null
        }).ToArray();
    }

    /// <summary>A sample answers 503 instead of falling back: a legacy voice would misrepresent the one being sampled.</summary>
    private async Task<IResult> ServeAsync(string voice, SpeechSource source, bool sample, CancellationToken ct)
    {
        try
        {
            var userId = UserId;
            var route = await ResolveVoiceAsync(voice, source.Kind, sample, key => userVoices.FindReferenceAsync(userId!, key, allowDraft: sample, ct), ct);
            switch (route.Kind)
            {
                case RouteKind.Rejected:
                    return route.Rejection!;
                case RouteKind.Legacy:
                    return Audio(await source.LegacyAudio(voice), source.Cacheable);
                case RouteKind.SwitchedOff:
                    return await FallbackAudioAsync(source, route.FallbackVoice);
            }

            var job = (await source.ContentAsync()).ToJob(voice, route.Own);
            var bypassCap = IsTrustedInternal() || (sample && route.Own == null);
            var audio = await workerSpeech.GetAsync(job, await GetRequesterAsync(ct), bypassCap, ct);
            if (audio != null) return Audio(audio, source.Cacheable);
            return sample ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) : await FallbackAudioAsync(source, route.FallbackVoice);
        }
        catch (TtsTextNotFoundException)
        {
            return Results.NotFound(new { error = source.NotFoundError });
        }
        catch (TtsGenerationLimitException ex)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(ex.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", "tts-generation"),
                                            new KeyValuePair<string, object?>("partition", UserId != null ? "user" : "ip"));
            return Results.StatusCode(429);
        }
        catch (HttpRequestException)
        {
            return Results.StatusCode(503);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (TaskCanceledException)
        {
            return Results.StatusCode(504);
        }
    }

    private enum RouteKind
    {
        Rejected,
        Legacy,
        SwitchedOff,
        Generated
    }

    private sealed record VoiceRoute(RouteKind Kind, IResult? Rejection = null, string FallbackVoice = TtsService.DefaultVoice, UserVoiceReference? Own = null)
    {
        public static readonly VoiceRoute Legacy = new(RouteKind.Legacy);

        public static VoiceRoute Reject(IResult result) => new(RouteKind.Rejected, result);
    }

    /// <summary>Playback and prewarm share these rules; only the owner hears a user voice, and only with Jiten+.</summary>
    private async Task<VoiceRoute> ResolveVoiceAsync(string voice, SpeechClipKind kind, bool sample, Func<int, Task<UserVoiceReference?>> findOwnVoice,
                                                     CancellationToken ct)
    {
        if (UserVoiceIds.TryParse(voice, out var key))
        {
            if (string.IsNullOrEmpty(UserId)) return VoiceRoute.Reject(Results.Unauthorized());

            var reference = await findOwnVoice(key);
            if (reference == null) return VoiceRoute.Reject(Results.NotFound(new { error = "Voice not found" }));
            if ((await GetRequesterAsync(ct)).Tier != RequesterTier.Plus) return VoiceRoute.Reject(Results.StatusCode(StatusCodes.Status403Forbidden));
            return new VoiceRoute(RouteKind.Generated, Own: reference);
        }

        var catalogVoice = await voiceCatalog.FindAsync(voice);
        if (catalogVoice == null || (sample && !catalogVoice.Enabled)) return VoiceRoute.Legacy;
        if (!catalogVoice.Enabled) return new VoiceRoute(RouteKind.SwitchedOff, FallbackVoice: catalogVoice.LegacyFallbackVoice);
        if (!catalogVoice.Supports(kind)) return VoiceRoute.Reject(Results.BadRequest(new { error = "Voice does not support this audio" }));
        if (!sample && catalogVoice.Tier == SpeechVoiceTier.Plus && (await GetRequesterAsync(ct)).Tier != RequesterTier.Plus)
            return VoiceRoute.Reject(Results.StatusCode(StatusCodes.Status403Forbidden));
        return new VoiceRoute(RouteKind.Generated, FallbackVoice: catalogVoice.LegacyFallbackVoice);
    }

    [HttpPost("prewarm")]
    public async Task<IResult> Prewarm([FromBody] TtsPrewarmRequest request, CancellationToken ct)
    {
        if (request.Items == null || request.Items.Count > workerSpeech.MaxPrewarmItems)
            return Results.BadRequest(new { error = $"At most {workerSpeech.MaxPrewarmItems} items" });

        var userId = UserId;
        var requester = await GetRequesterAsync(ct);
        var parsed = request.Items.Select(RequestedClip.Parse).ToList();
        var ownVoices = !string.IsNullOrEmpty(userId) && requester.Tier == RequesterTier.Plus
                        && parsed.Any(clip => clip != null && UserVoiceIds.TryParse(clip.Voice, out _))
            ? await userVoices.GetActiveReferencesAsync(userId, ct)
            : new Dictionary<string, UserVoiceReference>();

        var targets = new List<PrewarmTarget?>(parsed.Count);
        foreach (var clip in parsed)
        {
            if (clip == null || (clip.Item.IsCustomSentence && string.IsNullOrEmpty(userId)))
            {
                targets.Add(null);
                continue;
            }

            var route = await ResolveVoiceAsync(clip.Voice, clip.Item.Kind, sample: false,
                key => Task.FromResult(ownVoices.GetValueOrDefault(UserVoiceIds.Format(key))), ct);
            targets.Add(route.Kind == RouteKind.Generated ? new PrewarmTarget(clip, route.Own) : null);
        }

        var contents = await LoadContentsAsync(targets.Select(t => t?.Clip.Item).ToList(), ct);
        var jobs = targets.Select((target, index) => target == null ? null : contents[index]?.ToJob(target.Clip.Voice, target.Own)).ToList();

        var statuses = await workerSpeech.PrewarmAsync(jobs, requester, IsTrustedInternal(), ct);
        return Results.Ok(new
        {
            items = statuses.Select(s => new TtsPrewarmItemResult(s switch
            {
                PrewarmStatus.Cached => "cached",
                PrewarmStatus.Queued => "queued",
                _ => "skipped"
            }))
        });
    }

    /// <summary>Checks the session by hand because the controller allows anonymous callers; an API key is refused so only someone listening on the site can replace a shared clip.</summary>
    [HttpPost("report")]
    public async Task<IResult> ReportClip([FromBody] JsonElement body, [FromServices] SpeechClipReportService reports, CancellationToken ct)
    {
        var userId = UserId;
        if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();
        if (User.HasClaim("auth_scheme", "ApiKey")) return Results.StatusCode(StatusCodes.Status403Forbidden);

        var clip = RequestedClip.Parse(body);
        if (clip == null) return Results.BadRequest(new { error = "Unknown clip" });

        var route = await ResolveVoiceAsync(clip.Voice, clip.Item.Kind, sample: false,
            key => userVoices.FindReferenceAsync(userId, key, allowDraft: false, ct), ct);
        if (route.Kind == RouteKind.Rejected) return route.Rejection!;
        if (route.Kind != RouteKind.Generated) return Results.BadRequest(new { error = "This voice cannot be regenerated" });

        try
        {
            var content = await LoadContentAsync(clip.Item, ct);
            int? dailyClips = User.IsInRole(nameof(UserRole.Administrator)) ? null
                : (await GetRequesterAsync(ct)).Tier == RequesterTier.Plus ? SpeechClipReportService.PlusDailyClipLimit
                : SpeechClipReportService.DailyClipLimit;

            var outcome = await reports.ReportAsync(userId, content.ToJob(clip.Voice, route.Own), content.ReportText, dailyClips, ct);
            switch (outcome.Status)
            {
                case SpeechClipReportStatus.OverDailyLimit:
                    Response.Headers.RetryAfter = "3600";
                    RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", "speech-clip-report"),
                                                    new KeyValuePair<string, object?>("partition", "user"));
                    return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                case SpeechClipReportStatus.NoStoredClip:
                    return Results.Conflict(new { error = "No audio is stored for this voice yet" });
            }

            Response.Headers.CacheControl = "no-store";
            return outcome.Audio != null ? Results.File(outcome.Audio, "audio/ogg") : Results.Accepted();
        }
        catch (TtsTextNotFoundException)
        {
            return Results.NotFound(new { error = "Clip not found" });
        }
    }

    private sealed record PrewarmTarget(RequestedClip Clip, UserVoiceReference? Own);

    private sealed record SpeechItem(SpeechClipKind Kind, bool IsCustomSentence, int WordId, int ReadingIndex, long SentenceId, int CustomSentenceId)
    {
        public static SpeechItem ForWord(int wordId, int readingIndex) => new(SpeechClipKind.Word, false, wordId, readingIndex, 0, 0);

        public static SpeechItem ForSentence(long sentenceId) => new(SpeechClipKind.Sentence, false, 0, 0, sentenceId, 0);

        public static SpeechItem ForCustomSentence(int id) => new(SpeechClipKind.Sentence, true, 0, 0, 0, id);
    }

    private sealed record RequestedClip(string Voice, SpeechItem Item)
    {
        public static RequestedClip? Parse(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object) return null;
            if (!TryString(element, "kind", out var kind) || !TryString(element, "voice", out var voice)) return null;

            var item = kind switch
            {
                "word" when TryInt(element, "wordId", out var wordId) && TryInt(element, "readingIndex", out var readingIndex) && readingIndex >= 0
                    => SpeechItem.ForWord(wordId, readingIndex),
                "sentence" when element.TryGetProperty("sentenceId", out var sentence)
                                && sentence.ValueKind == JsonValueKind.Number && sentence.TryGetInt64(out var sentenceId)
                    => SpeechItem.ForSentence(sentenceId),
                "customSentence" when TryInt(element, "id", out var id)
                    => SpeechItem.ForCustomSentence(id),
                _ => null
            };
            return item == null ? null : new RequestedClip(voice, item);
        }

        private static bool TryString(JsonElement element, string name, out string value)
        {
            value = "";
            if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
            value = property.GetString()!;
            return value.Length > 0;
        }

        private static bool TryInt(JsonElement element, string name, out int value)
        {
            value = 0;
            return element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number
                   && property.TryGetInt32(out value);
        }
    }

    /// <summary>No-store so the browser never keeps the stand-in clip under the new voice's URL; the header lets the client say so.</summary>
    private async Task<IResult> FallbackAudioAsync(SpeechSource source, string legacyVoice)
    {
        var audio = await source.LegacyAudio(legacyVoice);
        Response.Headers.CacheControl = "no-store";
        Response.Headers[FallbackHeader] = "1";
        return Results.File(audio, "audio/ogg");
    }

    private async Task<WorkerRequester> GetRequesterAsync(CancellationToken ct)
    {
        if (_requester != null) return _requester;

        var userId = UserId;
        if (string.IsNullOrEmpty(userId)) return _requester = new WorkerRequester(ClientIp.Resolve(HttpContext), RequesterTier.Guest);

        var tier = await jitenPlusService.GetTierAsync(userId, ct);
        return _requester = new WorkerRequester(userId, tier >= JitenPlusTier.Trial ? RequesterTier.Plus : RequesterTier.User);
    }

    /// <summary>Private so UseResponseCaching never holds audio in API memory; one day because clips get regenerated in place at the same URL.</summary>
    private IResult Audio(byte[] audio, bool cacheable)
    {
        if (cacheable) Response.Headers.CacheControl = "private, max-age=86400";
        return Results.File(audio, "audio/ogg");
    }

    private string GetRateLimitKey() => UserId ?? ClientIp.Resolve(HttpContext);

    private bool IsTrustedInternal() => internalSsrKey.IsTrusted(HttpContext);
}

using Jiten.Api.Authorization;
using Jiten.Api.Helpers;
using Jiten.Api.Services;
using Jiten.Api.Services.Transcription;
using Jiten.Api.Telemetry;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Controllers;

/// <summary>Sending audio needs Jiten+; reading, downloading and deleting check ownership only, so transcripts stay after a subscription ends.</summary>
[ApiController]
[Route("api/transcriptions")]
[Produces("application/json")]
[Authorize]
public class TranscriptionController(
    TranscriptionService transcriptions,
    ICurrentUserService currentUser,
    IOptions<TranscriptionOptions> options) : ControllerBase
{
    private const string Feature = "transcription";

    private string UserId => currentUser.UserId!;

    [HttpPost]
    [EnableRateLimiting("fixed")]
    [JitenPlus(Feature = Feature)]
    public async Task<IActionResult> Start([FromBody] TranscriptionStartRequest request, CancellationToken ct) =>
        Answer(await transcriptions.StartAsync(UserId, request, ct));

    [HttpPost("file")]
    [DisableRequestSizeLimit]
    [EnableRateLimiting("fixed")]
    [JitenPlus(Feature = Feature)]
    public async Task<IActionResult> UploadFile([FromQuery] string? source, [FromQuery] string? externalId, [FromQuery] string? title,
                                                [FromQuery] string? channel, [FromQuery] double durationSeconds,
                                                [FromQuery] string? language, [FromQuery] List<string>? terms, CancellationToken ct)
    {
        var request = new TranscriptionStartRequest(source, externalId, durationSeconds, null, Request.ContentLength ?? 0, language, title, channel,
                                                    terms);
        return Answer(await transcriptions.UploadFileAsync(UserId, request, Request.Body, ct));
    }

    /// <summary>The body is capped by the configured part size rather than the server's request limit, so a part of exactly that size is taken.</summary>
    [HttpPut("{id:guid}/parts/{number:int}")]
    [DisableRequestSizeLimit]
    [EnableRateLimiting(TranscriptionRateLimits.Part)]
    [JitenPlus(Feature = Feature)]
    public async Task<IActionResult> UploadPart(Guid id, int number, [FromQuery] long offset, CancellationToken ct)
    {
        var body = await ReadBodyAsync(options.Value.MaxPartBytes, ct);
        if (body == null) return Refuse(new TranscriptionRefusal(TranscriptionError.Invalid, "part-too-large", "The part is too large."));

        return Answer(await transcriptions.UploadPartAsync(UserId, id, number, offset, body, ct));
    }

    [HttpPost("{id:guid}/segments")]
    [DisableRequestSizeLimit]
    [EnableRateLimiting(TranscriptionRateLimits.Segment)]
    [JitenPlus(Feature = Feature)]
    public async Task<IActionResult> UploadSegment(Guid id, [FromQuery] int seq, [FromQuery] string? stream, [FromQuery] double timestampOffset,
                                                   [FromQuery] int init, CancellationToken ct)
    {
        var body = await ReadBodyAsync(options.Value.MaxSegmentBytes, ct);
        if (body == null) return Refuse(new TranscriptionRefusal(TranscriptionError.Invalid, "segment-too-large", "The upload is too large."));

        return Answer(await transcriptions.UploadSegmentAsync(UserId, id, seq, stream, timestampOffset, init, body, ct));
    }

    [HttpPost("{id:guid}/finish")]
    [EnableRateLimiting("fixed")]
    public async Task<IActionResult> Finish(Guid id, [FromBody] TranscriptionFinishRequest? request, CancellationToken ct) =>
        Answer(await transcriptions.FinishAsync(UserId, id, request?.TotalBytes, ct));

    [HttpGet("{id:guid}/lines")]
    [EnableRateLimiting(TranscriptionRateLimits.Poll)]
    public async Task<IActionResult> Lines(Guid id, [FromQuery] int since, CancellationToken ct)
    {
        var response = await transcriptions.PollAsync(UserId, id, since, ct);
        return response == null ? NotFound() : Ok(response);
    }

    [HttpGet]
    [EnableRateLimiting("fixed")]
    public async Task<IActionResult> List([FromQuery] int offset, CancellationToken ct) =>
        Ok(await transcriptions.ListAsync(UserId, offset, ct));

    [HttpGet("status")]
    [EnableRateLimiting(TranscriptionRateLimits.Poll)]
    public async Task<IActionResult> Status([FromQuery] string? ids, CancellationToken ct) =>
        Answer(await transcriptions.StatusAsync(UserId, ids, ct));

    [HttpGet("lookup")]
    [EnableRateLimiting("fixed")]
    public async Task<IActionResult> Lookup([FromQuery] string? source, [FromQuery] string? externalId, CancellationToken ct) =>
        Answer(await transcriptions.LookupAsync(UserId, source, externalId, ct));

    [HttpGet("{id:guid}")]
    [EnableRateLimiting(TranscriptionRateLimits.Poll)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var transcription = await transcriptions.GetAsync(UserId, id, ct);
        return transcription == null ? NotFound() : Ok(transcription);
    }

    [HttpGet("{id:guid}/download")]
    [EnableRateLimiting("fixed")]
    public async Task<IActionResult> Download(Guid id, [FromQuery] string? format, CancellationToken ct)
    {
        var file = await transcriptions.DownloadAsync(UserId, id, format, ct);
        return file == null ? NotFound() : File(file.Content, file.ContentType, file.FileName);
    }

    [HttpDelete("{id:guid}")]
    [EnableRateLimiting("fixed")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await transcriptions.DeleteAsync(UserId, id, ct) ? NoContent() : NotFound();

    private async Task<byte[]?> ReadBodyAsync(int max, CancellationToken ct)
    {
        if (Request.ContentLength > max) return null;
        var body = await Request.ReadBodyUpToAsync(max, ct);
        return body.Length > max ? null : body;
    }

    private IActionResult Answer<T>(TranscriptionOutcome<T> outcome) => outcome.Refusal != null ? Refuse(outcome.Refusal) : Ok(outcome.Value);

    private IActionResult Answer(TranscriptionRefusal? refusal) => refusal != null ? Refuse(refusal) : NoContent();

    private IActionResult Refuse(TranscriptionRefusal refusal)
    {
        if (refusal.RetryAfterSeconds is { } seconds) Response.Headers.RetryAfter = seconds.ToString();
        if (refusal.Error == TranscriptionError.LimitReached)
        {
            RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", $"transcription-{refusal.Code}"),
                                            new KeyValuePair<string, object?>("partition", "user"));
        }
        var body = new { error = refusal.Code, message = refusal.Message, retryAfterSeconds = refusal.RetryAfterSeconds };
        return refusal.Error switch
        {
            TranscriptionError.NotFound => NotFound(body),
            TranscriptionError.Conflict => Conflict(body),
            TranscriptionError.LimitReached => StatusCode(StatusCodes.Status429TooManyRequests, body),
            _ => BadRequest(body)
        };
    }
}

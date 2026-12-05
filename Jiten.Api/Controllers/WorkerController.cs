using System.Text.Json;
using Jiten.Api.Dtos;
using Jiten.Api.Services;
using Jiten.Api.Services.UserVoices;
using Jiten.Api.Services.Worker;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Jiten.Api.Controllers;

[ApiController]
[Route("api/worker")]
[AllowAnonymous]
[DisableRateLimiting]
[ApiExplorerSettings(IgnoreApi = true)]
[ServiceFilter(typeof(WorkerTokenFilter))]
public class WorkerController(
    WorkerSpeechService speech,
    UserVoiceService userVoices,
    IWorkerJobQueue queue,
    IOptions<WorkerOptions> options,
    ILogger<WorkerController> logger) : ControllerBase
{
    private const int MaxAdvertisedVoices = 64;
    private const int MaxFailReasonLength = 500;

    private string WorkerId => (string)HttpContext.Items[WorkerTokenFilter.WorkerIdItem]!;

    [HttpPost("lease")]
    public async Task<IActionResult> Lease([FromBody] WorkerLeaseRequest request, CancellationToken ct)
    {
        var capabilities = request.Capabilities ?? [];
        var voices = (request.Voices ?? []).Where(SpeechVoiceIds.IsValid).Distinct().Take(MaxAdvertisedVoices).ToList();

        var jobs = await speech.HoldLeaseAsync(WorkerId, capabilities, voices, request.Max, request.WaitSeconds, ct);
        return Ok(new
        {
            jobs = jobs.Select(j => new
            {
                id = j.Id,
                kind = j.Kind,
                payload = JsonSerializer.Deserialize<JsonElement>(j.PayloadJson),
                leaseSeconds = j.LeaseSeconds
            })
        });
    }

    [HttpPost("jobs/{id}/result")]
    public async Task<IActionResult> Result(string id)
    {
        var body = await ReadBodyAsync(options.Value.MaxResultBytes);
        var (acceptance, error) = await speech.AcceptResultAsync(id, WorkerId, body, Request.Headers["X-Recipe-Version"].FirstOrDefault());
        return acceptance switch
        {
            ResultAcceptance.Accepted => NoContent(),
            ResultAcceptance.NotLeased => Conflict(),
            _ => UnprocessableEntity(new { error })
        };
    }

    [HttpPost("jobs/{id}/fail")]
    public async Task<IActionResult> Fail(string id, [FromBody] WorkerFailRequest request)
    {
        if (!await queue.FailAsync(id, WorkerId, request.Retryable)) return Conflict();

        var reason = request.Reason is { Length: > MaxFailReasonLength } ? request.Reason[..MaxFailReasonLength] : request.Reason;
        logger.LogWarning("Worker {WorkerId} failed job {JobId} (retryable={Retryable}): {Reason}", WorkerId, id, request.Retryable, reason);
        return NoContent();
    }

    [HttpPost("jobs/{id}/extend")]
    public async Task<IActionResult> Extend(string id, [FromBody] WorkerExtendRequest request)
    {
        var seconds = Math.Clamp(request.LeaseSeconds, 1, options.Value.MaxLeaseExtensionSeconds);
        return await queue.ExtendAsync(id, WorkerId, seconds) ? NoContent() : Conflict();
    }

    /// <summary>Never reads the whole body before checking its size.</summary>
    private async Task<byte[]> ReadBodyAsync(int max)
    {
        var buffer = new byte[Math.Min(Request.ContentLength ?? max + 1L, max + 1L)];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await Request.Body.ReadAsync(buffer.AsMemory(total))) > 0) total += read;
        return total == buffer.Length ? buffer : buffer[..total];
    }

    /// <summary>The worker holds no storage credential, so the recordings a user voice is cloned from reach it through here, for a job it holds.</summary>
    [HttpGet("user-voices/{key:int}/clips/{index:int}")]
    public async Task<IActionResult> GetUserVoiceClip(int key, int index, [FromQuery] string? job, CancellationToken ct)
    {
        if (job == null || !job.StartsWith($"{UserVoiceIds.Format(key)}.", StringComparison.Ordinal) || !await queue.IsLeasedToAsync(job, WorkerId))
            return NotFound();

        var clip = await userVoices.ReadReferenceClipAsync(key, index, ct);
        return clip == null ? NotFound() : File(clip, "audio/wav");
    }
}

/// <summary>Runs before model binding so an unauthenticated caller gets 401 whatever it sent.</summary>
public sealed class WorkerTokenFilter(WorkerTokenAuthenticator authenticator) : IAuthorizationFilter
{
    public const string WorkerIdItem = "WorkerId";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var workerId = authenticator.Authenticate(context.HttpContext.Request.Headers.Authorization.FirstOrDefault());
        if (workerId == null)
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        context.HttpContext.Items[WorkerIdItem] = workerId;
    }
}

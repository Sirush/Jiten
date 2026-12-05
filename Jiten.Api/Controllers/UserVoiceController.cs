using Jiten.Api.Authorization;
using Jiten.Api.Dtos;
using Jiten.Api.Services;
using Jiten.Api.Services.UserVoices;
using Jiten.Core.Data.User;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

[ApiController]
[Route("api/user/voices")]
[Authorize]
[EnableRateLimiting("fixed")]
public class UserVoiceController(
    UserVoiceService voices,
    ICurrentUserService currentUserService) : ControllerBase
{
    private const string Feature = "own-voice";

    [HttpGet]
    [SwaggerOperation(Summary = "List the account's own voices")]
    public async Task<ActionResult<UserVoiceListDto>> List(CancellationToken ct)
    {
        var userId = currentUserService.UserId!;
        return Ok(new UserVoiceListDto(await voices.ListAsync(userId, ct), UserVoice.MaxPerUser));
    }

    /// <summary>Recordings arrive already converted by the browser to 16-bit mono WAV at 48 kHz.</summary>
    [HttpPost]
    [JitenPlus(Feature = Feature)]
    [EnableRateLimiting("card-media-upload")]
    [RequestSizeLimit(UserVoiceService.MaxUploadBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = UserVoiceService.MaxUploadBytes)]
    [SwaggerOperation(Summary = "Upload recordings as a draft voice")]
    public async Task<IActionResult> Create([FromForm] string? name, [FromForm] bool consent, [FromForm] List<IFormFile>? clips, CancellationToken ct)
    {
        if (!consent) return BadRequest(new { error = "Confirm that the voice is yours or yours to use" });
        if (clips == null || clips.Count == 0) return BadRequest(new { error = "No recordings were sent" });
        if (clips.Count > UserVoiceService.MaxClips) return BadRequest(new { error = $"Send at most {UserVoiceService.MaxClips} recordings" });

        var data = new List<byte[]>(clips.Count);
        foreach (var clip in clips)
        {
            var bytes = new byte[clip.Length];
            await using var stream = clip.OpenReadStream();
            await stream.ReadExactlyAsync(bytes, ct);
            data.Add(bytes);
        }

        return ToResult(await voices.CreateDraftAsync(currentUserService.UserId!, name, data, ct), created: true);
    }

    [HttpPost("{id}/activate")]
    [JitenPlus(Feature = Feature)]
    [SwaggerOperation(Summary = "Keep a draft voice")]
    public async Task<IActionResult> Activate(string id, CancellationToken ct)
    {
        if (!UserVoiceIds.TryParse(id, out var key)) return NotFound();
        return ToResult(await voices.ActivateAsync(currentUserService.UserId!, key, ct));
    }

    [HttpPut("{id}")]
    [JitenPlus(Feature = Feature)]
    [SwaggerOperation(Summary = "Rename a voice")]
    public async Task<IActionResult> Rename(string id, [FromBody] UserVoiceRenameRequest request, CancellationToken ct)
    {
        if (!UserVoiceIds.TryParse(id, out var key)) return NotFound();
        return ToResult(await voices.RenameAsync(currentUserService.UserId!, key, request.Name, ct));
    }

    /// <summary>Open to a lapsed account, like deletion: what was uploaded stays the owner's to take away.</summary>
    [HttpGet("{id}/recording")]
    [EnableRateLimiting("download")]
    [SwaggerOperation(Summary = "Download the recordings a voice was made from")]
    public async Task<IActionResult> DownloadRecording(string id, CancellationToken ct)
    {
        if (!UserVoiceIds.TryParse(id, out var key)) return NotFound();
        var recording = await voices.ReadRecordingAsync(currentUserService.UserId!, key, ct);
        return recording == null ? NotFound() : File(recording, "audio/wav", $"voice-{key}.wav");
    }

    /// <summary>Open to a lapsed account: besides downloading, deleting is all it can still do with its voices.</summary>
    [HttpDelete("{id}")]
    [SwaggerOperation(Summary = "Delete a voice, its recordings and every clip made with it")]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        if (!UserVoiceIds.TryParse(id, out var key)) return NotFound();
        return await voices.DeleteAsync(currentUserService.UserId!, key, ct) ? NoContent() : NotFound();
    }

    private IActionResult ToResult(UserVoiceResult result, bool created = false) => result.Error switch
    {
        UserVoiceError.None => created ? StatusCode(StatusCodes.Status201Created, UserVoiceDto.From(result.Voice!)) : Ok(UserVoiceDto.From(result.Voice!)),
        UserVoiceError.NotFound => NotFound(),
        UserVoiceError.LimitReached => Conflict(new { error = result.Message }),
        _ => BadRequest(new { error = result.Message })
    };
}

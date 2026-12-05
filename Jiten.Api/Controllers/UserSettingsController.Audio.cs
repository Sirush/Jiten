using Jiten.Api.Dtos;
using Jiten.Api.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Swashbuckle.AspNetCore.Annotations;

namespace Jiten.Api.Controllers;

public partial class UserSettingsController
{
    [HttpGet("audio")]
    [SwaggerOperation(Summary = "Get the account's text-to-speech voices")]
    public async Task<ActionResult<AudioSettingsDto>> GetAudioSettings()
    {
        var userId = currentUserService.UserId!;

        var stored = await context.UserSettings
                                  .AsNoTracking()
                                  .Where(us => us.UserId == userId)
                                  .Select(us => us.AudioJson)
                                  .FirstOrDefaultAsync();

        return Ok(AudioSettingsSanitizer.Deserialize(stored));
    }

    [HttpPut("audio")]
    [SwaggerOperation(Summary = "Replace the account's text-to-speech voices")]
    public async Task<ActionResult<AudioSettingsDto>> UpdateAudioSettings([FromBody] AudioSettingsDto request)
    {
        if (!AudioSettingsSanitizer.IsLegacyVoice(request.TtsVoice))
            return BadRequest(new { error = "Unknown voice" });
        if (!AudioSettingsSanitizer.IsVoiceSet(request.TtsWordVoices) || !AudioSettingsSanitizer.IsVoiceSet(request.TtsSentenceVoices))
            return BadRequest(new { error = "Invalid voice list" });

        var userId = currentUserService.UserId!;

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            var settings = await LoadSettingsForUpdate(userId);

            var saved = new AudioSettingsDto
            {
                TtsVoice = request.TtsVoice,
                TtsWordVoices = request.TtsWordVoices,
                TtsSentenceVoices = request.TtsSentenceVoices,
                UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };

            settings.AudioJson = AudioSettingsSanitizer.Serialize(saved);
            await context.SaveChangesAsync();
            await transaction.CommitAsync();

            return Ok(saved);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error saving audio settings for user {UserId}", userId);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }
}

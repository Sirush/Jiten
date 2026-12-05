using Jiten.Api.Dtos;
using Jiten.Api.Services;
using Jiten.Api.Services.UserVoices;
using Jiten.Api.Services.Worker;
using Jiten.Core.Data.Speech;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Jiten.Api.Controllers;

public partial class AdminController
{
    [HttpGet("speech-voices")]
    public async Task<IResult> GetSpeechVoices()
    {
        return Results.Ok(await SpeechVoiceCatalog.Project(dbContext.SpeechVoices.AsNoTracking()).ToListAsync());
    }

    [HttpPost("speech-voices")]
    public async Task<IResult> CreateSpeechVoice([FromBody] CreateSpeechVoiceRequest request, [FromServices] SpeechVoiceCatalog catalog)
    {
        if (TtsService.LegacyVoiceKeys.Contains(request.Id))
            return Results.BadRequest(new { error = "Id is taken by a legacy voice" });
        if (request.Id == UserVoiceIds.QueueVoice || UserVoiceIds.TryParse(request.Id, out _))
            return Results.BadRequest(new { error = "Id is reserved for user voices" });
        if (ValidateSpeechVoice(request) is { } invalid) return invalid;
        if (await dbContext.SpeechVoices.AnyAsync(v => v.Id == request.Id))
            return Results.Conflict(new { error = "Voice already exists" });

        var voice = new SpeechVoice { Id = request.Id };
        ApplySpeechVoice(voice, request);
        dbContext.SpeechVoices.Add(voice);
        await dbContext.SaveChangesAsync();
        catalog.Invalidate();

        logger.LogInformation("Admin created speech voice {VoiceId}", voice.Id);
        return Results.Ok(SpeechVoiceCatalog.From(voice));
    }

    [HttpPut("speech-voices/{id}")]
    public async Task<IResult> UpdateSpeechVoice(string id, [FromBody] SaveSpeechVoiceRequest request, [FromServices] SpeechVoiceCatalog catalog)
    {
        if (ValidateSpeechVoice(request) is { } invalid) return invalid;

        var voice = await dbContext.SpeechVoices.FirstOrDefaultAsync(v => v.Id == id);
        if (voice == null) return Results.NotFound();

        ApplySpeechVoice(voice, request);
        await dbContext.SaveChangesAsync();
        catalog.Invalidate();

        logger.LogInformation("Admin updated speech voice {VoiceId}", voice.Id);
        return Results.Ok(SpeechVoiceCatalog.From(voice));
    }

    private static IResult? ValidateSpeechVoice(SaveSpeechVoiceRequest request)
    {
        if (!TtsService.LegacyVoiceKeys.Contains(request.LegacyFallbackVoice))
            return Results.BadRequest(new { error = "Unknown legacy fallback voice" });
        if (!Enum.IsDefined(request.Tier))
            return Results.BadRequest(new { error = "Unknown tier" });
        if (request.Gender is not { } gender || !Enum.IsDefined(gender))
            return Results.BadRequest(new { error = "Unknown gender" });
        return null;
    }

    private static void ApplySpeechVoice(SpeechVoice voice, SaveSpeechVoiceRequest request)
    {
        voice.Label = request.Label.Trim();
        voice.SupportsWords = request.SupportsWords;
        voice.SupportsSentences = request.SupportsSentences;
        voice.Tier = request.Tier;
        voice.Gender = request.Gender!.Value;
        voice.LegacyFallbackVoice = request.LegacyFallbackVoice;
        voice.Enabled = request.Enabled;
        voice.SortOrder = request.SortOrder;
    }

    [HttpGet("user-voices/{number:int}")]
    public async Task<IResult> GetUserVoice(int number, [FromServices] UserVoiceService userVoices, CancellationToken ct)
    {
        var voice = await userVoices.FindByNumberAsync(number, ct);
        return voice == null
            ? Results.NotFound()
            : Results.Ok(new
            {
                number = voice.Number, voice.UserId, voice.Name, status = voice.Number != null ? "Active" : "Draft", voice.ConsentedAt, voice.CreatedAt,
                voice.KeptAt, voice.DeletedAt
            });
    }

    [HttpDelete("user-voices/{number:int}")]
    public async Task<IResult> TakeDownUserVoice(int number, [FromServices] UserVoiceService userVoices, CancellationToken ct)
    {
        var voice = await userVoices.FindByNumberAsync(number, ct);
        return voice != null && await userVoices.DeleteAsync(null, voice.UserVoiceId, ct) ? Results.NoContent() : Results.NotFound();
    }
}

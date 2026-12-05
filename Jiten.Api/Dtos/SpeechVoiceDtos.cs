using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Jiten.Api.Services;
using Jiten.Core.Data.Speech;

namespace Jiten.Api.Dtos;

public sealed record SpeechVoiceDto(string Id, string Label, string Gender, bool SupportsWords, bool SupportsSentences, bool RequiresPlus);

public class SaveSpeechVoiceRequest
{
    [Required, StringLength(100, MinimumLength = 1)]
    public string Label { get; set; } = "";

    public bool SupportsWords { get; set; }
    public bool SupportsSentences { get; set; }
    public SpeechVoiceTier Tier { get; set; }

    [Required]
    public SpeechVoiceGender? Gender { get; set; }

    [Required]
    public string LegacyFallbackVoice { get; set; } = "";

    public bool Enabled { get; set; }
    public int SortOrder { get; set; }
}

public sealed class CreateSpeechVoiceRequest : SaveSpeechVoiceRequest
{
    [Required, RegularExpression(SpeechVoiceIds.Pattern)]
    public string Id { get; set; } = "";
}

public sealed record TtsPrewarmRequest(List<JsonElement>? Items);

public sealed record TtsPrewarmItemResult(string Status);

public sealed record WorkerLeaseRequest(List<string>? Capabilities, List<string>? Voices, int Max = 1, int WaitSeconds = 20);

public sealed record WorkerFailRequest(bool Retryable, string? Reason);

public sealed record WorkerExtendRequest(int LeaseSeconds);

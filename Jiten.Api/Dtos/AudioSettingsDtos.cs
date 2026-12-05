namespace Jiten.Api.Dtos;

public class AudioSettingsDto
{
    /// <summary>The single-voice setting the two voice sets replaced; read only while a set is null.</summary>
    public string? TtsVoice { get; set; }

    public List<string>? TtsWordVoices { get; set; }
    public List<string>? TtsSentenceVoices { get; set; }

    /// <summary>Unix milliseconds, set by the server on every write; 0 when the account has never saved audio settings.</summary>
    public long UpdatedAt { get; set; }
}

namespace Jiten.Core.Data.Speech;

public enum SpeechVoiceTier : short
{
    Free = 0,
    Plus = 1
}

public enum SpeechVoiceGender : short
{
    Female = 0,
    Male = 1
}

public class SpeechVoice
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public bool SupportsWords { get; set; }
    public bool SupportsSentences { get; set; }
    public SpeechVoiceTier Tier { get; set; }
    public SpeechVoiceGender Gender { get; set; }
    public string LegacyFallbackVoice { get; set; } = "";
    public bool Enabled { get; set; }
    public int SortOrder { get; set; }
}

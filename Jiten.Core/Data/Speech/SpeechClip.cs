namespace Jiten.Core.Data.Speech;

public enum SpeechClipKind : short
{
    Word = 0,
    Sentence = 1
}

public class SpeechClip
{
    public string VoiceId { get; set; } = "";
    public SpeechClipKind Kind { get; set; }
    public string Hash { get; set; } = "";
    public string RecipeVersion { get; set; } = "";
    public string WorkerId { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public int ByteSize { get; set; }
}

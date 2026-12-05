namespace Jiten.Core.Data.Speech;

public class SpeechClipReport
{
    public int Id { get; set; }
    public string VoiceId { get; set; } = "";
    public SpeechClipKind Kind { get; set; }
    public string Hash { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Text { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public int Take { get; set; }
    public string BeforePath { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
}

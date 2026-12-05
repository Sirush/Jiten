using Jiten.Core.Data.Speech;

namespace Jiten.Parser.Tests.Integration.Infrastructure;

public static class TestSpeechVoices
{
    /// <summary>Ids starting with m are male; the sort order defaults to the id's length.</summary>
    public static SpeechVoice Create(string id, SpeechVoiceTier tier = SpeechVoiceTier.Free, bool enabled = true, bool words = true, int? sortOrder = null) =>
        new()
        {
            Id = id, Label = id.ToUpperInvariant(), Gender = id.StartsWith('m') ? SpeechVoiceGender.Male : SpeechVoiceGender.Female,
            SupportsWords = words, SupportsSentences = true, Tier = tier, LegacyFallbackVoice = "female", Enabled = enabled,
            SortOrder = sortOrder ?? id.Length
        };
}

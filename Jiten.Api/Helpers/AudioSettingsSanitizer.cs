using System.Text.Json;
using Jiten.Api.Dtos;
using Jiten.Api.Services;

namespace Jiten.Api.Helpers;

/// <summary>Mirrors isLegacyTtsVoice and isTtsVoiceList in Jiten.Web/app/utils/ttsVoices.ts.</summary>
public static class AudioSettingsSanitizer
{
    public const int MaxTtsVoices = 30;
    private const string SystemTtsVoice = "system";

    private static readonly HashSet<string> LegacyVoices = new(TtsService.LegacyVoiceKeys.Append(SystemTtsVoice).Append("random"), StringComparer.Ordinal);

    public static bool IsLegacyVoice(string? voice) => voice == null || LegacyVoices.Contains(voice);

    /// <summary>Null means no set was chosen yet; browser speech never shares a set with other voices.</summary>
    public static bool IsVoiceSet(List<string>? voices)
    {
        if (voices == null) return true;
        if (voices.Count is < 1 or > MaxTtsVoices) return false;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in voices)
        {
            if (!SpeechVoiceIds.IsValid(id) || !seen.Add(id)) return false;
            if (id == SystemTtsVoice && voices.Count > 1) return false;
        }

        return true;
    }

    /// <summary>A document that no longer validates degrades to "never saved" rather than failing the read.</summary>
    public static AudioSettingsDto Deserialize(string? json)
    {
        if (string.IsNullOrEmpty(json) || json == "{}") return new AudioSettingsDto();
        try
        {
            var stored = JsonSerializer.Deserialize<AudioSettingsDto>(json);
            if (stored == null || !IsLegacyVoice(stored.TtsVoice) || !IsVoiceSet(stored.TtsWordVoices) || !IsVoiceSet(stored.TtsSentenceVoices))
                return new AudioSettingsDto();
            return stored;
        }
        catch (JsonException)
        {
            return new AudioSettingsDto();
        }
    }

    public static string Serialize(AudioSettingsDto settings) => JsonSerializer.Serialize(settings);
}

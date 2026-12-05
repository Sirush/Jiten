import { DEFAULT_LEGACY_TTS_VOICE, isLegacyTtsVoice, isTtsVoiceList } from '~/utils/ttsVoices';

export interface AudioSettings {
  /** The single-voice setting the two voice sets replaced; read only while a set is null. */
  ttsVoice: string;
  /** Headword voice ids picked from at random per clip; ['system'] is browser speech, null follows ttsVoice on the free voices of the day. */
  ttsWordVoices: string[] | null;
  ttsSentenceVoices: string[] | null;
}

export const DEFAULT_AUDIO_SETTINGS: AudioSettings = {
  ttsVoice: DEFAULT_LEGACY_TTS_VOICE,
  ttsWordVoices: null,
  ttsSentenceVoices: null,
};

/** Mirrors AudioSettingsSanitizer on the API; anything it would reject falls back to the default. */
export function sanitiseAudioSettings(raw: unknown): AudioSettings {
  const source = (typeof raw === 'object' && raw !== null ? raw : {}) as Record<string, unknown>;
  return {
    ttsVoice: isLegacyTtsVoice(source.ttsVoice) ? source.ttsVoice : DEFAULT_LEGACY_TTS_VOICE,
    ttsWordVoices: isTtsVoiceList(source.ttsWordVoices) ? [...source.ttsWordVoices] : null,
    ttsSentenceVoices: isTtsVoiceList(source.ttsSentenceVoices) ? [...source.ttsSentenceVoices] : null,
  };
}

export function audioSettingsEqual(a: AudioSettings, b: AudioSettings): boolean {
  return JSON.stringify([a.ttsVoice, a.ttsWordVoices, a.ttsSentenceVoices]) === JSON.stringify([b.ttsVoice, b.ttsWordVoices, b.ttsSentenceVoices]);
}

import { describe, expect, it } from 'vitest';
import { DEFAULT_AUDIO_SETTINGS, audioSettingsEqual, sanitiseAudioSettings } from '~/utils/audioSettings';
import { DISPLAY_VALUE_KEYS, sanitiseDisplayValues } from '~/utils/displayProfile';

describe('sanitiseAudioSettings', () => {
  it('keeps a well-formed document', () => {
    const settings = { ttsVoice: 'male', ttsWordVoices: ['f08', 'm08'], ttsSentenceVoices: ['system'] };
    expect(sanitiseAudioSettings(settings)).toEqual(settings);
  });

  it('falls back to the defaults for anything malformed', () => {
    expect(sanitiseAudioSettings(null)).toEqual(DEFAULT_AUDIO_SETTINGS);
    expect(sanitiseAudioSettings({ ttsVoice: 'robot', ttsWordVoices: [], ttsSentenceVoices: ['system', 'f08'] })).toEqual(DEFAULT_AUDIO_SETTINGS);
  });

  it('reads the never-saved server document as the defaults', () => {
    expect(sanitiseAudioSettings({ ttsVoice: null, ttsWordVoices: null, ttsSentenceVoices: null, updatedAt: 0 })).toEqual(DEFAULT_AUDIO_SETTINGS);
  });

  it('never converts on read, so an unconverted setting stays unconverted', () => {
    expect(sanitiseAudioSettings({ ttsVoice: 'random' })).toEqual({ ttsVoice: 'random', ttsWordVoices: null, ttsSentenceVoices: null });
  });

  it('copies the voice sets', () => {
    const words = ['f08'];
    expect(sanitiseAudioSettings({ ttsWordVoices: words }).ttsWordVoices).not.toBe(words);
  });
});

describe('audioSettingsEqual', () => {
  it('compares voices and their order', () => {
    const a = { ttsVoice: 'female', ttsWordVoices: ['f08', 'f06'], ttsSentenceVoices: null };
    expect(audioSettingsEqual(a, { ...a, ttsWordVoices: ['f08', 'f06'] })).toBe(true);
    expect(audioSettingsEqual(a, { ...a, ttsWordVoices: ['f06', 'f08'] })).toBe(false);
    expect(audioSettingsEqual(a, { ...a, ttsSentenceVoices: ['f08'] })).toBe(false);
  });
});

describe('display profiles', () => {
  it('no longer carry voices', () => {
    expect(DISPLAY_VALUE_KEYS.filter((key) => key.startsWith('tts'))).toEqual([]);
    expect(sanitiseDisplayValues({ ttsVoice: 'male', ttsWordVoices: ['f08'], ttsSentenceVoices: ['system'], japaneseFont: 'serif' })).toEqual({
      japaneseFont: 'serif',
    });
  });
});

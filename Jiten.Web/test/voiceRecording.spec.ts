import { describe, expect, it } from 'vitest';
import {
  VOICE_MAX_CLIPS,
  VOICE_MAX_TOTAL_SECONDS,
  VOICE_SAMPLE_RATE,
  VOICE_PROMPTS,
  analyseVoiceClip,
  analyseVoiceRecording,
  decaySeconds,
  encodeWav,
  joinTakes,
  reduceNoise,
  speechBounds,
  splitIntoClips,
  uploadWindow,
  VOICE_UPLOAD_WINDOW_SECONDS,
  voiceClipWarnings,
  waveformPeaks,
} from '~/utils/voiceRecording';
import { isOwnTtsVoiceId, ownTtsVoice, ttsSampleClips, ttsVoicesByGender } from '~/utils/ttsVoices';

const RATE = VOICE_SAMPLE_RATE;

function tone(seconds: number, frequency: number, amplitude: number): Float32Array {
  const samples = new Float32Array(Math.round(seconds * RATE));
  for (let i = 0; i < samples.length; i++) samples[i] = amplitude * Math.sin((2 * Math.PI * frequency * i) / RATE);
  return samples;
}

function join(...parts: Float32Array[]): Float32Array {
  const out = new Float32Array(parts.reduce((sum, part) => sum + part.length, 0));
  let offset = 0;
  for (const part of parts) {
    out.set(part, offset);
    offset += part.length;
  }
  return out;
}

const silence = (seconds: number) => new Float32Array(Math.round(seconds * RATE));

function speechOnly(samples: Float32Array): Float32Array {
  const [start, end] = speechBounds(samples);
  return samples.slice(start, end);
}

const totalSeconds = (clips: readonly Float32Array[]) => clips.reduce((sum, clip) => sum + clip.length, 0) / RATE;

function speechLike(seconds: number, amplitude = 0.3): Float32Array {
  const low = tone(seconds, 220, amplitude);
  const high = tone(seconds, 10000, amplitude * 0.1);
  const out = new Float32Array(low.length);
  for (let i = 0; i < out.length; i++) {
    const speaking = Math.floor(i / (RATE * 0.5)) % 4 !== 3;
    out[i] = speaking ? low[i]! + high[i]! : 0.0002 * Math.sin(i);
  }
  return out;
}

describe('encodeWav', () => {
  it('writes a 16-bit mono header the API accepts', () => {
    const wav = encodeWav(new Float32Array([0, 1, -1, 0.5]));
    const view = new DataView(wav.buffer);
    expect(String.fromCharCode(...wav.slice(0, 4))).toBe('RIFF');
    expect(String.fromCharCode(...wav.slice(8, 12))).toBe('WAVE');
    expect(view.getUint16(20, true)).toBe(1);
    expect(view.getUint16(22, true)).toBe(1);
    expect(view.getUint32(24, true)).toBe(48000);
    expect(view.getUint16(34, true)).toBe(16);
    expect(view.getUint32(40, true)).toBe(8);
    expect([view.getInt16(44, true), view.getInt16(46, true), view.getInt16(48, true)]).toEqual([0, 32767, -32768]);
  });

  it('clamps samples outside the range', () => {
    const view = new DataView(encodeWav(new Float32Array([2, -2])).buffer);
    expect([view.getInt16(44, true), view.getInt16(46, true)]).toEqual([32767, -32768]);
  });
});

describe('recording checks', () => {
  it('passes clean speech', () => {
    expect(voiceClipWarnings(analyseVoiceClip(speechLike(4)))).toEqual([]);
  });

  it('flags a quiet recording', () => {
    expect(voiceClipWarnings(analyseVoiceClip(speechLike(4, 0.005)))).toContain('quiet');
  });

  it('flags clipping', () => {
    const clip = speechLike(4);
    for (let i = 0; i < clip.length; i += 50) clip[i] = 1;
    expect(voiceClipWarnings(analyseVoiceClip(clip))).toContain('clipping');
  });

  it('flags steady background noise', () => {
    expect(voiceClipWarnings(analyseVoiceClip(tone(4, 220, 0.3)))).toContain('noisy');
  });

  it('flags a narrow-band microphone', () => {
    const narrow = join(tone(1.5, 220, 0.3), silence(0.5), tone(1.5, 220, 0.3), silence(0.5));
    expect(voiceClipWarnings(analyseVoiceClip(narrow))).toContain('muffled');
  });
});

/** Deterministic white noise, so a failing run can be repeated. */
function noise(seconds: number, amplitude: number, seed = 1): Float32Array {
  const samples = new Float32Array(Math.round(seconds * RATE));
  let state = seed;
  for (let i = 0; i < samples.length; i++) {
    state = (state * 1664525 + 1013904223) >>> 0;
    samples[i] = amplitude * (state / 0x80000000 - 1);
  }
  return samples;
}

function mix(a: Float32Array, b: Float32Array): Float32Array {
  const out = new Float32Array(a.length);
  for (let i = 0; i < a.length; i++) out[i] = a[i]! + (b[i] ?? 0);
  return out;
}

function powerDb(samples: Float32Array, fromSeconds: number, toSeconds: number): number {
  let power = 0;
  const from = Math.round(fromSeconds * RATE);
  const to = Math.round(toSeconds * RATE);
  for (let i = from; i < to; i++) power += samples[i]! * samples[i]!;
  return 10 * Math.log10(power / (to - from) + 1e-12);
}

/** Tone bursts that ring on after each stops, as speech does in a bare room; `ringSeconds` is the time to fall by 60 dB. */
function ringing(ringSeconds: number): Float32Array {
  const period = Math.round(1.6 * RATE);
  const out = new Float32Array(4 * period);
  for (let burst = 0; burst < 4; burst++) {
    const start = burst * period;
    for (let i = 0; i < period; i++) {
      const t = i / RATE;
      const envelope = t < 0.4 ? 1 : Math.pow(10, (-3 * (t - 0.4)) / ringSeconds);
      out[start + i] = 0.3 * envelope * Math.sin((2 * Math.PI * 300 * i) / RATE);
    }
  }
  return out;
}

describe('reduceNoise', () => {
  const speech = join(silence(0.6), tone(0.6, 1000, 0.3), silence(0.4), tone(0.6, 1000, 0.3), silence(0.4), tone(0.6, 1000, 0.3), silence(0.6));

  it('turns down steady noise and leaves the voice alone', () => {
    const noisy = mix(speech, noise(speech.length / RATE, 0.02));
    const cleaned = reduceNoise(noisy);

    expect(cleaned.length).toBe(noisy.length);
    expect(powerDb(noisy, 0.1, 0.5) - powerDb(cleaned, 0.1, 0.5)).toBeGreaterThan(8);
    expect(Math.abs(powerDb(noisy, 0.7, 1.1) - powerDb(cleaned, 0.7, 1.1))).toBeLessThan(1);
  });

  it('never silences the noise completely', () => {
    const noisy = mix(speech, noise(speech.length / RATE, 0.02));
    expect(powerDb(noisy, 0.1, 0.5) - powerDb(reduceNoise(noisy), 0.1, 0.5)).toBeLessThan(20);
  });

  it('leaves a recording with no pause alone', () => {
    const dense = mix(tone(3, 1000, 0.3), noise(3, 0.02));
    expect(reduceNoise(dense)).toBe(dense);
  });

  it('clears the noise warning on a recording that had one', () => {
    const pauses = join(silence(0.6), speechLike(3), silence(0.6));
    const noisy = mix(pauses, noise(pauses.length / RATE, 0.04));
    expect(voiceClipWarnings(analyseVoiceClip(speechOnly(noisy), analyseVoiceRecording(noisy)))).toContain('noisy');

    const cleaned = reduceNoise(noisy);
    expect(voiceClipWarnings(analyseVoiceClip(speechOnly(cleaned), analyseVoiceRecording(cleaned, noisy)))).not.toContain('noisy');
  });
});

describe('echo check', () => {
  it('times how long the sound hangs on', () => {
    expect(decaySeconds(ringing(0.05))!).toBeLessThan(0.1);
    expect(decaySeconds(ringing(0.9))!).toBeGreaterThan(0.3);
  });

  it('warns about an echoing room only', () => {
    const dry = ringing(0.05);
    const echoing = ringing(0.9);
    expect(voiceClipWarnings(analyseVoiceClip(dry))).not.toContain('echo');
    expect(voiceClipWarnings(analyseVoiceClip(echoing))).toContain('echo');
  });

  it('says nothing when the recording is too noisy to tell', () => {
    expect(decaySeconds(mix(ringing(0.9), noise(6.4, 0.05)))).toBeNull();
  });
});

describe('waveform', () => {
  it('finds where the speech sits', () => {
    const [start, end] = speechBounds(join(silence(2), tone(1, 220, 0.3), silence(3)));
    expect(start / RATE).toBeGreaterThan(1.7);
    expect(start / RATE).toBeLessThan(2);
    expect(end / RATE).toBeGreaterThan(3);
    expect(end / RATE).toBeLessThan(3.3);
  });

  it('gives one peak per bar', () => {
    const peaks = waveformPeaks(join(silence(1), tone(1, 220, 0.5), silence(2)), 8);
    expect(peaks).toHaveLength(8);
    expect(peaks[0]).toBe(0);
    expect(peaks[2]!).toBeCloseTo(0.5, 2);
    expect(peaks[5]).toBe(0);
  });
});

describe('prompts', () => {
  it('come with a reading each', () => {
    expect(VOICE_PROMPTS.length).toBeGreaterThanOrEqual(6);
    for (const prompt of VOICE_PROMPTS) expect(prompt.reading.length).toBeGreaterThan(prompt.text.length / 2);
  });
});

describe('splitIntoClips', () => {
  it('keeps a short recording whole', () => {
    expect(splitIntoClips(tone(9, 220, 0.3)).length).toBe(1);
  });

  it('cuts at the quiet moments', () => {
    const recording = join(tone(7.5, 220, 0.3), silence(0.4), tone(7.5, 220, 0.3), silence(0.4), tone(6, 220, 0.3));
    const clips = splitIntoClips(recording);
    expect(clips.length).toBe(3);
    expect(clips[0]!.length / RATE).toBeGreaterThan(7.5);
    expect(clips[0]!.length / RATE).toBeLessThan(7.9);
    expect(totalSeconds(clips)).toBeCloseTo(recording.length / RATE, 3);
  });

  it('uses only the first minute and never too many clips', () => {
    const clips = splitIntoClips(tone(200, 220, 0.3));
    expect(totalSeconds(clips)).toBeLessThanOrEqual(VOICE_MAX_TOTAL_SECONDS);
    expect(clips.length).toBeLessThanOrEqual(VOICE_MAX_CLIPS);
    expect(Math.max(...clips.map((clip) => clip.length / RATE))).toBeLessThanOrEqual(11);
  });
});

describe('joinTakes', () => {
  it('keeps the speech of each take, in order, and drops the silence around it', () => {
    const joined = joinTakes([join(silence(4), tone(2, 220, 0.3), silence(5)), join(silence(1), tone(3, 440, 0.3))]);
    expect(joined.length / RATE).toBeGreaterThan(5);
    expect(joined.length / RATE).toBeLessThan(5.8);
  });

  it('returns nothing for no takes', () => {
    expect(joinTakes([]).length).toBe(0);
  });
});

describe('uploadWindow', () => {
  it('starts at the speech and stops after the window', () => {
    const file = join(silence(5), tone(300, 220, 0.3));
    const window = uploadWindow(file);
    expect(window.length / RATE).toBeCloseTo(VOICE_UPLOAD_WINDOW_SECONDS, 3);
    expect(speechBounds(window)[0] / RATE).toBeLessThan(0.2);
  });

  it('keeps a short file whole from its speech on', () => {
    const file = join(silence(2), tone(30, 220, 0.3));
    expect(uploadWindow(file).length / RATE).toBeCloseTo(30.15, 1);
  });

  it('still yields a full minute of clips from a long file', () => {
    const clips = splitIntoClips(speechOnly(reduceNoise(uploadWindow(join(silence(3), speechLike(400))))));
    expect(totalSeconds(clips)).toBeCloseTo(VOICE_MAX_TOTAL_SECONDS, 0);
  }, 30_000);
});

describe('own voices', () => {
  it('recognises own voice ids', () => {
    expect(['u1', 'u17', 'u999999999'].every(isOwnTtsVoiceId)).toBe(true);
    expect(['u0', 'u', 'u01', 'f08', 'user', 'u1234567890'].some(isOwnTtsVoiceId)).toBe(false);
  });

  it('lists an own voice apart from the gendered columns, as a Jiten+ voice', () => {
    const voice = ownTtsVoice('u17', 'Evening voice');
    expect([...ttsVoicesByGender([voice], 'female'), ...ttsVoicesByGender([voice], 'male')]).not.toContain(voice);
    expect(voice).toMatchObject({ gender: null, requiresPlus: true, supportsWords: true, supportsSentences: true });
  });

  it('builds the sample clip paths', () => {
    expect(ttsSampleClips('word')).toHaveLength(5);
    expect(ttsSampleClips('sentence')).toEqual(['tts/sample/sentence/0']);
  });
});

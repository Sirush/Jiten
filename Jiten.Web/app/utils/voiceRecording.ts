export const VOICE_SAMPLE_RATE = 48000;
/** Mirrors the limits UserVoiceService enforces on the API. */
export const VOICE_MIN_TOTAL_SECONDS = 10;
export const VOICE_MAX_TOTAL_SECONDS = 60;
export const VOICE_MAX_CLIPS = 16;
export const VOICE_MIN_CLIP_SECONDS = 1;
export const VOICE_MAX_CLIP_SECONDS = 20;

export type VoiceWarning = 'quiet' | 'clipping' | 'noisy' | 'echo' | 'muffled' | 'unreduced';

export const VOICE_WARNING_TEXT: Record<VoiceWarning, string> = {
  unreduced: 'Light noise reduction changed nothing: the noise is too close to the voice. Try Strong.',
  quiet: 'Very quiet. Please move closer to your microphone.',
  clipping: 'Too loud in places, which distorts your voice. Move back a little.',
  noisy: 'Background noise is audible and might affect the recording quality.',
  echo: 'There seems to be echoes. Try getting closer to your microphone.',
  muffled: 'Your microphone audio seems to be of lower quality, which will affect the recording.',
};

export interface VoiceClipStats {
  seconds: number;
  /** Loudness of the speech itself, in dB below full scale. */
  speechDb: number;
  /** How far the speech stands above the quietest moments of the recording, in dB. */
  noiseGapDb: number;
  clippedShare: number;
  /** Share of the energy between 8 and 16 kHz; a narrow-band microphone leaves next to none. */
  highBandShare: number;
  /** How long the sound lingers after speech stops; null when the recording has no pause clean enough to tell. */
  decaySeconds: number | null;
}

const FRAME = 2048;
const HOP = FRAME / 4;
const QUIET_SPEECH_DB = -38;
const MIN_NOISE_GAP_DB = 25;
const MAX_CLIPPED_SHARE = 0.001;
const MIN_HIGH_BAND_SHARE = 0.0007;
const MAX_DECAY_SECONDS = 0.22;
/** The fall that is timed after speech stops: from 10 dB under the speech level to 35 dB under it. */
const DECAY_FROM_DB = 10;
const DECAY_TO_DB = 35;

const toDb = (power: number) => 10 * Math.log10(Math.max(power, 1e-12));

const COS = new Float32Array(FRAME / 2);
const SIN = new Float32Array(FRAME / 2);
const HANN = new Float32Array(FRAME);
for (let k = 0; k < FRAME / 2; k++) {
  COS[k] = Math.cos((-2 * Math.PI * k) / FRAME);
  SIN[k] = Math.sin((-2 * Math.PI * k) / FRAME);
}
for (let i = 0; i < FRAME; i++) HANN[i] = 0.5 - 0.5 * Math.cos((2 * Math.PI * i) / FRAME);

function fft(real: Float32Array, imag: Float32Array) {
  for (let i = 1, j = 0; i < FRAME; i++) {
    let bit = FRAME >> 1;
    for (; j & bit; bit >>= 1) j ^= bit;
    j ^= bit;
    if (i < j) {
      [real[i], real[j]] = [real[j]!, real[i]!];
      [imag[i], imag[j]] = [imag[j]!, imag[i]!];
    }
  }
  for (let size = 2; size <= FRAME; size <<= 1) {
    const half = size >> 1;
    const stride = FRAME / size;
    for (let start = 0; start < FRAME; start += size) {
      for (let k = 0; k < half; k++) {
        const cos = COS[k * stride]!;
        const sin = SIN[k * stride]!;
        const a = start + k;
        const b = a + half;
        const re = real[b]! * cos - imag[b]! * sin;
        const im = real[b]! * sin + imag[b]! * cos;
        real[b] = real[a]! - re;
        imag[b] = imag[a]! - im;
        real[a] = real[a]! + re;
        imag[a] = imag[a]! + im;
      }
    }
  }
}

function inverseFft(real: Float32Array, imag: Float32Array) {
  for (let i = 0; i < FRAME; i++) imag[i] = -imag[i]!;
  fft(real, imag);
  for (let i = 0; i < FRAME; i++) {
    real[i] = real[i]! / FRAME;
    imag[i] = -imag[i]! / FRAME;
  }
}

function framePowers(samples: Float32Array, size: number, hop: number): number[] {
  const powers: number[] = [];
  for (let start = 0; start + size <= samples.length; start += hop) {
    let power = 0;
    for (let i = start; i < start + size; i++) power += samples[i]! * samples[i]!;
    powers.push(power / size);
  }
  return powers;
}

function percentile(values: number[], share: number): number {
  const sorted = [...values].sort((a, b) => a - b);
  return sorted[Math.min(sorted.length - 1, Math.floor(sorted.length * share))] ?? 0;
}

/** Median time for sound to fall after each stretch of speech; measured only when the pauses are quiet enough to see the whole fall. */
export function decaySeconds(recording: Float32Array, sampleRate = VOICE_SAMPLE_RATE): number | null {
  const size = Math.round(sampleRate * 0.01);
  const levels = framePowers(recording, size, size).map(toDb);
  const speech = percentile(levels, 0.9);
  if (speech - percentile(levels, 0.02) < DECAY_TO_DB + 5) return null;

  const from = speech - DECAY_FROM_DB;
  const to = speech - DECAY_TO_DB;
  const falls: number[] = [];
  for (let i = 0; i + 1 < levels.length; i++) {
    if (levels[i]! < from || levels[i + 1]! >= from) continue;
    for (let j = i + 1; j < levels.length && j - i <= 100; j++) {
      if (levels[j]! >= from) break;
      if (levels[j]! <= to) {
        falls.push((j - i) * 0.01);
        break;
      }
    }
  }
  return falls.length < 2 ? null : percentile(falls, 0.5);
}

export interface VoiceRecordingStats {
  /** Loudness of the quietest moments, in dB below full scale. */
  noiseFloorDb: number;
  decaySeconds: number | null;
}

/** Noise floor comes from the untrimmed take and echo from the take before noise reduction, since trimming and denoising hide them. */
export function analyseVoiceRecording(recording: Float32Array, original: Float32Array = recording, sampleRate = VOICE_SAMPLE_RATE): VoiceRecordingStats {
  const short = Math.round(sampleRate * 0.02);
  return {
    noiseFloorDb: toDb(percentile(framePowers(recording, short, short), 0.02)),
    decaySeconds: decaySeconds(original, sampleRate),
  };
}

/** Without the take's stats, the clip stands in for its own take. */
export function analyseVoiceClip(samples: Float32Array, recording?: VoiceRecordingStats, sampleRate = VOICE_SAMPLE_RATE): VoiceClipStats {
  const take = recording ?? analyseVoiceRecording(samples, samples, sampleRate);
  let clipped = 0;
  for (let i = 0; i < samples.length; i++) if (Math.abs(samples[i]!) >= 0.999) clipped++;

  let total = 0;
  let high = 0;
  const real = new Float32Array(FRAME);
  const imag = new Float32Array(FRAME);
  const lowBin = Math.round((8000 / sampleRate) * FRAME);
  const highBin = Math.min(FRAME / 2, Math.round((16000 / sampleRate) * FRAME));
  for (let start = 0; start + FRAME <= samples.length; start += FRAME) {
    for (let i = 0; i < FRAME; i++) {
      real[i] = samples[start + i]! * HANN[i]!;
      imag[i] = 0;
    }
    fft(real, imag);
    for (let bin = 1; bin < FRAME / 2; bin++) {
      const energy = real[bin]! * real[bin]! + imag[bin]! * imag[bin]!;
      total += energy;
      if (bin >= lowBin && bin < highBin) high += energy;
    }
  }

  const speechDb = toDb(percentile(framePowers(samples, FRAME, FRAME), 0.9));
  return {
    seconds: samples.length / sampleRate,
    speechDb,
    noiseGapDb: speechDb - take.noiseFloorDb,
    clippedShare: samples.length ? clipped / samples.length : 0,
    highBandShare: total > 0 ? high / total : 0,
    decaySeconds: take.decaySeconds,
  };
}

export function voiceClipWarnings(stats: VoiceClipStats): VoiceWarning[] {
  const warnings: VoiceWarning[] = [];
  if (stats.speechDb < QUIET_SPEECH_DB) warnings.push('quiet');
  if (stats.clippedShare > MAX_CLIPPED_SHARE) warnings.push('clipping');
  if (stats.noiseGapDb < MIN_NOISE_GAP_DB) warnings.push('noisy');
  if (stats.decaySeconds !== null && stats.decaySeconds > MAX_DECAY_SECONDS) warnings.push('echo');
  if (stats.highBandShare < MIN_HIGH_BAND_SHARE) warnings.push('muffled');
  return warnings;
}

const NOISE_FRAME_SHARE = 0.08;
const MIN_NOISE_FRAMES = 6;
/** Below this gap the quietest frames are speech, not room tone, and subtracting them would eat the voice. */
const MIN_PROFILE_GAP_DB = 15;
const OVER_SUBTRACTION = 1.5;
/** Noise is turned down by at most 14 dB; removing it entirely leaves chirping artefacts that a cloned voice would copy. */
const GAIN_FLOOR = 0.2;
const GAIN_RELEASE = 0.7;

/** Spectral subtraction with the noise read from the quietest moments; returns the input untouched when it holds no pause. */
export function reduceNoise(samples: Float32Array): Float32Array {
  const frames = Math.floor((samples.length - FRAME) / HOP) + 1;
  if (frames < MIN_NOISE_FRAMES * 4) return samples;

  const powers = framePowers(samples, FRAME, HOP);
  const order = powers.map((_, index) => index).sort((a, b) => powers[a]! - powers[b]!);
  const noiseFrames = order.slice(0, Math.max(MIN_NOISE_FRAMES, Math.floor(frames * NOISE_FRAME_SHARE)));
  const noisePower = noiseFrames.reduce((sum, index) => sum + powers[index]!, 0) / noiseFrames.length;
  if (toDb(percentile(powers, 0.9)) - toDb(noisePower) < MIN_PROFILE_GAP_DB) return samples;

  const real = new Float32Array(FRAME);
  const imag = new Float32Array(FRAME);
  const bins = FRAME / 2 + 1;
  const analyse = (frame: number) => {
    const start = frame * HOP;
    for (let i = 0; i < FRAME; i++) {
      real[i] = samples[start + i]! * HANN[i]!;
      imag[i] = 0;
    }
    fft(real, imag);
  };

  const noise = new Float32Array(bins);
  for (const frame of noiseFrames) {
    analyse(frame);
    for (let bin = 0; bin < bins; bin++) noise[bin] = noise[bin]! + Math.hypot(real[bin]!, imag[bin]!) / noiseFrames.length;
  }

  const out = new Float32Array(samples.length);
  const weight = new Float32Array(samples.length);
  const gain = new Float32Array(bins);
  const smoothed = new Float32Array(bins);
  const held = new Float32Array(bins);
  for (let frame = 0; frame < frames; frame++) {
    analyse(frame);
    for (let bin = 0; bin < bins; bin++) {
      const threshold = OVER_SUBTRACTION * noise[bin]!;
      const power = real[bin]! * real[bin]! + imag[bin]! * imag[bin]!;
      const wanted = Math.sqrt(Math.max(0, 1 - (threshold * threshold) / (power + 1e-20)));
      held[bin] = Math.max(wanted, GAIN_FLOOR, held[bin]! * GAIN_RELEASE);
      gain[bin] = held[bin]!;
    }
    for (let bin = 0; bin < bins; bin++) smoothed[bin] = (gain[Math.max(0, bin - 1)]! + gain[bin]! + gain[Math.min(bins - 1, bin + 1)]!) / 3;
    for (let bin = 0; bin < bins; bin++) {
      real[bin] = real[bin]! * smoothed[bin]!;
      imag[bin] = imag[bin]! * smoothed[bin]!;
      if (bin > 0 && bin < FRAME / 2) {
        real[FRAME - bin] = real[bin]!;
        imag[FRAME - bin] = -imag[bin]!;
      }
    }
    inverseFft(real, imag);
    const start = frame * HOP;
    for (let i = 0; i < FRAME; i++) {
      out[start + i] = out[start + i]! + real[i]! * HANN[i]!;
      weight[start + i] = weight[start + i]! + HANN[i]! * HANN[i]!;
    }
  }

  for (let i = 0; i < out.length; i++) out[i] = weight[i]! > 0.05 ? out[i]! / weight[i]! : samples[i]! * GAIN_FLOOR;
  return out;
}

export function encodeWav(samples: Float32Array, sampleRate = VOICE_SAMPLE_RATE): Uint8Array {
  const bytes = new Uint8Array(44 + samples.length * 2);
  const view = new DataView(bytes.buffer);
  const ascii = (offset: number, text: string) => {
    for (let i = 0; i < text.length; i++) view.setUint8(offset + i, text.charCodeAt(i));
  };
  ascii(0, 'RIFF');
  view.setUint32(4, 36 + samples.length * 2, true);
  ascii(8, 'WAVE');
  ascii(12, 'fmt ');
  view.setUint32(16, 16, true);
  view.setUint16(20, 1, true);
  view.setUint16(22, 1, true);
  view.setUint32(24, sampleRate, true);
  view.setUint32(28, sampleRate * 2, true);
  view.setUint16(32, 2, true);
  view.setUint16(34, 16, true);
  ascii(36, 'data');
  view.setUint32(40, samples.length * 2, true);
  for (let i = 0; i < samples.length; i++) {
    const value = Math.max(-1, Math.min(1, samples[i]!));
    view.setInt16(44 + i * 2, Math.round(value < 0 ? value * 0x8000 : value * 0x7fff), true);
  }
  return bytes;
}

/** Where the speech sits in a recording, as sample offsets, with a short margin so words are not cut; the whole recording when nothing stands out. */
export function speechBounds(samples: Float32Array, sampleRate = VOICE_SAMPLE_RATE): [number, number] {
  const window = Math.round(sampleRate * 0.02);
  const margin = Math.round(sampleRate * 0.15);
  let peak = 0;
  for (let i = 0; i < samples.length; i++) peak = Math.max(peak, Math.abs(samples[i]!));
  const threshold = Math.max(0.01, peak * 0.05);
  const loud = (start: number) => {
    for (let i = start; i < Math.min(samples.length, start + window); i++) if (Math.abs(samples[i]!) > threshold) return true;
    return false;
  };

  let first = 0;
  while (first < samples.length && !loud(first)) first += window;
  if (first >= samples.length) return [0, samples.length];
  let last = samples.length - window;
  while (last > first && !loud(last)) last -= window;
  return [Math.max(0, first - margin), Math.min(samples.length, last + window + margin)];
}

/** Twice the kept length, so pauses and noise in the window still leave a full minute of speech to keep. */
export const VOICE_UPLOAD_WINDOW_SECONDS = VOICE_MAX_TOTAL_SECONDS * 2;

export function uploadWindow(samples: Float32Array, sampleRate = VOICE_SAMPLE_RATE): Float32Array {
  const [start] = speechBounds(samples, sampleRate);
  return samples.subarray(start, Math.min(samples.length, start + VOICE_UPLOAD_WINDOW_SECONDS * sampleRate));
}

/** Each take is cut to its own speech before joining; silence around one file would otherwise use up the upload window of the next. */
export function joinTakes(takes: Float32Array[], sampleRate = VOICE_SAMPLE_RATE): Float32Array {
  const spoken = takes.map((take) => take.subarray(...speechBounds(take, sampleRate)));
  const joined = new Float32Array(spoken.reduce((sum, take) => sum + take.length, 0));
  let offset = 0;
  for (const take of spoken) {
    joined.set(take, offset);
    offset += take.length;
  }
  return joined;
}

export function waveformPeaks(samples: Float32Array, buckets: number): number[] {
  const peaks = new Array<number>(buckets).fill(0);
  if (samples.length === 0) return peaks;
  for (let bucket = 0; bucket < buckets; bucket++) {
    const start = Math.floor((bucket * samples.length) / buckets);
    const end = Math.max(start + 1, Math.floor(((bucket + 1) * samples.length) / buckets));
    let peak = 0;
    for (let i = start; i < end && i < samples.length; i++) peak = Math.max(peak, Math.abs(samples[i]!));
    peaks[bucket] = Math.min(1, peak);
  }
  return peaks;
}

/** Cuts a long recording into clips at its quietest moments, so no cut lands inside a word; anything past the total limit is dropped. */
export function splitIntoClips(samples: Float32Array, sampleRate = VOICE_SAMPLE_RATE, targetSeconds = 8): Float32Array[] {
  const limit = Math.min(samples.length, VOICE_MAX_TOTAL_SECONDS * sampleRate);
  const frame = Math.round(sampleRate * 0.05);
  const clips: Float32Array[] = [];
  let start = 0;
  while (start < limit && clips.length < VOICE_MAX_CLIPS) {
    const remaining = limit - start;
    if (remaining <= (targetSeconds + 3) * sampleRate) {
      clips.push(samples.slice(start, limit));
      break;
    }

    const from = start + (targetSeconds - 2) * sampleRate;
    const to = start + (targetSeconds + 2) * sampleRate;
    let cut = start + targetSeconds * sampleRate;
    let quietest = Infinity;
    for (let position = from; position + frame <= to; position += frame) {
      let power = 0;
      for (let i = position; i < position + frame; i++) power += samples[i]! * samples[i]!;
      if (power < quietest) {
        quietest = power;
        cut = position + Math.floor(frame / 2);
      }
    }
    clips.push(samples.slice(start, cut));
    start = cut;
  }
  return clips.filter((clip) => clip.length >= VOICE_MIN_CLIP_SECONDS * sampleRate);
}

export async function decodeToMono(data: ArrayBuffer): Promise<Float32Array> {
  const context = new AudioContext();
  try {
    const decoded = await context.decodeAudioData(data);
    const frames = Math.ceil((decoded.duration || decoded.length / decoded.sampleRate) * VOICE_SAMPLE_RATE);
    const offline = new OfflineAudioContext(1, Math.max(1, frames), VOICE_SAMPLE_RATE);
    const source = offline.createBufferSource();
    source.buffer = decoded;
    source.connect(offline.destination);
    source.start();
    return (await offline.startRendering()).getChannelData(0);
  } finally {
    await context.close();
  }
}

export interface VoicePrompt {
  text: string;
  reading: string;
}

export const VOICE_PROMPTS: VoicePrompt[] = [
  { text: '今日はとてもいい天気ですね。', reading: 'きょうは とても いい てんきですね。' },
  { text: '駅まで歩いて十分ぐらいです。', reading: 'えきまで あるいて じゅっぷんぐらいです。' },
  { text: '毎朝、牛乳を一杯飲みます。', reading: 'まいあさ、ぎゅうにゅうを いっぱい のみます。' },
  { text: '週末は友達と映画を見に行きました。', reading: 'しゅうまつは ともだちと えいがを みに いきました。' },
  { text: 'すみません、図書館はどこですか？', reading: 'すみません、としょかんは どこですか？' },
  { text: '日本語の勉強は楽しいけど、漢字が難しいです。', reading: 'にほんごの べんきょうは たのしいけど、かんじが むずかしいです。' },
  { text: '昨日は雨が降ったので、家で本を読みました。', reading: 'きのうは あめが ふったので、いえで ほんを よみました。' },
  { text: '来年、家族と京都へ旅行に行きたいです。', reading: 'らいねん、かぞくと きょうとへ りょこうに いきたいです。' },
  { text: '冷たいお茶をもう少しください。', reading: 'つめたい おちゃを もう すこし ください。' },
  { text: '百円のりんごを六つ買いました。', reading: 'ひゃくえんの りんごを むっつ かいました。' },
];

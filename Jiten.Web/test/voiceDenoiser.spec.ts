import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { beforeAll, describe, expect, it } from 'vitest';
import createModule, { type RnnoiseModule } from '@jitsi/rnnoise-wasm/dist/rnnoise.js';
import { denoiseWith } from '~/utils/voiceDenoiser';
import { VOICE_SAMPLE_RATE } from '~/utils/voiceRecording';

const RATE = VOICE_SAMPLE_RATE;
const SECONDS = 4;
const CYCLE = 0.8;

function voiceLike(): { clean: Float32Array; noisy: Float32Array } {
  const clean = new Float32Array(RATE * SECONDS);
  const noisy = new Float32Array(RATE * SECONDS);
  let seed = 1;
  const random = () => ((seed = (seed * 1664525 + 1013904223) >>> 0) / 4294967296) * 2 - 1;
  for (let i = 0; i < clean.length; i++) {
    const t = i / RATE;
    const pitch = 140 + 20 * Math.sin(2 * Math.PI * 1.3 * t);
    let voice = 0;
    for (let harmonic = 1; harmonic <= 20; harmonic++) {
      voice += Math.sin(2 * Math.PI * pitch * harmonic * t) / (1 + Math.abs(harmonic * pitch - 700) / 300);
    }
    const speaking = t % CYCLE < 0.5 ? 0.5 + 0.5 * Math.sin(2 * Math.PI * 4 * t) : 0;
    clean[i] = speaking * voice * 0.05;
    noisy[i] = clean[i]! + random() * 0.02;
  }
  return { clean, noisy };
}

function levelDb(samples: Float32Array, from: number, to: number): number {
  let sum = 0;
  let count = 0;
  for (let i = RATE; i < samples.length - RATE / 2; i++) {
    const phase = (i / RATE) % CYCLE;
    if (phase < from || phase >= to) continue;
    sum += samples[i]! * samples[i]!;
    count++;
  }
  return 10 * Math.log10(sum / count + 1e-12);
}

function bestLag(reference: Float32Array, samples: Float32Array): number {
  let best = -Infinity;
  let lag = 0;
  for (let shift = -1000; shift <= 1000; shift++) {
    let sum = 0;
    for (let i = RATE; i < RATE * 3; i += 3) sum += reference[i]! * samples[i + shift]!;
    if (sum > best) {
      best = sum;
      lag = shift;
    }
  }
  return lag;
}

describe('denoiseWith', () => {
  let module: RnnoiseModule;
  const { clean, noisy } = voiceLike();

  beforeAll(async () => {
    const wasm = createRequire(import.meta.url).resolve('@jitsi/rnnoise-wasm/dist/rnnoise.wasm');
    module = await createModule({ wasmBinary: readFileSync(wasm) });
  });

  it('keeps the length and the timing of the take', () => {
    const out = denoiseWith(module, noisy);
    expect(out).toHaveLength(noisy.length);
    expect(Math.abs(bestLag(clean, out))).toBeLessThanOrEqual(2);
  });

  it('turns the pauses down far more than the voice', () => {
    const out = denoiseWith(module, noisy);
    const pauseDrop = levelDb(noisy, 0.58, 0.78) - levelDb(out, 0.58, 0.78);
    const voiceDrop = levelDb(noisy, 0.05, 0.45) - levelDb(out, 0.05, 0.45);
    expect(pauseDrop).toBeGreaterThan(15);
    expect(voiceDrop).toBeLessThan(6);
  });

  it('handles a take that is not a whole number of frames', () => {
    const out = denoiseWith(module, noisy.subarray(0, RATE + 123));
    expect(out).toHaveLength(RATE + 123);
    expect(out.every(Number.isFinite)).toBe(true);
  });
});

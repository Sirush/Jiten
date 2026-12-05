import type { RnnoiseModule } from '@jitsi/rnnoise-wasm/dist/rnnoise.js';

export type VoiceDenoiser = (samples: Float32Array) => Float32Array;

const FRAME = 480;
const PCM_SCALE = 32768;
const DELAY = FRAME;

/** The model takes 48 kHz audio as 16-bit sample values, 480 samples at a time, and returns each frame one frame late. */
export function denoiseWith(module: RnnoiseModule, samples: Float32Array): Float32Array {
  const out = new Float32Array(samples.length);
  const state = module._rnnoise_create(0);
  const input = module._malloc(FRAME * 4);
  const output = module._malloc(FRAME * 4);
  try {
    const frames = Math.ceil((samples.length + DELAY) / FRAME);
    for (let frame = 0; frame < frames; frame++) {
      const start = frame * FRAME;
      const heap = module.HEAPF32;
      for (let i = 0; i < FRAME; i++) heap[(input >> 2) + i] = (samples[start + i] ?? 0) * PCM_SCALE;
      module._rnnoise_process_frame(state, output, input);
      const result = module.HEAPF32;
      for (let i = 0; i < FRAME; i++) {
        const target = start - DELAY + i;
        if (target >= 0 && target < out.length) out[target] = result[(output >> 2) + i]! / PCM_SCALE;
      }
    }
  } finally {
    module._free(input);
    module._free(output);
    module._rnnoise_destroy(state);
  }
  return out;
}

let loading: Promise<VoiceDenoiser> | null = null;

export function loadVoiceDenoiser(): Promise<VoiceDenoiser> {
  loading ??= (async () => {
    const [{ default: createModule }, { default: wasmUrl }] = await Promise.all([
      import('@jitsi/rnnoise-wasm/dist/rnnoise.js'),
      import('@jitsi/rnnoise-wasm/dist/rnnoise.wasm?url'),
    ]);
    const module = await createModule({ locateFile: () => wasmUrl });
    return (samples: Float32Array) => denoiseWith(module, samples);
  })().catch((caught) => {
    loading = null;
    throw caught;
  });
  return loading;
}

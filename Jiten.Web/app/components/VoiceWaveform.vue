<script setup lang="ts">
  const props = withDefaults(
    defineProps<{
      /** One value from 0 to 1 per bar. */
      peaks: readonly number[];
      /** The part kept as speech, as fractions of the width; bars outside it are dimmed. */
      kept?: readonly [number, number];
      filled?: number;
      label: string;
    }>(),
    { kept: undefined, filled: undefined }
  );

  const live = computed(() => props.filled !== undefined);

  /** A square root keeps quiet speech visible without flattening loud speech. */
  const barHeight = (peak: number) => Math.max(4, Math.round(Math.sqrt(peak) * 100));

  const bars = computed(() =>
    props.peaks.map((peak, index) => {
      const position = (index + 0.5) / props.peaks.length;
      const pending = props.filled !== undefined && index >= props.filled;
      const outside = !!props.kept && (position < props.kept[0] || position > props.kept[1]);
      return { height: pending ? 4 : barHeight(peak), pending, outside };
    })
  );
</script>

<template>
  <div class="voice-waveform" role="img" :aria-label="label">
    <span
      v-for="(bar, index) in bars"
      :key="index"
      class="voice-waveform__bar"
      :class="{ 'voice-waveform__bar--pending': bar.pending, 'voice-waveform__bar--outside': bar.outside, 'voice-waveform__bar--live': live && !bar.pending }"
      :style="{ height: `${bar.height}%` }"
    />
  </div>
</template>

<style scoped>
  .voice-waveform {
    display: flex;
    align-items: center;
    gap: 1px;
    height: 2rem;
    width: 100%;
  }

  .voice-waveform__bar {
    flex: 1 1 0;
    min-width: 1px;
    border-radius: 1px;
    background: var(--p-primary-500);
  }

  .voice-waveform__bar--outside {
    background: var(--p-surface-300);
  }

  .voice-waveform__bar--pending {
    background: var(--p-surface-200);
  }

  .voice-waveform__bar--live {
    background: var(--p-red-500);
  }

  :global(.dark-mode .voice-waveform__bar--outside) {
    background: var(--p-surface-600);
  }

  :global(.dark-mode .voice-waveform__bar--pending) {
    background: var(--p-surface-700);
  }
</style>

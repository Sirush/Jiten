<script setup lang="ts">
  import { WRITING_BOX } from '~/utils/kanjiWriting/geometry';

  defineProps<{ character: string }>();

  const SIZE = 100;
  /** Noto Sans JP draws a kanji from 0.88 em above the baseline to 0.12 em below it. */
  const BASELINE = WRITING_BOX / 2 + SIZE * 0.38;
</script>

<template>
  <text class="glyph" :x="WRITING_BOX / 2" :y="BASELINE" :font-size="SIZE" text-anchor="middle" fill="currentColor" lang="ja" aria-hidden="true">
    {{ character }}
  </text>
</template>

<style scoped>
  .glyph {
    font-family: var(--font-noto-sans);
    pointer-events: none;
    user-select: none;
    -webkit-user-select: none;
  }
</style>

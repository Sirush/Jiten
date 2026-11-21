<script setup lang="ts">
  import { toPoints, type Stroke } from '~/utils/kanjiWriting/geometry';

  defineProps<{
    strokes: Stroke[];
    /** Indexes of the strokes to draw in red. */
    flagged?: number[];
  }>();

  const FLAGGED = 'text-red-600 dark:text-red-400';
</script>

<template>
  <template v-for="(stroke, i) in strokes" :key="i">
    <polyline v-if="stroke.length > 1" :points="toPoints(stroke)" :class="flagged?.includes(i) ? FLAGGED : undefined" />
    <circle
      v-else-if="stroke.length === 1"
      :cx="stroke[0]!.x"
      :cy="stroke[0]!.y"
      r="1.75"
      fill="currentColor"
      stroke="none"
      :class="flagged?.includes(i) ? FLAGGED : undefined"
    />
  </template>
</template>

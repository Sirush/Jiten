<script setup lang="ts">
  import { toPoints, type Stroke } from '~/utils/kanjiWriting/geometry';

  const props = defineProps<{
    strokes: Stroke[];
    /** Indexes of the strokes to draw in red. */
    flagged?: number[];
    /** Indexes of the strokes to draw in amber. */
    cautioned?: number[];
  }>();

  const FLAGGED = 'text-red-600 dark:text-red-400';
  const CAUTIONED = 'text-amber-600 dark:text-amber-400';

  const colourOf = (index: number) => (props.flagged?.includes(index) ? FLAGGED : props.cautioned?.includes(index) ? CAUTIONED : undefined);
</script>

<template>
  <template v-for="(stroke, i) in strokes" :key="i">
    <polyline v-if="stroke.length > 1" :points="toPoints(stroke)" :class="colourOf(i)" />
    <circle
      v-else-if="stroke.length === 1"
      :cx="stroke[0]!.x"
      :cy="stroke[0]!.y"
      r="1.75"
      fill="currentColor"
      stroke="none"
      :class="colourOf(i)"
    />
  </template>
</template>

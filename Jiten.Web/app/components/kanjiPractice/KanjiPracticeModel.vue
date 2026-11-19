<script setup lang="ts">
  import type { Stroke } from '~/utils/kanjiWriting/geometry';

  const props = defineProps<{
    label: string;
    /** KanjiVG paths, drawn one colour per stroke with its number. */
    paths?: string[];
    numberPositions?: number[];
    /** The learner's own strokes, drawn plain. */
    ink?: Stroke[];
    /** Model paths drawn in grey under the ink, which then takes the accent colour. */
    underlayPaths?: string[];
    /** Model strokes to single out; the others are dimmed. */
    emphasisedPaths?: number[];
    /** Ink strokes that belong to no stroke of the model, drawn in red. */
    flaggedInk?: number[];
  }>();

  const STROKE_COLOURS = [
    'text-red-600 dark:text-red-400',
    'text-amber-600 dark:text-amber-400',
    'text-green-600 dark:text-green-400',
    'text-cyan-600 dark:text-cyan-400',
    'text-blue-600 dark:text-blue-400',
    'text-violet-600 dark:text-violet-400',
    'text-pink-600 dark:text-pink-400',
  ];

  const colourOf = (index: number) => STROKE_COLOURS[index % STROKE_COLOURS.length];

  const numbers = computed(() =>
    (props.paths ?? [])
      .map((_, i) => ({ i, x: props.numberPositions?.[i * 2], y: props.numberPositions?.[i * 2 + 1] }))
      .filter((p): p is { i: number; x: number; y: number } => p.x != null && p.y != null)
  );

  const dimmed = (index: number) => !!props.emphasisedPaths?.length && !props.emphasisedPaths.includes(index);
  const flagged = (index: number) => !!props.flaggedInk?.includes(index);

  const toPoints = (stroke: Stroke) => stroke.map((p) => `${p.x.toFixed(2)},${p.y.toFixed(2)}`).join(' ');
</script>

<template>
  <svg
    viewBox="0 0 109 109"
    class="block w-full aspect-square rounded-md border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900"
    role="img"
    :aria-label="label"
  >
    <g class="text-surface-200 dark:text-surface-700" stroke="currentColor" stroke-width="0.5" stroke-dasharray="2 2">
      <line x1="54.5" y1="0" x2="54.5" y2="109" />
      <line x1="0" y1="54.5" x2="109" y2="54.5" />
    </g>

    <template v-if="paths">
      <g fill="none" stroke-width="3.5" stroke-linecap="round" stroke-linejoin="round">
        <path v-for="(d, i) in paths" :key="i" :d="d" stroke="currentColor" :class="colourOf(i)" :opacity="dimmed(i) ? 0.25 : 1" />
      </g>
      <g font-size="8" font-weight="600">
        <text v-for="p in numbers" :key="p.i" :x="p.x" :y="p.y" fill="currentColor" :class="colourOf(p.i)" :opacity="dimmed(p.i) ? 0.25 : 1">
          {{ p.i + 1 }}
        </text>
      </g>
    </template>

    <g
      v-if="underlayPaths"
      class="text-surface-400 dark:text-surface-500"
      fill="none"
      stroke="currentColor"
      stroke-width="3.5"
      stroke-linecap="round"
      stroke-linejoin="round"
    >
      <path v-for="(d, i) in underlayPaths" :key="i" :d="d" />
    </g>

    <g
      v-if="ink"
      :class="underlayPaths ? 'text-primary-600 dark:text-primary-400' : 'text-surface-900 dark:text-surface-0'"
      :opacity="underlayPaths ? 0.8 : 1"
      fill="none"
      stroke="currentColor"
      stroke-width="3.5"
      stroke-linecap="round"
      stroke-linejoin="round"
    >
      <template v-for="(stroke, i) in ink" :key="i">
        <polyline v-if="stroke.length > 1" :points="toPoints(stroke)" :class="flagged(i) ? 'text-red-600 dark:text-red-400' : ''" />
        <circle
          v-else-if="stroke.length === 1"
          :cx="stroke[0]!.x"
          :cy="stroke[0]!.y"
          r="1.75"
          fill="currentColor"
          stroke="none"
          :class="flagged(i) ? 'text-red-600 dark:text-red-400' : ''"
        />
      </template>
    </g>
  </svg>
</template>

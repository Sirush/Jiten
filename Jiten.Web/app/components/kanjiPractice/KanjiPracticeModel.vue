<script setup lang="ts">
  import type { KanjiStrokes } from '~/types';
  import { WRITING_BOX, type Stroke } from '~/utils/kanjiWriting/geometry';
  import { strokeNumberPositions } from '~/utils/kanjiWriting/reference';

  const props = defineProps<{
    label: string;
    /** The model, drawn one colour per stroke with its number. */
    reference?: KanjiStrokes;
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
  const numbers = computed(() => (props.reference ? strokeNumberPositions(props.reference) : []));
  const dimmed = (index: number) => !!props.emphasisedPaths?.length && !props.emphasisedPaths.includes(index);
</script>

<template>
  <svg
    :viewBox="`0 0 ${WRITING_BOX} ${WRITING_BOX}`"
    class="block w-full aspect-square rounded-md border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900"
    role="img"
    :aria-label="label"
  >
    <KanjiStrokeGrid />

    <template v-if="reference">
      <g class="kanji-strokes">
        <path v-for="(d, i) in reference.paths" :key="i" :d="d" :class="colourOf(i)" :opacity="dimmed(i) ? 0.25 : 1" />
      </g>
      <g font-size="8" font-weight="600">
        <text v-for="p in numbers" :key="p.index" :x="p.x" :y="p.y" fill="currentColor" :class="colourOf(p.index)" :opacity="dimmed(p.index) ? 0.25 : 1">
          {{ p.index + 1 }}
        </text>
      </g>
    </template>

    <g v-if="underlayPaths" class="kanji-strokes text-surface-400 dark:text-surface-500">
      <path v-for="(d, i) in underlayPaths" :key="i" :d="d" />
    </g>

    <g
      v-if="ink"
      class="kanji-strokes"
      :class="underlayPaths ? 'text-primary-600 dark:text-primary-400' : 'text-surface-900 dark:text-surface-0'"
      :opacity="underlayPaths ? 0.8 : 1"
    >
      <KanjiInk :strokes="ink" :flagged="flaggedInk" />
    </g>
  </svg>
</template>

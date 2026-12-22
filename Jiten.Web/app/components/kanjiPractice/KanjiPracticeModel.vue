<script setup lang="ts">
  import type { KanjiStrokes } from '~/types';
  import { WRITING_BOX, type Stroke } from '~/utils/kanjiWriting/geometry';
  import { strokeNumberPositions } from '~/utils/kanjiWriting/reference';
  import { strokeColourClass as colourOf } from '~/utils/kanjiWriting/strokeColours';

  const props = defineProps<{
    label: string;
    /** The model, drawn one colour per stroke with its number. */
    reference?: KanjiStrokes | null;
    /** The printed kanji, for one without stroke data. */
    glyph?: string;
    /** The learner's own strokes, drawn plain. */
    ink?: Stroke[];
    /** Model paths drawn in grey under the ink, which then takes the accent colour. */
    underlayPaths?: string[];
    /** The printed kanji in grey under the ink, for one without stroke data. */
    underlayGlyph?: string;
    /** Model strokes to single out; the others are dimmed. */
    emphasisedPaths?: number[];
    /** Ink strokes that are wrong, drawn in red. */
    flaggedInk?: number[];
    /** Ink strokes that are right but not as the model writes them, drawn in amber. */
    cautionedInk?: number[];
  }>();

  const numbers = computed(() => (props.reference ? strokeNumberPositions(props.reference) : []));
  const overlaid = computed(() => !!props.underlayPaths || !!props.underlayGlyph);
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

    <KanjiPrintedGlyph v-if="glyph" :character="glyph" class="text-surface-900 dark:text-surface-0" />

    <KanjiPrintedGlyph v-if="underlayGlyph" :character="underlayGlyph" class="text-surface-300 dark:text-surface-600" />

    <g v-if="underlayPaths" class="kanji-strokes text-surface-400 dark:text-surface-500">
      <path v-for="(d, i) in underlayPaths" :key="i" :d="d" />
    </g>

    <g
      v-if="ink"
      class="kanji-strokes"
      :class="overlaid ? 'text-primary-600 dark:text-primary-400' : 'text-surface-900 dark:text-surface-0'"
      :opacity="overlaid ? 0.8 : 1"
    >
      <KanjiInk :strokes="ink" :flagged="flaggedInk" :cautioned="cautionedInk" />
    </g>
  </svg>
</template>

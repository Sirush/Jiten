<script setup lang="ts">
  import type { KanjiStrokes } from '~/types';
  import { WRITING_BOX } from '~/utils/kanjiWriting/geometry';
  import { strokeNumberCentres, strokeNumberPositions } from '~/utils/kanjiWriting/reference';
  import { strokeColourClass } from '~/utils/kanjiWriting/strokeColours';

  const props = defineProps<{
    strokes: KanjiStrokes;
    character: string;
    showNumbers: boolean;
    speed: number;
    playKey: number;
    enlarged?: boolean;
    /** The last stroke shown, which is the one being drawn; unset shows the whole kanji. */
    step?: number | null;
  }>();

  const STROKE_SECONDS = 0.55;
  const DRAW_SECONDS = 0.5;

  const playing = ref(false);

  const numbers = computed(() => (props.enlarged ? strokeNumberCentres(props.strokes) : strokeNumberPositions(props.strokes)));
  const stepping = computed(() => props.step != null);
  const reached = (index: number) => props.step == null || index <= props.step;
  const numbered = computed(() => props.showNumbers && !playing.value);
  const coloured = computed(() => numbered.value && !!props.enlarged);

  watch(
    () => props.playKey,
    () => {
      playing.value = true;
    },
    { immediate: props.playKey > 0 }
  );

  watch(
    () => props.strokes,
    () => {
      playing.value = false;
    }
  );

  watch(stepping, (on) => {
    if (on) playing.value = false;
  });

  const drawStyle = (index: number) => {
    if (playing.value) return { animationDelay: `${(index * STROKE_SECONDS) / props.speed}s`, animationDuration: `${DRAW_SECONDS / props.speed}s` };
    return index === props.step ? { animationDuration: `${DRAW_SECONDS / props.speed}s` } : undefined;
  };

  const onStrokeDrawn = (index: number) => {
    if (index === props.strokes.paths.length - 1) playing.value = false;
  };
</script>

<template>
  <svg :viewBox="`0 0 ${WRITING_BOX} ${WRITING_BOX}`" role="img" :aria-label="`Stroke order for ${character}, ${strokes.paths.length} strokes`">
    <KanjiStrokeGrid />

    <g v-if="playing || stepping" class="kanji-strokes text-surface-200 dark:text-surface-700">
      <path v-for="(d, i) in strokes.paths" :key="i" :d="d" />
    </g>

    <g
      :key="playKey"
      class="kanji-strokes"
      :class="numbered && !enlarged ? 'numbered text-surface-400 dark:text-surface-500' : 'text-surface-900 dark:text-surface-0'"
    >
      <path
        v-for="(d, i) in strokes.paths"
        v-show="reached(i)"
        :key="i"
        :d="d"
        pathLength="1"
        :class="[{ 'stroke-draw': playing || i === step }, coloured ? strokeColourClass(i) : undefined]"
        :style="drawStyle(i)"
        @animationend="onStrokeDrawn(i)"
      />
    </g>

    <g
      v-if="numbered"
      class="stroke-numbers"
      :class="enlarged ? 'enlarged stroke-surface-0 dark:stroke-surface-900' : 'text-primary-700 dark:text-primary-300'"
      fill="currentColor"
    >
      <text v-for="p in numbers" v-show="reached(p.index)" :key="p.index" :x="p.x" :y="p.y" :class="enlarged ? strokeColourClass(p.index) : undefined">{{ p.index + 1 }}</text>
    </g>
  </svg>
</template>

<style scoped>
  .numbered {
    stroke-width: 2;
  }

  .stroke-numbers {
    font-family: ui-sans-serif, system-ui, sans-serif;
    font-size: 9px;
    font-weight: 800;
  }

  .stroke-numbers.enlarged {
    font-size: 5.2px;
    font-weight: 700;
  }

  .stroke-numbers.enlarged text {
    text-anchor: middle;
    dominant-baseline: central;
    paint-order: stroke;
    stroke-width: 1.6px;
    stroke-linejoin: round;
  }

  .stroke-draw {
    stroke-dasharray: 1;
    animation: stroke-draw 0.5s linear both;
  }

  @keyframes stroke-draw {
    0% {
      stroke-dashoffset: 1;
      opacity: 0;
    }
    1% {
      opacity: 1;
    }
    100% {
      stroke-dashoffset: 0;
      opacity: 1;
    }
  }

  @media (prefers-reduced-motion: reduce) {
    .stroke-draw {
      animation-duration: 1ms !important;
    }
  }
</style>

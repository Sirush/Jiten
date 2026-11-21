<script setup lang="ts">
  import type { KanjiStrokes } from '~/types';
  import { WRITING_BOX } from '~/utils/kanjiWriting/geometry';
  import { strokeNumberPositions } from '~/utils/kanjiWriting/reference';

  const props = defineProps<{
    strokes: KanjiStrokes;
    character: string;
    showNumbers: boolean;
    speed: number;
    playKey: number;
  }>();

  const STROKE_SECONDS = 0.55;
  const DRAW_SECONDS = 0.5;

  const playing = ref(false);

  const numbers = computed(() => strokeNumberPositions(props.strokes));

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

  const onStrokeDrawn = (index: number) => {
    if (index === props.strokes.paths.length - 1) playing.value = false;
  };
</script>

<template>
  <svg :viewBox="`0 0 ${WRITING_BOX} ${WRITING_BOX}`" role="img" :aria-label="`Stroke order for ${character}, ${strokes.paths.length} strokes`">
    <KanjiStrokeGrid />

    <g v-if="playing" class="kanji-strokes text-surface-200 dark:text-surface-700">
      <path v-for="(d, i) in strokes.paths" :key="i" :d="d" />
    </g>

    <g :key="playKey" class="kanji-strokes text-surface-900 dark:text-surface-0">
      <path
        v-for="(d, i) in strokes.paths"
        :key="i"
        :d="d"
        pathLength="1"
        :class="{ 'stroke-draw': playing }"
        :style="playing ? { animationDelay: `${(i * STROKE_SECONDS) / speed}s`, animationDuration: `${DRAW_SECONDS / speed}s` } : undefined"
        @animationend="onStrokeDrawn(i)"
      />
    </g>

    <g v-if="showNumbers && !playing" class="text-primary-600 dark:text-primary-400" fill="currentColor" font-size="8" font-weight="600">
      <text v-for="p in numbers" :key="p.index" :x="p.x" :y="p.y">{{ p.index + 1 }}</text>
    </g>
  </svg>
</template>

<style scoped>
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

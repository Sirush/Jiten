<script setup lang="ts">
  import { dropTremor, formatPoint, WRITING_BOX, type Point, type Stroke } from '~/utils/kanjiWriting/geometry';

  const props = defineProps<{
    acceptedPaths: string[];
    hint: { path: string; start: Point } | null;
    /** The learner's ink for the accepted strokes, drawn faintly under them; empty to hide it. */
    ownInk: Stroke[];
    /** Strokes kept as drawn, for a kanji that is only checked once finished. */
    freeStrokes: Stroke[];
    disabled: boolean;
  }>();

  const emit = defineEmits<{ stroke: [points: Stroke] }>();

  const REJECTED_FADE_MS = 450;

  const svg = ref<SVGSVGElement | null>(null);
  const rejected = shallowRef<Stroke[]>([]);
  const livePoints = ref('');
  const liveStart = shallowRef<Point | null>(null);
  const liveCount = ref(0);
  let ink: Stroke = [];
  let activePointer: number | null = null;
  let rejectedTimer: ReturnType<typeof setTimeout> | undefined;

  const strokeCount = computed(() => props.acceptedPaths.length + props.freeStrokes.length);

  const locate = (event: PointerEvent): Point => {
    const box = svg.value!.getBoundingClientRect();
    return {
      x: ((event.clientX - box.left) / box.width) * WRITING_BOX,
      y: ((event.clientY - box.top) / box.height) * WRITING_BOX,
    };
  };

  const onPointerDown = (event: PointerEvent) => {
    if (props.disabled || activePointer !== null || (event.pointerType === 'mouse' && event.button !== 0)) return;
    activePointer = event.pointerId;
    const start = locate(event);
    ink = [start];
    liveStart.value = start;
    livePoints.value = formatPoint(start);
    liveCount.value = 1;
    svg.value?.setPointerCapture(event.pointerId);
  };

  /** Appends to the polyline string, so a long stroke costs the same per move as a short one. */
  const onPointerMove = (event: PointerEvent) => {
    if (event.pointerId !== activePointer) return;
    const events = event.getCoalescedEvents?.() ?? [];
    let added = '';
    for (const moved of events.length > 0 ? events : [event]) {
      const point = locate(moved);
      ink.push(point);
      added += ` ${formatPoint(point)}`;
    }
    livePoints.value += added;
    liveCount.value = ink.length;
  };

  const release = (event: PointerEvent, drawn: boolean) => {
    if (event.pointerId !== activePointer) return;
    activePointer = null;
    const points = dropTremor(ink);
    ink = [];
    liveCount.value = 0;
    livePoints.value = '';
    if (drawn && points.length > 0) emit('stroke', points);
  };

  /** Shows a refused stroke for a moment so the learner sees what was read. */
  const showRejected = (stroke: Stroke) => {
    clearTimeout(rejectedTimer);
    rejected.value = [stroke];
    rejectedTimer = setTimeout(() => (rejected.value = []), REJECTED_FADE_MS);
  };

  onBeforeUnmount(() => clearTimeout(rejectedTimer));

  defineExpose({ showRejected });
</script>

<template>
  <svg
    ref="svg"
    :viewBox="`0 0 ${WRITING_BOX} ${WRITING_BOX}`"
    class="writing-canvas block w-full aspect-square rounded-lg border border-surface-300 dark:border-surface-600 bg-surface-0 dark:bg-surface-900"
    :class="disabled ? 'cursor-default' : 'cursor-crosshair'"
    role="img"
    :aria-label="strokeCount === 1 ? 'Drawing area, 1 stroke written' : `Drawing area, ${strokeCount} strokes written`"
    @pointerdown.prevent="onPointerDown"
    @pointermove="onPointerMove"
    @pointerup="release($event, true)"
    @pointercancel="release($event, false)"
  >
    <KanjiStrokeGrid />

    <g v-if="hint" class="kanji-strokes text-surface-400 dark:text-surface-500">
      <path :d="hint.path" />
      <circle :cx="hint.start.x" :cy="hint.start.y" r="3" class="text-primary-500 dark:text-primary-400" fill="currentColor" stroke="none" />
    </g>

    <g v-if="ownInk.length" class="kanji-strokes text-primary-500 dark:text-primary-400" opacity="0.55">
      <KanjiInk :strokes="ownInk" />
    </g>

    <g class="kanji-strokes text-surface-900 dark:text-surface-0">
      <path v-for="(d, i) in acceptedPaths" :key="i" :d="d" />
      <KanjiInk :strokes="freeStrokes" />
      <polyline v-if="liveCount > 1" :points="livePoints" />
      <circle v-else-if="liveCount === 1 && liveStart" :cx="liveStart.x" :cy="liveStart.y" r="1.75" fill="currentColor" stroke="none" />
    </g>

    <g v-if="rejected.length" class="rejected kanji-strokes text-red-600 dark:text-red-400">
      <KanjiInk :strokes="rejected" />
    </g>
  </svg>
</template>

<style scoped>
  .writing-canvas {
    touch-action: none;
    user-select: none;
    -webkit-user-select: none;
  }

  .rejected {
    animation: rejected-fade 450ms ease-out forwards;
  }

  @keyframes rejected-fade {
    0%,
    40% {
      opacity: 1;
    }
    100% {
      opacity: 0;
    }
  }

  @media (prefers-reduced-motion: reduce) {
    .rejected {
      animation: none;
    }
  }
</style>

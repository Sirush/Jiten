<script setup lang="ts">
  import { dropTremor, WRITING_BOX, type Point, type Stroke } from '~/utils/kanjiWriting/geometry';
  import { notePenActivity, touchYieldsToPen } from '~/utils/kanjiWriting/penPriority';

  const props = defineProps<{
    acceptedPaths: string[];
    hint: { path: string; start: Point } | null;
    guidePaths?: string[];
    /** A printed kanji to trace, for one without stroke data. */
    guideGlyph?: string | null;
    /** The learner's ink for the accepted strokes, drawn faintly under them; empty to hide it. */
    ownInk: Stroke[];
    /** Strokes kept as drawn, for a kanji that is only checked once finished. */
    freeStrokes: Stroke[];
    disabled: boolean;
    /** A refused stroke, shown for a moment so the learner sees what was read. */
    rejected?: Stroke | null;
  }>();

  const emit = defineEmits<{ stroke: [points: Stroke] }>();

  const REJECTED_FADE_MS = 450;

  const svg = ref<SVGSVGElement | null>(null);
  const live = ref<{ begin: (point: Point) => void; extend: (points: Point[]) => void; end: () => void } | null>(null);
  const flashed = shallowRef<Stroke[]>([]);
  let ink: Stroke = [];
  let activePointer: number | null = null;
  let activePointerType = '';
  let rejectedTimer: ReturnType<typeof setTimeout> | undefined;
  let box: DOMRect | null = null;

  const strokeCount = computed(() => props.acceptedPaths.length + props.freeStrokes.length);

  const locate = (event: PointerEvent, area: DOMRect): Point => ({
    x: ((event.clientX - area.left) / area.width) * WRITING_BOX,
    y: ((event.clientY - area.top) / area.height) * WRITING_BOX,
  });

  /** Preventing pointerdown keeps the focus on the last button used, which would then take the Enter meant to check the drawing. */
  const releaseFocus = () => {
    if (document.activeElement instanceof HTMLElement) document.activeElement.blur();
  };

  const onPointerDown = (event: PointerEvent) => {
    if (props.disabled || (event.pointerType === 'mouse' && event.button !== 0)) return;
    const pen = event.pointerType === 'pen';
    if (pen) notePenActivity(event.timeStamp);
    else if (event.pointerType === 'touch' && touchYieldsToPen(event.timeStamp)) return;
    if (activePointer !== null) {
      if (!pen || activePointerType !== 'touch') return;
      if (svg.value?.hasPointerCapture(activePointer)) svg.value.releasePointerCapture(activePointer);
      live.value?.end();
    }
    releaseFocus();
    activePointer = event.pointerId;
    activePointerType = event.pointerType;
    box = svg.value!.getBoundingClientRect();
    const start = locate(event, box);
    ink = [start];
    live.value?.begin(start);
    svg.value?.setPointerCapture(event.pointerId);
  };

  const onPointerMove = (event: PointerEvent) => {
    if (event.pointerType === 'pen') notePenActivity(event.timeStamp);
    if (event.pointerId !== activePointer || !box) return;
    const events = event.getCoalescedEvents?.() ?? [];
    const area = box;
    const added = (events.length > 0 ? events : [event]).map((moved) => locate(moved, area));
    ink.push(...added);
    live.value?.extend(added);
  };

  const release = (event: PointerEvent, drawn: boolean) => {
    if (event.pointerId !== activePointer) return;
    activePointer = null;
    box = null;
    const points = dropTremor(ink);
    ink = [];
    live.value?.end();
    if (drawn && points.length > 0) emit('stroke', points);
  };

  watch(
    () => props.rejected,
    (stroke) => {
      if (!stroke) return;
      clearTimeout(rejectedTimer);
      flashed.value = [stroke];
      rejectedTimer = setTimeout(() => (flashed.value = []), REJECTED_FADE_MS);
    }
  );

  onBeforeUnmount(() => clearTimeout(rejectedTimer));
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

    <g v-if="guidePaths?.length" class="kanji-strokes text-surface-300 dark:text-surface-700">
      <path v-for="(d, i) in guidePaths" :key="i" :d="d" />
    </g>

    <KanjiPrintedGlyph v-if="guideGlyph" :character="guideGlyph" class="text-surface-300 dark:text-surface-700" />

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
      <KanjiPracticeLiveStroke ref="live" />
    </g>

    <g v-if="flashed.length" class="rejected kanji-strokes text-red-600 dark:text-red-400">
      <KanjiInk :strokes="flashed" />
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

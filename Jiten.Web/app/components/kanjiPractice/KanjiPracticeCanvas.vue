<script setup lang="ts">
  import { dropTremor, WRITING_BOX, type Point, type Stroke } from '~/utils/kanjiWriting/geometry';

  const props = defineProps<{
    character: string;
    /** Reference paths of the strokes accepted so far. */
    acceptedPaths: string[];
    hintPath: string | null;
    /** The learner's ink for the accepted strokes, drawn faintly under them; empty to hide it. */
    ownInk: Stroke[];
    /** Strokes kept as drawn, for a kanji that is only checked once finished. */
    freeStrokes: Stroke[];
    disabled: boolean;
  }>();

  const emit = defineEmits<{ stroke: [points: Stroke] }>();

  const REJECTED_FADE_MS = 450;

  const svg = ref<SVGSVGElement | null>(null);
  const ink = ref<Stroke>([]);
  const rejected = ref<Stroke | null>(null);
  let activePointer: number | null = null;
  let rejectedTimer: ReturnType<typeof setTimeout> | undefined;

  const strokeCount = computed(() => props.acceptedPaths.length + props.freeStrokes.length);

  const toPoints = (stroke: Stroke) => stroke.map((p) => `${p.x.toFixed(2)},${p.y.toFixed(2)}`).join(' ');

  const hintStart = computed(() => {
    const match = props.hintPath ? /^M\s*(-?[\d.]+)[,\s]+(-?[\d.]+)/i.exec(props.hintPath) : null;
    return match ? { x: Number(match[1]), y: Number(match[2]) } : null;
  });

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
    ink.value = [locate(event)];
    svg.value?.setPointerCapture(event.pointerId);
  };

  const onPointerMove = (event: PointerEvent) => {
    if (event.pointerId !== activePointer) return;
    const events = event.getCoalescedEvents?.() ?? [];
    ink.value = [...ink.value, ...(events.length > 0 ? events : [event]).map(locate)];
  };

  const release = (event: PointerEvent, drawn: boolean) => {
    if (event.pointerId !== activePointer) return;
    activePointer = null;
    const points = dropTremor(ink.value);
    ink.value = [];
    if (drawn && points.length > 0) emit('stroke', points);
  };

  /** Shows a refused stroke for a moment so the learner sees what was read. */
  const showRejected = (stroke: Stroke) => {
    clearTimeout(rejectedTimer);
    rejected.value = stroke;
    rejectedTimer = setTimeout(() => (rejected.value = null), REJECTED_FADE_MS);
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
    <g class="text-surface-200 dark:text-surface-700" stroke="currentColor" stroke-width="0.5" stroke-dasharray="2 2">
      <line x1="54.5" y1="0" x2="54.5" y2="109" />
      <line x1="0" y1="54.5" x2="109" y2="54.5" />
    </g>

    <g v-if="hintPath" class="text-surface-400 dark:text-surface-500">
      <path :d="hintPath" fill="none" stroke="currentColor" stroke-width="3.5" stroke-linecap="round" stroke-linejoin="round" />
      <circle v-if="hintStart" :cx="hintStart.x" :cy="hintStart.y" r="3" class="text-primary-500 dark:text-primary-400" fill="currentColor" />
    </g>

    <g
      v-if="ownInk.length"
      class="text-primary-500 dark:text-primary-400"
      opacity="0.55"
      fill="none"
      stroke="currentColor"
      stroke-width="3.5"
      stroke-linecap="round"
      stroke-linejoin="round"
    >
      <template v-for="(stroke, i) in ownInk" :key="i">
        <polyline v-if="stroke.length > 1" :points="toPoints(stroke)" />
        <circle v-else-if="stroke.length === 1" :cx="stroke[0]!.x" :cy="stroke[0]!.y" r="1.75" fill="currentColor" stroke="none" />
      </template>
    </g>

    <g class="text-surface-900 dark:text-surface-0" fill="none" stroke="currentColor" stroke-width="3.5" stroke-linecap="round" stroke-linejoin="round">
      <path v-for="(d, i) in acceptedPaths" :key="i" :d="d" />
      <template v-for="(stroke, i) in freeStrokes" :key="`free-${i}`">
        <polyline v-if="stroke.length > 1" :points="toPoints(stroke)" />
        <circle v-else-if="stroke.length === 1" :cx="stroke[0]!.x" :cy="stroke[0]!.y" r="1.75" fill="currentColor" stroke="none" />
      </template>
      <polyline v-if="ink.length > 1" :points="toPoints(ink)" />
      <circle v-else-if="ink.length === 1" :cx="ink[0]!.x" :cy="ink[0]!.y" r="1.75" fill="currentColor" stroke="none" />
    </g>

    <g
      v-if="rejected"
      class="rejected text-red-600 dark:text-red-400"
      fill="none"
      stroke="currentColor"
      stroke-width="3.5"
      stroke-linecap="round"
      stroke-linejoin="round"
    >
      <polyline v-if="rejected.length > 1" :points="toPoints(rejected)" />
      <circle v-else :cx="rejected[0]!.x" :cy="rejected[0]!.y" r="1.75" fill="currentColor" stroke="none" />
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

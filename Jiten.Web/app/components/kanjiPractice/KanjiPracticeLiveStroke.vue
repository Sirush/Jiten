<script setup lang="ts">
  import { formatPoint, type Point } from '~/utils/kanjiWriting/geometry';

  const points = ref('');
  const start = shallowRef<Point | null>(null);
  const count = ref(0);

  const begin = (point: Point) => {
    start.value = point;
    points.value = formatPoint(point);
    count.value = 1;
  };

  /** Appends to the polyline string, so a long stroke costs the same per move as a short one. */
  const extend = (added: Point[]) => {
    points.value += added.map((p) => ` ${formatPoint(p)}`).join('');
    count.value += added.length;
  };

  const end = () => {
    count.value = 0;
    points.value = '';
  };

  defineExpose({ begin, extend, end });
</script>

<template>
  <polyline v-if="count > 1" :points="points" />
  <circle v-else-if="count === 1 && start" :cx="start.x" :cy="start.y" r="1.75" fill="currentColor" stroke="none" />
</template>

<script setup lang="ts">
  import { WRITING_BOX } from '~/utils/kanjiWriting/geometry';

  defineProps<{ coarse?: boolean }>();

  const MIDDLE = WRITING_BOX / 2;
</script>

<template>
  <g class="text-surface-200 dark:text-surface-700" stroke="currentColor" :stroke-width="coarse ? 0.75 : 0.5" :stroke-dasharray="coarse ? '3 3' : '2 2'">
    <line :x1="MIDDLE" y1="0" :x2="MIDDLE" :y2="WRITING_BOX" />
    <line x1="0" :y1="MIDDLE" :x2="WRITING_BOX" :y2="MIDDLE" />
  </g>
</template>

<script setup lang="ts">
  import { COMPACT_FILL_CLASS, studyCardFrameClass, studyFrontClass } from '~/utils/studyScreen';

  const { compact } = useStudyScreen();
</script>

<template>
  <div class="w-full mx-auto" :class="compact && COMPACT_FILL_CLASS">
    <div
      class="bg-surface-0 dark:bg-transparent"
      :class="[studyCardFrameClass(compact), compact && COMPACT_FILL_CLASS]"
      role="status"
      aria-label="Loading the card"
    >
      <div :class="[studyFrontClass(compact), { 'mt-9': !compact }]" />
    </div>
  </div>
</template>

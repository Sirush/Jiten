<template>
  <div
    class="draw-placeholder aspect-square animate-pulse rounded-lg bg-surface-100 dark:bg-surface-800 motion-reduce:animate-none"
    role="status"
    aria-label="Loading the drawing area"
  />
  <div class="h-[4.75rem] sm:h-[4.25rem]" />
</template>

<style scoped>
  .draw-placeholder {
    width: var(--srs-draw-width);
    margin-inline: auto;
  }
</style>

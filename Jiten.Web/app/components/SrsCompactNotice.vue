<script setup lang="ts">
  const emit = defineEmits<{ keep: []; switchBack: [] }>();
</script>

<template>
  <div
    role="region"
    aria-label="Study screen layout"
    class="flex w-full flex-wrap items-center justify-between gap-x-4 gap-y-1 border-b border-surface-200 bg-surface-100 px-4 py-1.5 text-sm text-surface-700 dark:border-surface-700 dark:bg-surface-800 dark:text-surface-200 md:mt-3 md:rounded-lg md:border"
  >
    <p class="m-0">The study screen is now more compact.</p>
    <div class="flex gap-2 max-md:-ml-3">
      <Button label="Keep" size="small" text class="min-h-11" aria-label="Keep the compact layout" @click="emit('keep')" />
      <Button
        label="Switch back"
        size="small"
        text
        severity="secondary"
        class="min-h-11"
        aria-label="Switch back to the previous layout"
        @click="emit('switchBack')"
      />
    </div>
  </div>
</template>

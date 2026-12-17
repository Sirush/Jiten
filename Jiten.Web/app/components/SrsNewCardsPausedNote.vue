<script setup lang="ts">
  defineProps<{ text: string }>();
</script>

<template>
  <div
    class="flex items-center gap-1.5 border-t border-surface-200 px-3 py-2 text-xs text-gray-600 dark:border-surface-700 dark:text-gray-300 md:px-4"
  >
    <Icon name="material-symbols:pause-circle-outline" size="1rem" class="shrink-0 text-amber-500 dark:text-amber-400" />
    {{ text }}
  </div>
</template>

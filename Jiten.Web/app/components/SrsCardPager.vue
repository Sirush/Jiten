<script setup lang="ts">
  defineProps<{ page: number; totalPages: number; start: number; end: number; total: string }>();

  const emit = defineEmits<{ previous: []; next: [] }>();
</script>

<template>
  <div v-if="totalPages > 1" class="flex items-center justify-between mt-4 px-1">
    <span class="text-sm text-surface-500 dark:text-surface-400">{{ start }}&ndash;{{ end }} of {{ total }}</span>
    <div class="flex gap-1">
      <Button icon="pi pi-chevron-left" aria-label="Previous page" severity="secondary" text size="small" :disabled="page <= 1" @click="emit('previous')" />
      <span class="flex items-center px-2 text-sm text-surface-500 dark:text-surface-400 tabular-nums">{{ page }} / {{ totalPages }}</span>
      <Button icon="pi pi-chevron-right" aria-label="Next page" severity="secondary" text size="small" :disabled="page >= totalPages" @click="emit('next')" />
    </div>
  </div>
</template>

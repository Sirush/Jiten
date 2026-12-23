<script setup lang="ts">
  defineProps<{ length: number; maxLength: number }>();
</script>

<template>
  <div class="flex flex-wrap items-center justify-between gap-x-3 gap-y-1 text-xs">
    <div>
      Formatting:
      <code class="rounded bg-surface-100 px-1 dark:bg-surface-800">**bold**</code>
      <code class="ml-1 rounded bg-surface-100 px-1 dark:bg-surface-800">*italic*</code>
      <code class="ml-1 rounded bg-surface-100 px-1 dark:bg-surface-800">- list</code>
    </div>
    <span class="tabular-nums">{{ length }}/{{ maxLength }}</span>
  </div>
</template>

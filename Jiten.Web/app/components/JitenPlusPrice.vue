<script setup lang="ts">
  defineProps<{ cents: number | undefined }>();
</script>

<template>
  <span v-if="cents !== undefined">€{{ formatPriceCents(cents) }}</span>
  <span v-else class="inline-block h-[0.8em] w-[2.5ch] animate-pulse rounded bg-gray-200 dark:bg-gray-700" aria-hidden="true" />
</template>

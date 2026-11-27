<script setup lang="ts">
  defineProps<{ labelWidth: string; labelHeight: string }>();
</script>

<template>
  <div class="flex flex-col gap-2">
    <div
      v-for="i in 8"
      :key="i"
      class="flex items-center gap-3 p-3 rounded-lg bg-surface-0 dark:bg-surface-900 border border-surface-200 dark:border-surface-700"
    >
      <Skeleton width="1.25rem" height="1.25rem" border-radius="2px" />
      <Skeleton :width="labelWidth" :height="labelHeight" />
      <div class="flex-1" />
      <Skeleton width="4rem" height="1rem" />
      <Skeleton width="3.5rem" height="1.5rem" border-radius="6px" />
      <Skeleton width="1.5rem" height="1.5rem" shape="circle" />
    </div>
  </div>
</template>

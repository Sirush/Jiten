<script setup lang="ts">
  defineProps<{ title: string; summary: string }>();

  const open = ref(false);
  const panelId = useId();
</script>

<template>
  <div>
    <button
      type="button"
      class="flex w-full cursor-pointer items-center gap-3 rounded px-1 py-3 text-left row-hover focus-visible:outline-2 focus-visible:outline-primary-500"
      :aria-expanded="open"
      :aria-controls="panelId"
      @click="open = !open"
    >
      <span class="min-w-0 flex-1">
        <span class="block text-sm font-medium">{{ title }}</span>
        <span class="block text-xs text-gray-600 dark:text-gray-300">{{ summary }}</span>
      </span>
      <i class="pi shrink-0 text-xs text-surface-500 dark:text-surface-400" :class="open ? 'pi-chevron-up' : 'pi-chevron-down'" />
    </button>
    <div v-show="open" :id="panelId" class="flex flex-col gap-5 px-1 pt-1 pb-4">
      <slot />
    </div>
  </div>
</template>

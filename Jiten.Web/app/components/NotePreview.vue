<script setup lang="ts">
  const props = defineProps<{ text: string }>();
  const html = computed(() => parseCustomMeaningHtml(props.text));
</script>

<template>
  <div v-if="text.trim()">
    <p class="m-0 mb-1 text-xs text-surface-500 dark:text-surface-400">Preview</p>
    <div
      class="break-words rounded-r border-l-4 border-primary-500 bg-primary-50 py-2 pl-3 text-sm max-md:max-h-24 max-md:overflow-y-auto dark:bg-primary-950/40"
      v-html="html"
    />
  </div>
</template>

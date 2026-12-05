<script setup lang="ts">
  const props = defineProps<{ title: string; keywords?: string }>();

  const visible = useSettingsSearchGroup(
    () => [props.title, props.keywords],
    () => null
  );
</script>

<template>
  <div v-show="visible">
    <h4 class="mb-3 border-b border-surface-200 pb-1 text-sm font-semibold dark:border-surface-700">{{ title }}</h4>
    <slot />
  </div>
</template>

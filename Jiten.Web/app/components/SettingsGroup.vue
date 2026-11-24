<script setup lang="ts">
  const props = defineProps<{ title: string; inline?: boolean; keywords?: string }>();

  const visible = useSettingsSearchGroup(
    () => [props.title, props.keywords],
    () => null
  );
</script>

<template>
  <section v-show="visible" class="settings-section" :class="{ 'settings-section--inline': inline }" :aria-label="title">
    <h2 class="font-bold" :class="inline ? 'text-lg' : 'text-xl'">{{ title }}</h2>
    <div class="mt-3.5 flex flex-col" :class="inline ? 'gap-5 divide-y divide-surface-200 dark:divide-surface-700 [&>*:not(:first-child)]:pt-5' : 'gap-4'">
      <slot />
    </div>
  </section>
</template>

<style>
  .settings-section.settings-section--inline {
    scroll-margin-top: 3.5rem;
  }
</style>

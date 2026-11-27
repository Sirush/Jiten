<script setup lang="ts">
  const props = defineProps<{ title?: string; description?: string; inline?: boolean; keywords?: string }>();

  const visible = useSettingsSearchGroup(
    () => [props.title, props.keywords],
    () => props.description
  );
</script>

<template>
  <section v-if="inline" v-show="visible">
    <h3 v-if="title" class="text-base font-semibold">{{ title }}</h3>
    <p v-if="description" class="mt-1 text-sm text-surface-600 dark:text-surface-400">{{ description }}</p>
    <div class="flex flex-col gap-4" :class="{ 'mt-3': title }">
      <slot />
    </div>
  </section>
  <SettingsListItem v-else v-show="visible" :title="title" :description="description" class="settings-section">
    <template v-if="$slots.action" #action>
      <slot name="action" />
    </template>
    <template v-if="$slots.default" #default>
      <div class="flex flex-col gap-4">
        <slot />
      </div>
    </template>
  </SettingsListItem>
</template>

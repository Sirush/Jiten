<script setup lang="ts">
  import type { StudyCardMenuItem } from '~/utils/studyCard';

  defineProps<{ items: StudyCardMenuItem[] }>();
  const emit = defineEmits<{ select: [] }>();

  const itemClass =
    'flex min-h-11 w-full cursor-pointer items-center gap-2 rounded px-3 py-1.5 text-left text-sm text-surface-700 transition-colors hover:bg-surface-100 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary-500 dark:text-surface-200 dark:hover:bg-surface-700 md:min-h-9';

  function run(item: StudyCardMenuItem) {
    emit('select');
    item.run?.();
  }
</script>

<template>
  <template v-for="item in items" :key="item.key">
    <NuxtLink v-if="item.to" :to="item.to" target="_blank" data-full-page :class="itemClass" class="!text-inherit !no-underline" @click="emit('select')">
      <Icon :name="item.icon" size="16" class="shrink-0" />
      {{ item.label }}
    </NuxtLink>
    <button v-else type="button" :disabled="item.disabled" :class="itemClass" class="disabled:opacity-60" @click.stop="run(item)">
      <Icon :name="item.icon" size="16" class="shrink-0" />
      {{ item.label }}
    </button>
  </template>
</template>

<script setup lang="ts">
  import type { KanjiWritingPrompt } from '~/types';

  defineProps<{
    prompt: KanjiWritingPrompt;
    /** Gives both labels one width, for readings stacked in a column. */
    aligned?: boolean;
  }>();
</script>

<template>
  <dl class="m-0 text-sm text-surface-700 dark:text-surface-200">
    <template v-for="row in [{ label: 'On', readings: prompt.onReadings }, { label: 'Kun', readings: prompt.kunReadings }]" :key="row.label">
      <div v-if="row.readings.length" class="flex gap-1.5">
        <dt class="text-surface-600 dark:text-surface-300" :class="{ 'w-8 shrink-0': aligned }">{{ row.label }}</dt>
        <dd class="m-0" lang="ja">{{ row.readings.join('、') }}</dd>
      </div>
    </template>
  </dl>
</template>

<script setup lang="ts">
  import type { KanjiWritingPrompt } from '~/types';
  import { displayReadings, shortReadings } from '~/utils/kanjiReadings';

  const props = defineProps<{
    prompt: Pick<KanjiWritingPrompt, 'onReadings' | 'kunReadings'>;
    /** Gives both labels one width, for readings stacked in a column. */
    aligned?: boolean;
    /** Most readings to list per row. */
    max?: number;
  }>();

  const listed = (readings: string[]) => (props.max ? shortReadings(readings, props.max) : displayReadings(readings));
  const rows = computed(() =>
    [
      { label: 'On', readings: listed(props.prompt.onReadings) },
      { label: 'Kun', readings: listed(props.prompt.kunReadings) },
    ].filter((row) => row.readings.length > 0)
  );
</script>

<template>
  <dl class="m-0 text-sm text-surface-700 dark:text-surface-200">
    <div v-for="row in rows" :key="row.label" class="flex gap-1.5">
      <dt class="text-surface-600 dark:text-surface-300" :class="{ 'w-8 shrink-0': aligned }">{{ row.label }}</dt>
      <dd class="m-0" lang="ja">
        <template v-for="(reading, i) in row.readings" :key="i"><KanjiReadingText :reading="reading" class="whitespace-nowrap" />{{ i < row.readings.length - 1 ? '、' : '' }}</template>
      </dd>
    </div>
  </dl>
</template>

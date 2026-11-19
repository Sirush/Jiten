<script setup lang="ts">
  import { countOutcomes, itemOutcome, type ItemResult, type WritingOutcome } from '~/utils/kanjiWriting/session';

  const props = defineProps<{ results: ItemResult[] }>();
  const emit = defineEmits<{ retry: []; restart: [] }>();

  const TILES: Record<WritingOutcome, { label: string; icon: string; cls: string }> = {
    perfect: { label: 'Perfect', icon: 'pi pi-check-circle', cls: 'border-green-600 text-green-800 dark:border-green-500 dark:text-green-300' },
    pass: { label: 'Pass', icon: 'pi pi-check', cls: 'border-amber-600 text-amber-800 dark:border-amber-500 dark:text-amber-300' },
    fail: { label: 'Fail', icon: 'pi pi-times', cls: 'border-red-600 text-red-800 dark:border-red-500 dark:text-red-300' },
  };
  const ORDER: WritingOutcome[] = ['perfect', 'pass', 'fail'];

  const counts = computed(() => countOutcomes(props.results));
  const tiles = computed(() =>
    props.results.map((result) => {
      const outcome = itemOutcome(result);
      return { key: result.item.key, text: result.item.word?.text ?? result.item.boxes.map((b) => b.character).join(''), outcome };
    })
  );
</script>

<template>
  <div class="flex flex-col gap-5">
    <div>
      <h2 class="m-0 text-xl font-semibold">Set complete</h2>
      <p class="m-0 text-sm text-surface-600 dark:text-surface-300">{{ counts.perfect + counts.pass }} of {{ results.length }} written correctly</p>
    </div>

    <dl class="m-0 flex flex-wrap gap-x-6 gap-y-1">
      <div v-for="outcome in ORDER" :key="outcome" class="flex items-baseline gap-2">
        <dt><KanjiPracticeOutcome :outcome="outcome" /></dt>
        <dd class="m-0 tabular-nums">{{ counts[outcome] }}</dd>
      </div>
    </dl>

    <ul class="m-0 flex list-none flex-wrap gap-1.5 p-0">
      <li
        v-for="tile in tiles"
        :key="tile.key"
        class="flex min-h-11 min-w-11 items-center justify-center gap-1.5 rounded-md border-2 px-2 text-xl"
        :class="TILES[tile.outcome].cls"
        :title="TILES[tile.outcome].label"
      >
        <i :class="TILES[tile.outcome].icon" class="text-xs" aria-hidden="true" />
        <span lang="ja">{{ tile.text }}</span>
        <span class="sr-only">, {{ TILES[tile.outcome].label }}</span>
      </li>
    </ul>

    <div class="flex flex-wrap gap-2">
      <Button v-if="counts.fail > 0" label="Retry Missed" icon="pi pi-replay" @click="emit('retry')" />
      <Button label="New Set" icon="pi pi-plus" :severity="counts.fail > 0 ? 'secondary' : undefined" :outlined="counts.fail > 0" @click="emit('restart')" />
    </div>
  </div>
</template>

<script setup lang="ts">
  import type { WritingKanjiLookup } from '~/composables/useKanjiPracticeSet';
  import { itemOutcome, worstOutcome, type ItemResult } from '~/utils/kanjiWriting/session';

  const props = defineProps<{
    result: ItemResult;
    kanji: WritingKanjiLookup;
  }>();

  const emit = defineEmits<{ override: [overridden: boolean]; practice: [character: string] }>();

  const failed = computed(() => worstOutcome(props.result.boxes.map((b) => b.outcome)) === 'fail');
</script>

<template>
  <div class="flex flex-col gap-3">
    <div class="flex min-h-9 items-center justify-between gap-2">
      <KanjiPracticeOutcome :outcome="itemOutcome(result)" class="text-lg" />
      <Button
        v-if="failed"
        :label="result.overridden ? 'Undo' : 'I Wrote It Correctly'"
        :icon="result.overridden ? 'pi pi-undo' : undefined"
        size="small"
        severity="secondary"
        outlined
        @click="emit('override', !result.overridden)"
      />
    </div>

    <ul class="m-0 flex list-none flex-col gap-3 p-0">
      <li v-for="(box, i) in result.boxes" :key="i" class="flex flex-col gap-2">
        <KanjiPracticeComparison
          :box="box"
          :reference="kanji.get(box.character)?.prompt.reference"
          :show-outcome="result.boxes.length > 1"
          kanji-page-link
        />

        <div v-if="box.outcome === 'fail'">
          <Button label="Practice This Kanji" icon="pi pi-pencil" size="small" severity="secondary" outlined class="max-sm:min-h-11" @click="emit('practice', box.character)" />
        </div>
      </li>
    </ul>
  </div>
</template>

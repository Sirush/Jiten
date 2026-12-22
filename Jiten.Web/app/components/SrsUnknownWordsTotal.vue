<script setup lang="ts">
  import { StudyDeckType } from '~/types';
  import { useSrsStore } from '~/stores/srsStore';
  import { formatNumber } from '~/utils/formatNumber';
  import { pluralise } from '~/utils/pluralise';
  import { studyTimeEstimate } from '~/utils/studyTimeEstimate';

  const props = defineProps<{ ready: boolean }>();

  const { $api } = useNuxtApp();
  const srsStore = useSrsStore();

  const unknownWords = ref<number | null>(null);
  const hasSeveralWordDecks = computed(() => srsStore.activeDecks.filter((d) => d.deckType !== StudyDeckType.KanjiDynamic).length > 1);

  let latestRequest = 0;

  async function fetchTotal() {
    const request = ++latestRequest;
    const result = await $api<{ unknownWords: number }>('srs/study-decks/unknown-words').catch(() => null);
    if (request === latestRequest) unknownWords.value = result?.unknownWords ?? null;
  }

  watch(
    [() => props.ready, hasSeveralWordDecks, () => srsStore.studyDecksRevision],
    ([ready, several]) => {
      if (ready && several) fetchTotal();
    },
    { immediate: true }
  );

  const newCardsPerDay = computed(() => srsStore.studySettings.newCardsPerDay);
  const estimate = computed(() => studyTimeEstimate(unknownWords.value ?? 0, newCardsPerDay.value));
</script>

<template>
  <div
    v-if="hasSeveralWordDecks"
    class="flex flex-wrap items-baseline gap-x-3 min-h-4 text-xs text-gray-500 dark:text-gray-400"
    :class="{ invisible: unknownWords === null }"
  >
    <Tooltip content="Each word is counted once, even when several decks contain it." placement="top">
      <span>
        <span class="font-semibold text-gray-700 dark:text-gray-300 tabular-nums">{{ formatNumber(unknownWords ?? 0) }}</span>
        unknown {{ pluralise(unknownWords ?? 0, 'word') }} in active decks
      </span>
    </Tooltip>
    <span v-if="estimate">About {{ estimate }} at {{ formatNumber(newCardsPerDay) }} new {{ pluralise(newCardsPerDay, 'word') }} per day</span>
  </div>
</template>

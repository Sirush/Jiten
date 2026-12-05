<script setup lang="ts">
  import { FsrsState, type ReviewHistoryDto } from '~/types';
  import { stripRuby } from '~/utils/stripRuby';
  import type { Word } from '~/types/types';
  import { useSrsStore } from '~/stores/srsStore';
  import { cardIsLeech } from '~/utils/leech';

  definePageMeta({ middleware: ['auth'] });

  const route = useRoute();
  const wordId = Number(route.params.wordId) || 0;
  const readingIndex = Number(route.params.readingIndex) || 0;

  const srsStore = useSrsStore();
  onMounted(() => srsStore.fetchSettings());

  const { data: wordData } = await useApiFetch<Word>(`vocabulary/${wordId}/${readingIndex}/info`);
  const { data, pending } = await useApiFetch<ReviewHistoryDto>(`srs/review-history/${wordId}/${readingIndex}`);

  const isLeech = computed(() => !!data.value?.card && cardIsLeech(data.value.card, srsStore.studySettings.leechThreshold));

  const title = computed(() => {
    if (wordData.value?.mainReading?.text) return stripRuby(wordData.value.mainReading.text);
    return 'Word';
  });

  useHead(() => ({
    title: `Review History - ${title.value}`,
  }));

  const stateLabel = computed(() => {
    if (!data.value?.card) return '';
    const map: Record<number, string> = {
      [FsrsState.Learning]: 'Learning',
      [FsrsState.Review]: 'Review',
      [FsrsState.Relearning]: 'Relearning',
      [FsrsState.Blacklisted]: 'Blacklisted',
      [FsrsState.Mastered]: 'Mastered',
      [FsrsState.Suspended]: 'Suspended',
    };
    return map[data.value.card.state] ?? 'Unknown';
  });

  const stateColor = computed(() => {
    if (!data.value?.card) return '';
    const map: Record<number, string> = {
      [FsrsState.Learning]: 'text-blue-500',
      [FsrsState.Review]: 'text-green-500',
      [FsrsState.Relearning]: 'text-orange-500',
      [FsrsState.Blacklisted]: 'text-gray-500 dark:text-gray-400',
      [FsrsState.Mastered]: 'text-green-600',
      [FsrsState.Suspended]: 'text-gray-400',
    };
    return map[data.value.card.state] ?? '';
  });
</script>

<template>
  <div class="max-w-2xl mx-auto px-4 py-6">
    <div class="mb-4">
      <NuxtLink :to="`/vocabulary/${wordId}/${readingIndex}`" class="text-sm text-primary hover:underline">
        <i class="pi pi-arrow-left text-xs mr-1" />
        {{ title }}
      </NuxtLink>
    </div>

    <h1 class="text-2xl font-bold mb-6">Review History</h1>

    <div v-if="pending" class="flex justify-center py-12">
      <i class="pi pi-spin pi-spinner text-2xl text-surface-400" />
    </div>

    <SrsReviewHistoryPanel
      v-else-if="data"
      :history="data"
      :state-label="stateLabel"
      :state-class="stateColor"
      :leech="isLeech"
      leech-hint="This card is a leech — it keeps lapsing. Consider suspending it or attaching a mnemonic or custom meaning."
      variant="page"
    />
  </div>
</template>

<script setup lang="ts">
  import { useRoute, useRouter } from 'vue-router';
  import { stripRuby } from '~/utils/stripRuby';
  import type { Word } from '~/types/types';

  definePageMeta({
    key: (route) => `vocab-${route.params.wordId}`,
    validate: (route) => /^\d+$/.test(String(route.params.wordId)) && /^\d+$/.test(String(route.params.readingIndex)),
  });

  const route = useRoute();
  const router = useRouter();

  const wordId = Number(route.params.wordId) || 0;
  /** Keeps its value once the route points elsewhere; this page stays mounted until the next one has loaded. */
  const readingIndex = computed<number>((previous) =>
    Number(route.params.wordId) === wordId ? Number(route.params.readingIndex) || 0 : (previous ?? 0)
  );

  const initialUrl = `vocabulary/${wordId}/${readingIndex.value}/info`;
  const { data: wordData, ready: wordReady } = await useApiFetch<Word>(initialUrl, {
    key: `page-vocab-title-${wordId}-${readingIndex.value}`,
  });

  const mainReadingText = ref(wordData.value?.mainReading?.text ?? '');

  const onMainReadingTextChanged = (text: string) => {
    mainReadingText.value = text;
  };

  const title = computed(() => {
    const reading = mainReadingText.value || wordData.value?.mainReading?.text;
    if (reading) return stripRuby(reading);
    return 'Word';
  });

  const onReadingSelected = (newIndex: number) => {
    router.replace({ path: `/vocabulary/${wordId}/${newIndex}` });
  };

  useHead(() => {
    return {
      title: `${title.value}`,
      meta: [
        {
          name: 'description',
          content: `Detail for the word ${title.value}`,
        },
      ],
    };
  });

  if (import.meta.server) {
    // Wait for the fetch to settle so the eager snapshot isn't empty (the wrapper's `await`
    // above doesn't block on the request).
    await wordReady;
    const w = wordData.value;
    defineOgImage(
      'VocabularyWordOgImage',
      {
        text: w?.mainReading?.text ?? '',
        frequencyRank: w?.mainReading?.frequencyRank,
        partsOfSpeech: w?.partsOfSpeech,
        meanings: w?.definitions?.[0]?.meanings,
        usedInMediaAmount: w?.mainReading?.usedInMediaAmount,
      },
      // Never cache a placeholder render if the SSR data fetch failed (e.g. transient rate limit).
      w ? {} : { cacheMaxAgeSeconds: 0 }
    );
  }
</script>

<template>
  <div class="flex flex-col gap-2">
    <ClientOnly>
      <WordListContextBar :word-id="wordId" :reading-index="readingIndex" />
    </ClientOnly>
    <VocabularyDetail
      :word-id="wordId"
      :reading-index="readingIndex"
      guest-study-action
      @reading-selected="onReadingSelected"
      @main-reading-text-changed="onMainReadingTextChanged"
    />
  </div>
</template>

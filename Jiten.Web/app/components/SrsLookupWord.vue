<script setup lang="ts">
  import type { KnownState, Word } from '~/types';
  import { headwordSizeClass } from '~/utils/headwordSizeClass';
  import { knownStateTextClass } from '~/utils/knownStateStyle';
  import { stripRubyMarkup } from '~/utils/stripRubyMarkup';
  import { knownStateLabel } from '~/utils/studyLookup';

  const props = defineProps<{ word: Word; knownStates: KnownState[] | null; frequencyRank: number }>();

  const MAX_DEFINITIONS = 4;

  const convertToRuby = useConvertToRuby();
  const wordRankLabel = useWordRankLabel();
  const store = useJitenStore();

  const reading = computed(() => props.word.mainReading.text);
  const showsPitch = computed(() => props.word.pitchAccents?.length > 0 && store.pitchAccentDisplay !== 'hidden');
  const drawsPitch = computed(() => showsPitch.value && store.pitchAccentDisplay !== 'number');
</script>

<template>
  <div class="flex flex-col gap-5">
    <div>
      <div class="flex items-end justify-between gap-3">
        <p
          class="m-0 min-w-0 break-words font-medium leading-relaxed"
          :class="headwordSizeClass(reading, false, 'lg')"
          lang="ja"
          v-html="convertToRuby(reading, true)"
        />
        <TtsButton
          :text="stripRubyMarkup(reading)"
          :word-id="word.wordId"
          :reading-index="word.mainReading.readingIndex"
          size="md"
          class="h-11 w-11 shrink-0"
          aria-label="Play word audio"
        />
      </div>
      <div class="mt-1 flex flex-wrap items-center gap-x-4 gap-y-1 text-sm text-surface-600 dark:text-surface-400">
        <span v-if="knownStates" class="inline-flex items-center gap-1.5 text-surface-900 dark:text-surface-0">
          <span class="h-2 w-2 rounded-full bg-current" :class="knownStateTextClass(knownStates)" aria-hidden="true" />
          {{ knownStateLabel(knownStates) }}
        </span>
        <span v-if="wordRankLabel(frequencyRank)">{{ wordRankLabel(frequencyRank) }}</span>
      </div>
      <div v-if="showsPitch" class="mt-1" :class="{ 'min-h-18 overflow-x-auto': drawsPitch }">
        <PitchAccentView :reading="reading" :accents="word.pitchAccents" />
      </div>
    </div>

    <section>
      <h3 class="mb-1 text-sm text-surface-600 dark:text-surface-400">Meanings</h3>
      <VocabularyDefinitions
        :definitions="word.definitions"
        :is-compact="false"
        :current-reading-index="word.mainReading.readingIndex"
        :readings="word.alternativeReadings"
        :max-definitions="MAX_DEFINITIONS"
        :word-id="word.wordId"
        plain-tags
      />
    </section>

    <WordComposition v-if="word.composedOf?.length" :components="word.composedOf" dense />
    <KanjiBreakdown :word-id="word.wordId" :reading-index="word.mainReading.readingIndex" dense />
  </div>
</template>

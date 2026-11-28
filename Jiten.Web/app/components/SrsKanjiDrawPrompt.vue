<script setup lang="ts">
  import type { KanjiCardContentDto, KanjiDrawSentenceState, KanjiWritingWord } from '~/types';
  import { DEFAULT_KEYBINDS, displayKeyName } from '~/composables/useStudyKeyboard';
  import { useSrsStore } from '~/stores/srsStore';
  import { blankedWord } from '~/utils/srsKanjiStyles';

  const props = defineProps<{
    kanji: KanjiCardContentDto;
    exampleWord: KanjiWritingWord | null;
    /** Null when the prompt is the word. */
    drawSentence: KanjiDrawSentenceState | null;
  }>();

  const emit = defineEmits<{ reroll: [] }>();

  const srsStore = useSrsStore();
  const rerollKey = computed(() => displayKeyName(srsStore.studySettings.keybinds?.replayAudio ?? DEFAULT_KEYBINDS.replayAudio));

  const MAX_MEANINGS = 4;
  const MAX_READINGS = 4;
  const { meaningsOf } = useKanjiKeywords();
  const meanings = computed(() => meaningsOf(props.kanji.character, props.kanji.meanings).slice(0, MAX_MEANINGS));
  const sentence = computed(() => props.drawSentence?.sentence ?? null);
  const word = computed(() => sentence.value?.word ?? props.exampleWord);
  const segments = computed(() => (word.value ? blankedWord(word.value.text, props.kanji.character) : []));
</script>

<template>
  <div class="flex w-full flex-col items-center gap-1 text-center">
    <template v-if="drawSentence?.pending">
      <div
        class="flex min-h-[3.25rem] w-full items-center justify-center sm:min-h-[3.75rem]"
        role="status"
        aria-label="Loading the sentence"
      >
        <div class="h-5 w-3/4 animate-pulse rounded bg-surface-100 motion-reduce:animate-none dark:bg-surface-800" />
      </div>
      <div class="min-h-8" />
    </template>

    <template v-else>
      <KanjiPracticeSentenceRow
        v-if="sentence"
        class="min-h-[3.25rem] items-center sm:min-h-[3.75rem]"
        :sentence="sentence"
        :answer-shown="false"
        :can-reroll="!!drawSentence?.canReroll"
        :rerolling="drawSentence?.rerolling"
        :reroll-tooltip="`Show another sentence (${rerollKey})`"
        @reroll="emit('reroll')"
      />
      <template v-else>
        <p v-if="meanings.length" class="m-0 text-lg md:text-2xl font-medium text-surface-800 dark:text-surface-100 break-words">
          {{ meanings.join(', ') }}
        </p>
        <KanjiPracticeReadings :prompt="kanji" :max="MAX_READINGS" class="flex flex-wrap justify-center gap-x-4 gap-y-0.5" />
      </template>

      <div class="flex min-h-8 max-w-full items-center justify-center gap-x-3 text-surface-700 dark:text-surface-200">
        <template v-if="word">
          <span class="inline-flex shrink-0 items-center text-xl font-medium" lang="ja">
            <template v-for="(segment, i) in segments" :key="i">
              <span
                v-if="segment.blank"
                class="mx-0.5 inline-block h-[1em] w-[1em] rounded border-2 border-dashed border-surface-500 dark:border-surface-400"
                role="img"
                aria-label="Kanji to draw"
              />
              <span v-else>{{ segment.text }}</span>
            </template>
          </span>
          <span class="shrink-0 text-base" lang="ja">{{ word.reading }}</span>
          <TtsButton
            :text="word.text"
            :word-id="word.wordId"
            :reading-index="word.readingIndex"
            size="md"
            class="-mx-2.5 -my-1.5 shrink-0 p-3.5"
            aria-label="Play word audio"
          />
          <span v-if="word.gloss" class="min-w-0 truncate text-sm text-surface-600 dark:text-surface-300">{{ word.gloss }}</span>
        </template>
      </div>
    </template>
  </div>
</template>

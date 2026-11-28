<script setup lang="ts">
  import type { KanjiWritingPrompt, KanjiWritingSentence } from '~/types';
  import type { Stroke } from '~/utils/kanjiWriting/geometry';
  import { wordSegments, type WritingItem } from '~/utils/kanjiWriting/session';

  const props = defineProps<{
    item: WritingItem;
    /** Reference data of the item's first kanji, for a prompt made of meanings and readings. */
    prompt: KanjiWritingPrompt;
    /** Box being written; -1 once the item is finished. */
    activeBox: number;
    inks: (Stroke[] | undefined)[];
    answerShown: boolean;
    sentence: KanjiWritingSentence | null;
    canReroll: boolean;
    rerolling: boolean;
    /** Paper mode writes nothing on screen, so there is no ink to show per box. */
    thumbnails: boolean;
  }>();

  const emit = defineEmits<{ reroll: []; reopen: [box: number] }>();

  const { meaningsOf } = useKanjiKeywords();
  const segments = computed(() => wordSegments(props.item));
  const boxLabel = (box: number) => (props.answerShown ? props.item.boxes[box]!.character : box === props.activeBox ? 'Kanji to write now' : 'Kanji to write');
  const canReopen = (box: number) => !!props.inks[box] && box !== props.activeBox;
</script>

<template>
  <div class="flex flex-col items-center gap-1 text-center">
    <template v-if="item.word">
      <KanjiPracticeSentenceRow
        v-if="sentence"
        class="mb-1 items-start"
        :sentence="sentence"
        :answer-shown="answerShown"
        :can-reroll="canReroll"
        :rerolling="rerolling"
        @reroll="emit('reroll')"
      />

      <p class="m-0 flex flex-wrap items-center justify-center font-medium leading-tight" :class="sentence ? 'text-3xl' : 'text-4xl'" lang="ja">
        <template v-for="(segment, i) in segments" :key="i">
          <span v-if="'text' in segment">{{ segment.text }}</span>
          <span v-else-if="answerShown" class="text-primary-600 dark:text-primary-400">{{ item.boxes[segment.box]!.character }}</span>
          <span
            v-else
            class="mx-0.5 inline-block h-[1em] w-[1em] rounded border-2"
            :class="segment.box === activeBox ? 'border-primary-500 dark:border-primary-400' : 'border-surface-400 dark:border-surface-500 border-dashed'"
            role="img"
            :aria-label="boxLabel(segment.box)"
          />
        </template>
      </p>
      <div class="flex items-center justify-center gap-2">
        <p class="m-0 text-lg text-surface-700 dark:text-surface-200" lang="ja">{{ item.word.reading }}</p>
        <TtsButton
          :text="item.word.text"
          :word-id="item.word.wordId"
          :reading-index="item.word.readingIndex"
          size="md"
          class="-mx-2.5 -my-1.5 shrink-0 p-3.5"
          aria-label="Play word audio"
        />
      </div>
      <p v-if="item.word.gloss" class="m-0 text-sm text-surface-600 dark:text-surface-300">{{ item.word.gloss }}</p>
    </template>

    <template v-else>
      <p class="m-0 text-xl font-medium">
        <span v-if="answerShown" class="mr-2 text-4xl text-primary-600 dark:text-primary-400 align-middle" lang="ja">{{ prompt.character }}</span>
        <span class="align-middle">{{ meaningsOf(prompt.character, prompt.meanings).join(', ') || 'No meaning listed' }}</span>
      </p>
      <KanjiPracticeReadings :prompt="prompt" :max="4" class="flex flex-wrap justify-center gap-x-4 gap-y-0.5" />
    </template>

    <ol v-if="thumbnails && item.boxes.length > 1 && !answerShown" class="m-0 mt-1 flex list-none gap-1.5 p-0" aria-label="Kanji of this word">
      <li v-for="(box, i) in item.boxes" :key="i" :aria-current="i === activeBox ? 'step' : undefined">
        <Tooltip v-if="canReopen(i)" content="Write this kanji again">
          <button
            type="button"
            class="thumbnail block h-11 w-11 cursor-pointer rounded-md border-0 bg-transparent p-0"
            :aria-label="`Write kanji ${i + 1} again`"
            @click="emit('reopen', i)"
          >
            <KanjiPracticeModel label="" :ink="inks[i] ?? []" />
          </button>
        </Tooltip>
        <div v-else class="h-11 w-11 rounded-md" :class="i === activeBox ? 'outline-2 outline-primary-500 dark:outline-primary-400' : ''">
          <KanjiPracticeModel :label="i === activeBox ? `Kanji ${i + 1}, being written` : `Kanji ${i + 1}, not written yet`" />
        </div>
      </li>
    </ol>
  </div>
</template>

<style scoped>
  .thumbnail:hover,
  .thumbnail:focus-visible {
    outline: 2px solid var(--p-primary-color);
    outline-offset: 1px;
  }
</style>

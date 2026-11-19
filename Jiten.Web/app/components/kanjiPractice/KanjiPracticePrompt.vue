<script setup lang="ts">
  import type { KanjiWritingPrompt } from '~/types';
  import type { Stroke } from '~/utils/kanjiWriting/geometry';
  import { wordSegments, type WritingItem } from '~/utils/kanjiWriting/session';

  const props = defineProps<{
    item: WritingItem;
    /** Reference data of the item's first kanji, for a prompt made of meanings and readings. */
    prompt: KanjiWritingPrompt;
    /** Box being written; -1 once the item is finished. */
    activeBox: number;
    /** Ink of the boxes already written, by box index. */
    inks: Stroke[][];
    answerShown: boolean;
  }>();

  const segments = computed(() => wordSegments(props.item));
  const boxLabel = (box: number) =>
    props.answerShown ? props.item.boxes[box]!.character : box === props.activeBox ? 'Kanji to write now' : 'Kanji to write';
</script>

<template>
  <div class="flex flex-col items-center gap-1 text-center">
    <template v-if="item.word">
      <p class="m-0 flex flex-wrap items-center justify-center text-4xl font-medium leading-tight" lang="ja">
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
      <p class="m-0 text-lg text-surface-700 dark:text-surface-200" lang="ja">{{ item.word.reading }}</p>
      <p v-if="item.word.gloss" class="m-0 text-sm text-surface-600 dark:text-surface-300">{{ item.word.gloss }}</p>
    </template>

    <template v-else>
      <p class="m-0 text-xl font-medium">
        <span v-if="answerShown" class="mr-2 text-4xl text-primary-600 dark:text-primary-400 align-middle" lang="ja">{{ prompt.character }}</span>
        <span class="align-middle">{{ prompt.meanings.join(', ') || 'No meaning listed' }}</span>
      </p>
      <dl class="m-0 flex flex-wrap justify-center gap-x-4 gap-y-0.5 text-sm text-surface-700 dark:text-surface-200">
        <div v-if="prompt.onReadings.length" class="flex gap-1.5">
          <dt class="text-surface-600 dark:text-surface-300">On</dt>
          <dd class="m-0" lang="ja">{{ prompt.onReadings.join('、') }}</dd>
        </div>
        <div v-if="prompt.kunReadings.length" class="flex gap-1.5">
          <dt class="text-surface-600 dark:text-surface-300">Kun</dt>
          <dd class="m-0" lang="ja">{{ prompt.kunReadings.join('、') }}</dd>
        </div>
      </dl>
    </template>

    <ol v-if="item.boxes.length > 1 && !answerShown" class="m-0 mt-1 flex list-none gap-1.5 p-0" aria-label="Kanji of this word">
      <li
        v-for="(box, i) in item.boxes"
        :key="i"
        class="h-11 w-11 rounded-md"
        :class="i === activeBox ? 'outline-2 outline-primary-500 dark:outline-primary-400' : ''"
        :aria-current="i === activeBox ? 'step' : undefined"
      >
        <KanjiPracticeModel :label="inks[i] ? `Kanji ${i + 1}, written` : `Kanji ${i + 1}, not written yet`" :ink="inks[i] ?? []" />
      </li>
    </ol>
  </div>
</template>

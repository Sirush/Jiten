<script setup lang="ts">
  import type { KanjiWritingSentence } from '~/types';
  import { sentenceParts } from '~/utils/kanjiWriting/sentences';

  const props = defineProps<{
    sentence: KanjiWritingSentence;
    answerShown: boolean;
  }>();

  const LONG_SENTENCE = 60;
  const parts = computed(() => sentenceParts(props.sentence, props.answerShown));
</script>

<template>
  <p
    class="m-0 leading-snug text-surface-800 dark:text-surface-100"
    :class="sentence.text.length > LONG_SENTENCE ? 'text-sm sm:text-base' : 'text-base sm:text-lg'"
    lang="ja"
  >
    {{ parts.before
    }}<mark
      class="rounded px-0.5"
      :class="
        answerShown
          ? 'bg-transparent font-medium text-primary-600 dark:text-primary-400'
          : 'bg-primary-100 text-surface-900 dark:bg-primary-900 dark:text-surface-0'
      "
      >{{ parts.word }}</mark
    >{{ parts.after }}
  </p>
</template>

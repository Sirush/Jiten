<script setup lang="ts">
  import type { KanjiWritingSentence } from '~/types';
  import { kanjiSentenceAudioIds } from '~/utils/kanjiWriting/sentences';

  const props = defineProps<{ sentence: KanjiWritingSentence }>();

  const ids = computed(() => kanjiSentenceAudioIds(props.sentence));
</script>

<template>
  <TtsButton
    :text="sentence.text"
    :sentence-id="ids.sentenceId"
    :custom-sentence-id="ids.customSentenceId"
    type="sentence"
    size="md"
    class="-mx-2.5 -my-1.5 shrink-0 p-3.5"
    aria-label="Play sentence audio"
  />
</template>

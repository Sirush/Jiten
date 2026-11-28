<script setup lang="ts">
  import type { KanjiWritingSentence } from '~/types';

  defineProps<{
    sentence: KanjiWritingSentence & { isSaved?: boolean };
    answerShown: boolean;
    canReroll: boolean;
    rerolling?: boolean;
    rerollTooltip?: string;
  }>();

  const emit = defineEmits<{ reroll: [] }>();
</script>

<template>
  <div class="flex w-full justify-center gap-1">
    <Tooltip v-if="sentence.isSaved" content="Custom sentence">
      <i class="pi pi-star-fill shrink-0 text-sm text-yellow-600 dark:text-yellow-500" role="img" aria-label="Custom sentence" />
    </Tooltip>
    <KanjiPracticeSentence :sentence="sentence" :answer-shown="answerShown" class="py-1" />
    <KanjiSentenceAudioButton :sentence="sentence" />
    <Tooltip v-if="canReroll" :content="rerollTooltip ?? 'Show another sentence'">
      <Button
        icon="pi pi-refresh"
        severity="secondary"
        text
        rounded
        size="small"
        class="shrink-0 max-sm:min-h-11 max-sm:min-w-11"
        :class="{ invisible: answerShown }"
        :disabled="answerShown"
        :loading="rerolling"
        aria-label="Show another sentence"
        @click="emit('reroll')"
      />
    </Tooltip>
  </div>
</template>

<script setup lang="ts">
  import type { ReviewHistoryDto } from '~/types';
  import { getFsrsStateName, getFsrsStateTextClass } from '~/utils/fsrsStateMapper';

  const props = defineProps<{ wordId: number; readingIndex: number; word: string }>();
  const visible = defineModel<boolean>('visible', { default: false });

  const { $api } = useNuxtApp();
</script>

<template>
  <SrsReviewHistoryDialog
    v-model:visible="visible"
    :load="() => $api<ReviewHistoryDto>(`srs/review-history/${props.wordId}/${props.readingIndex}`)"
    :describe-state="(card) => ({ label: getFsrsStateName(card.state), class: getFsrsStateTextClass(card.state) })"
    :subject="word"
    :page-link="`/vocabulary/${wordId}/${readingIndex}/reviews`"
    leech-hint="This card is a leech and keeps lapsing. Consider suspending it or attaching a mnemonic or custom meaning."
  />
</template>

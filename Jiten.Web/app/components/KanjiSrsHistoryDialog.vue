<script setup lang="ts">
  import type { CardStateDto } from '~/types';
  import { SRS_TIER_CLASSES, SRS_TIER_LABELS, kanjiSrsTier } from '~/utils/kanjiSrsControl';

  /** `showCharacter` stays off where the character may be the answer to a card in progress. */
  const props = defineProps<{ character: string; showCharacter?: boolean }>();
  const visible = defineModel<boolean>('visible', { default: false });

  const kanjiApi = useKanjiSrsApi();

  function describeState(card: CardStateDto) {
    const tier = kanjiSrsTier(card);
    return tier ? { label: SRS_TIER_LABELS[tier], class: SRS_TIER_CLASSES[tier] } : { label: '-', class: '' };
  }
</script>

<template>
  <SrsReviewHistoryDialog
    v-model:visible="visible"
    :load="() => kanjiApi.getKanjiReviewHistory(props.character)"
    :describe-state="describeState"
    :subject="showCharacter ? character : undefined"
    leech-hint="This card is a leech and keeps lapsing. Consider suspending it."
  />
</template>
